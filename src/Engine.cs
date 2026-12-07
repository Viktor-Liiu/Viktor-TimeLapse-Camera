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
    public BitmapSource? Last;
    public DateTime Next,LastAt;
    public string LastPath="";
    private byte[]? previous;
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
    static byte[] Signature(BitmapSource frame){
        var small=new TransformedBitmap(frame,new ScaleTransform(48d/frame.PixelWidth,32d/frame.PixelHeight));
        var gray=new FormatConvertedBitmap(small,PixelFormats.Gray8,null,0);
        var buf=new byte[gray.PixelWidth*gray.PixelHeight];gray.CopyPixels(buf,gray.PixelWidth,0);return buf;
    }
    public static byte[] Encode(BitmapSource frame,int quality) {
        using var ms=new MemoryStream();var enc=new JpegBitmapEncoder{QualityLevel=quality};
        enc.Frames.Add(BitmapFrame.Create(frame));enc.Save(ms);return ms.ToArray();
    }
    void Status(string key,string err=""){
        if((State!=key || Error!=err) && (key=="busy"||key=="fault"||key=="same"))
            Hub.Log(C.Name+" • "+UI.T(key)+" "+err);
        State=key;Error=err;
    }
    async Task Run(){
        var token=Cancel.Token;
        var due=DateTime.MinValue;var refresh=due;var retry=due;var check=due;bool busy=false;
        try{
            while(!token.IsCancellationRequested){
                try{
                    var now=DateTime.Now;
                    bool automatic=Hub.S.Running&&C.Enabled&&C.Scheduled(now);
                    if(!automatic){due=DateTime.MinValue;Next=due;}
                    bool manual=Manual;
                    bool scheduled=automatic&&now>=due;
                    bool take=manual||scheduled;
                    bool keep=Live||automatic&&(C.Mode==1||C.Mode==0&&C.Seconds<30);
                    if(!(keep||take)){
                        await Close();
                        if(!automatic){
                            if(State!="fault"&&State!="saved"&&State!="busy")Status(C.Enabled&&Hub.S.Running?"outside":"off");
                        }else if(State!="same")Status("waiting");
                    } else if(now>=retry||manual) {
                        if(now>=check){busy=CamSession.OtherAppActive();check=now.AddMilliseconds(800);}
                        if(busy){
                            await Close();Manual=false;Status("busy");retry=now.AddSeconds(3);
                        }else{
                            if(session==null){
                                Status("opening");session=new CamSession();
                                await session.OpenAsync(C.Id,C.Resolution==""?DefaultSize:C.Resolution);
                                token.ThrowIfCancellationRequested();
                                Streaming=true;
                            }
                            if(take||Live&&now>=refresh){
                                var raw=await session.FrameAsync(token);
                                token.ThrowIfCancellationRequested();
                                var frame=Adjust(raw,C);Last=frame;refresh=DateTime.Now.AddMilliseconds(120);
                                if(take && (manual || Hub.S.Running&&C.Scheduled(DateTime.Now))){
                                    Manual=false;
                                    var stamp=DateTime.Now;
                                    var sig=Signature(frame);
                                    var data=Encode(frame,C.Quality);
                                    string res=raw.PixelWidth+"x"+raw.PixelHeight;
                                    if(C.Actual!=res){C.Actual=res;C.Samples=new();}
                                    C.Samples=C.Samples.TakeLast(29).Append(data.Length).ToList();
                                    if(!manual && C.Threshold>0 && previous?.Length==sig.Length &&
                                        sig.Select((v,i)=>Math.Abs(v-previous[i])).Average()/2.55<C.Threshold)Status("same");
                                    else {
                                        LastPath=Hub.Store(C,stamp,data);LastAt=stamp;previous=sig;
                                        Hub.Log(C.Name+" • "+Path.GetFileName(LastPath)+" • "+Hub.Size(data.Length));Status("saved");
                                    }
                                    if(scheduled){
                                        if(due==DateTime.MinValue)due=now;
                                        double slots=Math.Max(1,Math.Floor((stamp-due).TotalSeconds/C.Seconds)+1);
                                        Next=due=due.AddSeconds(C.Seconds*slots);
                                    }
                                    if(C.Samples.Count<4||stamp.Minute%10==0)Hub.Save();
                                    if(!keep)await Close();
                                } else if(State!="same")Status("preview");
                            }else if(State=="opening")Status("waiting");
                        }
                    }
                } catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
                catch(Exception e){Manual=false;await Close();Status("fault",e.Message);retry=DateTime.Now.AddSeconds(10);Next=retry;}
                await Task.Delay(Live?70:350,token);
            }
        }catch(OperationCanceledException){}finally{await Close();}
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
