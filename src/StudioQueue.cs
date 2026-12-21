using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static Viktor.UI;
namespace Viktor;

public sealed partial class ExportPage
{
    enum JobState { Waiting, Running, Completed, Failed, Canceled }
    sealed class Entry(StudioRequest request,string target,bool replace)
    {
        internal StudioRequest Request=request;
        internal string Target=target,Info="";
        internal bool Replace=replace;
        internal JobState State;
        internal readonly Stopwatch Clock=new();
        internal double Percent;
        internal readonly TaskCompletionSource<bool> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Active=>State is JobState.Waiting or JobState.Running;
    }
    readonly List<Entry> jobs=new();
    Entry? active;
    static CancellationTokenSource? current;
    static ExportPage? busyPage;
    static TaskCompletionSource? idle;
    static volatile StudioClient? client;
    static long lastYield;
    ComboBox split=null!;
    Button startBatch=null!;
    int firstJob;
    bool planning;
    string phase="",detail="";
    public static Task WaitForIdleAsync()=>idle?.Task??Task.CompletedTask;
    public static void CancelAll(){
        if(busyPage is {} page){
            foreach(var e in page.jobs.Where(e=>e.State==JobState.Waiting)){
                e.State=JobState.Canceled;e.Completion.TrySetResult(false);
            }
        }
        current?.Cancel();
    }
    // Never wait for the video process on a camera thread. Limit the number of
    // notifications when multiple cameras are due at the same instant.
    internal static void CaptureDue(){
        if(client is not {} task)return;
        long before=Interlocked.Read(ref lastYield),now=Environment.TickCount64;
        if(now-before<450||Interlocked.CompareExchange(ref lastYield,now,before)!=before)return;
        ThreadPool.QueueUserWorkItem(_=>task.Signal("capture"));
    }
    void Begin()
    {
        idle=new(TaskCreationOptions.RunContinuationsAsynchronously);busyPage=this;Hub.VideoBusy=true;
        timer.Stop();reading?.Cancel();progressTimer.Start();
        preview.SetBusy(true);analyze.IsEnabled=detect.IsEnabled=false;
        progress.Value=0;progress.Visibility=Visibility.Visible;
        cancel.Visibility=Visibility.Visible;
    }
    void End()
    {
        client=null;current=null;active=null;
        progressTimer.Stop();progress.Visibility=Visibility.Collapsed;cancel.Visibility=Visibility.Collapsed;
        preview.SetBusy(false);analyze.IsEnabled=detect.IsEnabled=true;
        Hub.VideoBusy=false;busyPage=null;idle?.TrySetResult();UpdateQueue();
    }
    static string? TargetFolder(string path)=>Path.GetDirectoryName(path);
    StudioRequest Snapshot(StudioMode mode,PhotoRange range,ExportSettings s,double offset=0)
    {
        // Copy image strings by reference. They are immutable and can be
        // several megabytes for transparent logos.
        var copy=s.Snapshot();
        var cams=Hub.Cameras.Select(c=>new CameraConfig{Key=c.Key,Name=c.Name,Smart=c.Smart.Copy()}).ToArray();
        return new(mode,Hub.Root,range,copy,cams,Hub.S.Language,"",offset,(long)(Hub.S.ReserveGB*1e9));
    }
    internal void SuspendPreview()=>preview.PausePreview();
    internal void DisposePreview(){disposed=true;reading?.Cancel();timer.Stop();ClearCache();}
    static void RemovePreview(string? folder)
    {
        if(folder==null)return;
        try{
            var di=new DirectoryInfo(folder);
            if(di.Parent?.FullName.TrimEnd('\\')!=Path.GetTempPath().TrimEnd('\\')||
               !di.Name.StartsWith("ViktorPreview-",StringComparison.Ordinal)||di.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
            foreach(var file in di.EnumerateFiles("*.jpg"))file.Delete();
            di.Delete();
        }catch(Exception e){Hub.Log("Preview • "+e.Message);}
    }
    void ClearCache()
    {
        preview.ClearPreview();
        var old=cache;cache=null;
        if(old!=null)_=Task.Run(()=>RemovePreview(old));
    }
    Action<StudioMessage> Listener(StudioClient task)
    {
        var listener=new Progress<StudioMessage>(msg=>{
            if(client!=task)return;
            if(msg.Phase!=phase){phase=msg.Phase;detail=msg.Detail;}
            if(msg.Detail.Length>0)detail=msg.Detail;
            double value=msg.Value;
            if(active is {} item){
                bool scan=item.Request.Settings is {SmartExport:true} or {VariableSpeed:true}||
                    item.Request.Settings.Effects is {Deflicker:>0} or {Stabilize:true} or {AutoWhiteBalance:true};
                double share=scan?.35:0;
                item.Percent=msg.Phase=="ex.working"?share+(1-share)*value:msg.Phase=="st.analyzing"?share*value:Math.Min(item.Percent,share);
                progress.Value=item.Percent;
            }else progress.Value=value;
            UpdateStatus();
        });
        return ((IProgress<StudioMessage>)listener).Report;
    }
    void UpdateStatus(){
        if(client==null)return;
        bool paused=client.Paused;
        string label=paused?T("st.paused"):T(phase);
        if(detail.Length>0&&!paused)label+=" · "+detail;
        if(active is {} job){
            label+="  "+job.Percent.ToString("P0");
            if(!paused&&job.Percent>.02&&job.Clock.Elapsed.TotalSeconds>=2){
                double left=Math.Min(8640000,job.Clock.Elapsed.TotalSeconds*(1-job.Percent)/job.Percent);
                label+=" · "+string.Format(T("st.left"),TimeSpan.FromSeconds(left).ToString(left>=86400?@"d\.hh\:mm\:ss":@"hh\:mm\:ss"));
            }
            label+=" · "+Path.GetFileName(job.Target);
        }
        Status(label);
    }
    async Task PreviewAsync(StudioMode mode,double offset=0)
    {
        if(Hub.VideoBusy||disposed)return;
        int version=revision;
        using var op=new CancellationTokenSource();
        current=op;Begin();
        string? temp=null;
        try{
            phase="ex.preparing";detail="";
            var s=ReadOptions();
            var request=Snapshot(mode,mode==StudioMode.Detect?new(DateTime.Today,DateTime.Today,"",false):GetRange(),s,offset);
            if(request.Preview){
                temp=Directory.CreateTempSubdirectory("ViktorPreview-").FullName;
                request=request with{Output=temp};
            }
            var worker=client=new StudioClient();var listener=Listener(worker);
            UpdateStatus();
            var result=await Task.Run(()=>worker.RunAsync(request,listener,op.Token),op.Token);
            op.Token.ThrowIfCancellationRequested();
            if(version!=revision||disposed){Status(T("st.changed"));return;}
            if(mode==StudioMode.Detect){
                gpuStatus.Visibility=Visibility.Visible;gpuStatus.Text=T("st.available")+"  "+result.Encoder;
                Status(gpuStatus.Text);
            }else{
                ShowResult(result,s);Status(T("ex.inspected"));
                if(request.Preview){
                    ClearCache();cache=temp;temp=null;prepared=true;
                    countedRange=request.Range;countedRoot=request.Root;photoCount=result.Source;
                    preview.Present(cache!,result.Samples,result.Fps,result.Start,(double)result.Frames/s.Rate,result.Before,result.After);
                    Status($"{result.Width} × {result.Height}  ·  {s.Rate} fps");
                }
            }
        }
        catch(OperationCanceledException){Status(T("ex.stopped"));}
        catch(Exception e){Report(e);}
        finally{
            if(temp!=null)_=Task.Run(()=>RemovePreview(temp));
            End();
            if(jobs.Any(j=>j.State==JobState.Waiting))_=RunQueueAsync();
        }
    }

    async Task ManualAsync()
    {
        try{
            var range=GetRange();var request=Snapshot(StudioMode.Movie,range,ReadOptions());
            var save=new SaveFileDialog{InitialDirectory=VideoFolder,Filter="MP4 (*.mp4)|*.mp4",DefaultExt=".mp4",
                FileName=$"TimeLapse_{range.From:yyyy-MM-dd}_{range.To:yyyy-MM-dd}_{DateTime.Now:HHmmss}.mp4",AddExtension=true,OverwritePrompt=true};
            if(save.ShowDialog(Window.GetWindow(this))!=true)return;
            if(!string.Equals(Path.GetExtension(save.FileName),".mp4",StringComparison.OrdinalIgnoreCase))throw new FormatException(T("ex.extension"));
            string target=save.FileName;
            // The native dialog has already asked before replacing an existing file.
            bool replace=await Task.Run(()=>File.Exists(target));
            if(!disposed)AddJobs(new[]{new Entry(request,target,replace)});
        }catch(Exception e){Report(e);}
    }
    FrameworkElement BatchControls(){
        split=Combo(new[]{T("st.byDate"),T("st.byCamera"),T("st.byBoth")});
        startBatch=Btn(T("st.addBatch"),()=>_=BatchAsync());
        return Stack(10,split,startBatch);
    }
    static IReadOnlyList<Entry> GroupJobs(StudioRequest template,string folder,int split,bool auto,CancellationToken token)
    {
        var groups=new HashSet<(DateTime Day,string Key)>();
        foreach(var p in template.Range.Read(template.Root,token))
            groups.Add((split==1?DateTime.MinValue:p.Time.Date,split==0?template.Range.Camera:p.CameraKey));
        var result=new List<Entry>();
        string stamp=DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        foreach(var group in groups.OrderBy(g=>g.Day).ThenBy(g=>g.Key)){
            token.ThrowIfCancellationRequested();
            var r=template.Range with{Camera=group.Key};
            if(split!=1){
                DateTime from=group.Day,to=group.Day.AddDays(1).AddTicks(-1);
                if(r.Daily||r.From.Date==group.Day)from=group.Day+r.From.TimeOfDay;
                if(r.Daily||r.To.Date==group.Day)to=group.Day+r.To.TimeOfDay;
                r=new(from,to,group.Key,false);
            }
            var name=auto?$"Auto_{r.From:yyyy-MM-dd}_{r.To:yyyy-MM-dd}_{group.Key}":
                $"TimeLapse_{r.From:yyyy-MM-dd}_{r.To:yyyy-MM-dd}_{(group.Key==""?"All":group.Key)}_{stamp}";
            string target=Path.Combine(folder,name+".mp4");
            if(!auto||!File.Exists(target))result.Add(new Entry(template with{Range=r},target,false));
        }
        return result;
    }
    async Task BatchAsync()
    {
        if(planning)return;
        planning=true;startBatch.IsEnabled=false;
        try{
            var request=Snapshot(StudioMode.Movie,GetRange(),ReadOptions());
            string folder=VideoFolder;int how=split.SelectedIndex;
            Status(T("ex.preparing"));
            var group=await Task.Run(()=>GroupJobs(request,folder,how,false,CancellationToken.None));
            if(disposed||Hub.Root!=request.Root)return;
            if(group.Count==0)throw new InvalidOperationException(T("ex.empty"));
            AddJobs(group);
            if(queueView.Visibility!=Visibility.Visible)ToggleQueue();
        }catch(Exception e){Report(e);}
        finally{planning=false;startBatch.IsEnabled=true;}
    }
    void AddJobs(IEnumerable<Entry> incoming)
    {
        var batch=incoming.ToList();
        var destinations=jobs.Where(j=>j.Active).Select(j=>j.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(batch.Any(j=>!destinations.Add(j.Target)))throw new InvalidOperationException(T("st.duplicate"));
        jobs.AddRange(batch);
        firstJob=Math.Max(0,jobs.Count-1)/12*12;
        UpdateQueue();
        if(!Hub.VideoBusy)_=RunQueueAsync();
    }
    static async Task<StudioResult> RenderAsync(Entry job,StudioClient worker,Action<StudioMessage> listener,CancellationToken token)
    {
        var folder=TargetFolder(job.Target)!;
        Directory.CreateDirectory(folder);
        string part=Path.Combine(folder,$".{Guid.NewGuid():N}.part.mp4");
        try{
            var request=job.Request with{Output=part};
            var result=await worker.RunAsync(request,listener,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(part,job.Target,job.Replace);
            return result;
        }finally{try{File.Delete(part);}catch(Exception e){Hub.Log(e.Message);}}
    }
    async Task RunQueueAsync()
    {
        if(Hub.VideoBusy||disposed)return;
        Begin();
        int successes=0,failed=0;bool notifyOnFinish=false;
        try{
            while(!disposed&&jobs.FirstOrDefault(x=>x.State==JobState.Waiting) is {} job){
                using var op=new CancellationTokenSource();
                current=op;active=job;
                phase="ex.preparing";detail="";
                var worker=client=new StudioClient();var listener=Listener(worker);
                job.State=JobState.Running;job.Clock.Start();
                progress.Value=0;UpdateQueue();
                try{
                    var result=await Task.Run(()=>RenderAsync(job,worker,listener,op.Token),op.Token);
                    lastFolder=TargetFolder(job.Target);
                    job.Percent=1;job.State=JobState.Completed;
                    job.Info=$"{result.Width} × {result.Height} · {result.Encoder} · {result.Frames:N0} "+T("st.frames");
                    if(result.Warning.Length>0)job.Info+=" · "+result.Warning;
                    Status(T("ex.saved")+"  "+Path.GetFileName(job.Target)+" · "+job.Info);
                    Hub.Log("MP4 • "+job.Target+" • "+job.Info+$" • peak {result.Peak/1048576} MiB");
                    // Finished entries only need their caption. Release potentially
                    // large base64 logo snapshots while preserving failed-job retries.
                    job.Request=job.Request with{Settings=new(){Notify=job.Request.Settings.Notify},Cameras=Array.Empty<CameraConfig>()};
                    successes++;
                }
                catch(OperationCanceledException){job.State=JobState.Canceled;Status(T("ex.canceled"));}
                catch(Exception ex){job.State=JobState.Failed;job.Info=ex.Message;Report(ex);failed++;}
                finally{
                    job.Clock.Stop();job.Completion.TrySetResult(job.State==JobState.Completed);
                    notifyOnFinish|=job.Request.Settings.Notify;current=null;client=null;active=null;
                }
            }
        }
        finally{
            End();
            if(notifyOnFinish&&successes+failed>0&&!disposed)Notify?.Invoke(string.Format(T("st.finished"),successes,failed));
        }
    }
    static DateTime Current(int freq,DateTime day)=>freq switch{
        2=>day.Date.AddDays(-((6+(int)day.DayOfWeek)%7)),3=>new DateTime(day.Year,day.Month,1),_=>day.Date};
    static DateTime Shift(int freq,DateTime day)=>freq switch{2=>day.AddDays(7),3=>day.AddMonths(1),_=>day.AddDays(1)};
    public async Task AutoAsync()
    {
        if(Hub.VideoBusy||planning||disposed||DateTime.Now<holdUntil)return;
        var s=Hub.Load<ExportSettings>("export");
        if(s.Frequency<1||s.Frequency>3)return;
        DateTime today=DateTime.Today;
        var until=Current(s.Frequency,today);
        string root=Hub.Root;
        if(s.ScheduleRoot!=root||s.NextPeriod==default){
            s.ScheduleRoot=root;s.NextPeriod=until;Hub.Save("export",s);return;
        }
        if(s.NextPeriod>=until)return;
        planning=true;
        try{
            var next=Shift(s.Frequency,s.NextPeriod);
            var request=Snapshot(StudioMode.Movie,new(s.NextPeriod,next.AddTicks(-1),"",false),s);
            var group=await Task.Run(()=>GroupJobs(request,Path.Combine(root,"Videos"),1,true,CancellationToken.None));
            if(disposed||root!=Hub.Root)return;
            if(group.Count>0){
                AddJobs(group);
                if((await Task.WhenAll(group.Select(j=>j.Completion.Task))).Any(ok=>!ok)){
                    holdUntil=DateTime.Now.AddMinutes(15);return;
                }
            }
            var live=Hub.Load<ExportSettings>("export");
            if(live.ScheduleRoot==root&&live.NextPeriod==s.NextPeriod&&live.Frequency==s.Frequency){
                live.NextPeriod=next;Hub.Save("export",live);
            }
        }catch(Exception e){Report(e);holdUntil=DateTime.Now.AddMinutes(15);}
        finally{planning=false;}
    }
}
