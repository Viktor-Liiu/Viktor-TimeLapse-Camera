using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
namespace Viktor;

public sealed class Worker(CameraConfig camera) {
    public CameraConfig C=camera;
    public volatile string State="off";
    public volatile string Error="";
    public volatile bool Live,Manual,Streaming;
    public volatile BitmapSource? Last;
    public DateTime Next,LastAt,ObservedAt;
    public string LastPath="";
    public volatile SmartResult? LastComparison;
    private CapturePolicy? policy;
    DateTime statusAt;
    public volatile int CurrentSeconds = Math.Clamp(camera.Seconds,2,86400);
    public volatile string Health="";
    int retryRequested, deviceFailures;
    int resourceFailures;
    public void RetryNow() => Interlocked.Exchange(ref retryRequested,1);
    string previousFault="";
    long reportAfter;
    long savingAt;
    public bool SlowWrite => State=="saving" && Environment.TickCount64-Interlocked.Read(ref savingAt)>=5000;
    public CancellationTokenSource Cancel=new();
    public Task Loop=Task.CompletedTask;
    public void Launch()=>Loop=Task.Run(Run);
    private CamSession? session;
    async Task Close(){
        Streaming=false;
        if(session==null)return;
        var old=session;session=null;
        try{await old.DisposeAsync();}catch(Exception e){Hub.Log(e.Message);}
    }
    public static BitmapSource Adjust(BitmapSource frame, CameraConfig c) {
        if(c.FlipX || c.FlipY || c.Rotate!=0){
            var tr=new TransformGroup();
            tr.Children.Add(new ScaleTransform(c.FlipX?-1:1,c.FlipY?-1:1));
            tr.Children.Add(new RotateTransform(c.Rotate));
            tr.Freeze();
            frame=new TransformedBitmap(frame,tr);
        }
        frame.Freeze();return frame;
    }
    public static byte[] Encode(BitmapSource frame,int quality) {
        using var ms=new MemoryStream();var enc=new JpegBitmapEncoder{QualityLevel=quality};
        enc.Frames.Add(BitmapFrame.Create(frame));enc.Save(ms);return ms.ToArray();
    }
    void Status(string key,string err=""){
        if(State!=key || Error!=err)statusAt=DateTime.Now;
        if((State!=key || Error!=err) && (key=="busy"||key=="same"))
            Hub.Log(C.Name+" • "+UI.T(key)+" "+err);
        Error=err;State=key;
    }
    void Fault(Exception e,string phase){
        bool low=CaptureErrors.LowResources(e);
        resourceFailures=low ? Math.Min(5,resourceFailures+1) : 0;
        string key=phase+" "+e.GetType().Name+" "+e.HResult;
        if(previousFault!=key || Environment.TickCount64>=reportAfter){
            previousFault=key;reportAfter=Environment.TickCount64+300000;
            Hub.Log(C.Name+" • "+UI.T("fault")+" • "+UI.T(phase)+" • "+CaptureErrors.Describe(e)+" • "+e.Message);
        }
        Status("fault",UI.T(phase)+"  "+e.Message);
    }
    async Task Run()
    {
        var token=Cancel.Token;
        DateTime due=default, nextPreview=default, retry=default, check=default, nextProbe=default, lastSlot=default;
        bool busy=false;
        C.Adaptive??=new();
        C.HealthOptions??=new();
        var health=new CameraHealthTracker(C.HealthOptions);
        AdaptiveClock? adaptive=null;
        bool observing=false;
        bool? previousSmall=null;
        try
        {
            while(!token.IsCancellationRequested)
            {
                string phase="opening";
                try
                {
                    var now=DateTime.Now;
                    if(Interlocked.Exchange(ref retryRequested,0)!=0)
                    {
                        await Close();
                        retry=check=nextProbe=due=default;
                        resourceFailures=deviceFailures=0; previousFault=""; Health="";
                        adaptive=null;policy=null;health=new(C.HealthOptions);lastSlot=default;
                    }
                    bool automatic=Hub.S.Running && C.Enabled && C.Scheduled(now);
                    bool adapt=automatic && C.Adaptive.Enabled;
                    bool continuous=adapt && C.Adaptive.Continuous;
                    if(!automatic)
                    {
                        due=Next=lastSlot=default;
                        policy=null;adaptive=null;
                    }
                    if(!adapt)CurrentSeconds=Math.Clamp(C.Seconds,2,86400);
                    else if(adaptive==null)
                    {
                        adaptive=new AdaptiveClock(C.Adaptive,C.Smart);
                        CurrentSeconds=adaptive.InitialSeconds;
                    }
                    bool manual=Manual;
                    bool scheduled=automatic && now>=due;
                    bool take=manual || scheduled;
                    bool keep=Live || (adapt ? continuous : automatic && (C.Mode==1 || C.Mode==0 && C.Seconds<30));
                    bool probe=continuous && now>=nextProbe;
                    bool preview=Live && now>=nextPreview;
                    bool wantsCamera=keep || take;
                    if(observing && !automatic && !Live)
                    {
                        health=new(C.HealthOptions);Health="";deviceFailures=0;retry=default;
                    }
                    observing=automatic || Live;
                    if(!wantsCamera)
                    {
                        await Close();
                        if(!automatic)
                        {
                            if(State is not ("fault" or "saved" or "busy" or "sc.periodic") || (now-statusAt).TotalSeconds>=6)
                                Status(C.Enabled&&Hub.S.Running?"outside":"off");
                        }
                        else if(State!="same" && State!="sc.periodic")Status("waiting");
                    }
                    else if(now>=retry || manual)
                    {
                        if(now>=check || manual){busy=CamSession.OtherAppActive();check=now.AddMilliseconds(800);}
                        if(busy)
                        {
                            await Close();Manual=false;Status("busy");retry=now.AddSeconds(3);
                            Health="";health=new(C.HealthOptions);adaptive=null;nextProbe=default;
                        }
                        else
                        {
                            if(session==null)
                            {
                                Status("opening");session=new CamSession();
                                await session.OpenAsync(C.Id,C.Resolution==""?DefaultSize:C.Resolution);
                                token.ThrowIfCancellationRequested();Streaming=true;
                            }
                            if(take || probe || preview)
                            {
                                phase="receiving";
                                if(take){ExportPage.CaptureDue();Status(phase);}
                                bool small=probe && !take && !Live;
                                var raw=small ? await session.AnalysisFrameAsync(token) : await session.FrameAsync(token);
                                token.ThrowIfCancellationRequested();
                                var stamp=DateTime.Now;
                                if(deviceFailures>0){Hub.Log(C.Name+" • "+UI.T("ad.recovered"));deviceFailures=0;Health="";}
                                phase="processing";
                                if(take)Status(phase);
                                var frame=await FrameProcessing.Run(()=>Adjust(raw,C));
                                token.ThrowIfCancellationRequested();
                                if(!small){ObservedAt=stamp;Last=frame;nextPreview=stamp.AddMilliseconds(120);}
                                if(!keep)await Close();
                                // Preview frames can arrive rapidly; evaluate health and interval at most
                                // once per second except for a due photo. A probe never enters the photo archive.
                                // In continuous mode measure the same downsampling path each
                                // time. Comparing the full photo with a thumbnail can make
                                // fine stationary patterns appear to move.
                                bool analyze=(!continuous || Live || small) && (take || stamp>=nextProbe);
                                if(analyze && (adapt || C.HealthOptions.Enabled))
                                {
                                    if(previousSmall.HasValue && previousSmall!=small)
                                    {
                                        adaptive=adapt ? new AdaptiveClock(C.Adaptive,C.Smart) : null;
                                        health=new(C.HealthOptions);
                                    }
                                    previousSmall=small;
                                    var signal=await FrameProcessing.Run(()=>
                                    {
                                        var normalized=CameraHealthTracker.Probe(frame);
                                        return (Health:health.Observe(normalized,stamp), Delay:adaptive?.Observe(normalized,stamp));
                                    });
                                    Health=signal.Health; nextProbe=stamp.AddSeconds(1);
                                    if(signal.Delay is int interval)
                                    {
                                        CurrentSeconds=interval;
                                        if(!take && lastSlot!=default)
                                            Next=due=BoundDue(lastSlot.AddSeconds(interval),policy);
                                    }
                                }
                                token.ThrowIfCancellationRequested();
                                if(take && (manual || Hub.S.Running && C.Enabled && C.Scheduled(DateTime.Now)))
                                {
                                    Manual=false;
                                    var slot=scheduled && due!=default ? due : now;
                                    if(slot.AddSeconds(CurrentSeconds)<=now)slot=now;
                                    policy??=new CapturePolicy(C.Smart);
                                    var (choice,data)=await FrameProcessing.Run(()=>
                                        (policy.Evaluate(frame,slot,manual),Encode(frame,C.Quality)));
                                    token.ThrowIfCancellationRequested();
                                    LastComparison=policy.Latest;
                                    string res=raw.PixelWidth+"x"+raw.PixelHeight;
                                    if(C.Actual!=res){C.Actual=res;C.Samples=new();}
                                    C.Samples=C.Samples.TakeLast(29).Append(data.Length).ToList();
                                    var root=Hub.Root;
                                    if(choice==CaptureChoice.Skip)
                                    {
                                        ArchiveIndex.Skip(root,C.Key,stamp,data.Length);
                                        Status("same");
                                    }
                                    else
                                    {
                                        phase="saving";
                                        Interlocked.Exchange(ref savingAt,Environment.TickCount64);Status(phase);
                                        LastPath=await Task.Run(()=>Hub.Store(C,stamp,data),token);
                                        LastAt=stamp;policy.Saved(slot);
                                        ArchiveIndex.Record(root,new Shot(stamp,LastPath,C.Key),data.Length,LastComparison);
                                        if(SlowWrite)Hub.Log(C.Name+" • "+UI.T("slowWrite")+" • "+(Environment.TickCount64-savingAt)+" ms");
                                        string saved=choice==CaptureChoice.Periodic?"sc.periodic":"saved";
                                        Hub.Log(C.Name+" • "+Path.GetFileName(LastPath)+" • "+Hub.Size(data.Length)+(choice==CaptureChoice.Periodic?" • "+UI.T(saved):""));Status(saved);
                                    }
                                    if(!manual && C.Smart.Enabled)
                                        C.Totals=C.Totals.Count(choice==CaptureChoice.Skip,choice==CaptureChoice.Periodic,data.Length);
                                    if(scheduled)
                                    {
                                        if(due==default)due=now;
                                        int interval=CurrentSeconds;
                                        double slots=Math.Max(1,Math.Floor((DateTime.Now-due).TotalSeconds/interval)+1);
                                        lastSlot=due.AddSeconds(interval*(slots-1));due=lastSlot.AddSeconds(interval);
                                        Next=due=adapt?BoundDue(due,policy):due;
                                    }
                                    phase="settings";
                                    if(C.Samples.Count<4 || C.Smart.Enabled || stamp.Minute%10==0)Hub.Save();
                                    previousFault="";resourceFailures=0;
                                }
                                else if(preview && State!="same")Status("preview");
                            }
                            else if(State=="opening")Status("waiting");
                        }
                    }
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
                catch(Exception e)
                {
                    Manual=false;await Close();
                    if((phase=="opening" || phase=="receiving") && CamSession.OtherAppActive())
                    {
                        busy=true;Health="";Status("busy");retry=DateTime.Now.AddSeconds(3);
                        adaptive=null;health=new(C.HealthOptions);
                    }
                    else
                    {
                        Fault(e,phase);
                        int seconds=CaptureErrors.RetrySeconds(resourceFailures,resourceFailures>0);
                        if(phase=="opening" || phase=="receiving")
                        {
                            Health="ad.offline";
                            deviceFailures=Math.Min(6,deviceFailures+1);
                            seconds=Math.Max(seconds,Math.Min(300,10 << (deviceFailures-1)));
                            adaptive=null;health=new(C.HealthOptions);
                        }
                        retry=DateTime.Now.AddSeconds(seconds);
                    }
                    Next=retry;
                }
                await Task.Delay(Live?70:250,token);
            }
        }
        catch(OperationCanceledException) { }
        finally { await Close(); }
    }

    static DateTime BoundDue(DateTime proposed,CapturePolicy? policy)
    {
        var forced=policy?.PeriodicDeadline;
        return forced.HasValue && forced.Value<proposed ? forced.Value : proposed;
    }
    public string DefaultSize="";
}
public sealed class Engine {
    public readonly Dictionary<string,Worker> Jobs=new();
    public Func<CameraConfig,string>? Maximum;
    public void Start(){
        foreach(var c in Hub.Cameras)if(!Jobs.ContainsKey(c.Key)){
            var w=new Worker(c){DefaultSize=Maximum?.Invoke(c)??""};Jobs[c.Key]=w;w.Launch();
        }
    }
    public async Task Stop(){
        var list=Jobs.Values.ToArray();
        foreach(var job in list)job.Cancel.Cancel();
        await Task.WhenAll(list.Select(j=>j.Loop));Jobs.Clear();
    }
    public void Release(){foreach(var w in Jobs.Values)w.Live=false;}
}
