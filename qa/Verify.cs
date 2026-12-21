using System;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Threading;
using System.Text.Json;
namespace Viktor;
public sealed class FakeSession : IAsyncDisposable {
    public static bool Busy;
    public static bool OtherAppActive()=>Busy;
    public static BitmapSource Frame=null!;
    public Task OpenAsync(string id,string size)=>Task.CompletedTask;
    public Task<BitmapSource> FrameAsync(CancellationToken token)=>Task.FromResult(Frame);
    public Task<BitmapSource> AnalysisFrameAsync(CancellationToken token)=>FrameAsync(token);
    public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
}
public partial class Shell {
    public async Task Meta() { await Task.Yield(); devices=new(){new("synthetic-a","Camera A"),new("synthetic-b","Camera B")}; foreach(var d in devices) { var c=new CameraConfig{Key=Hub.KeyFor(d.Id),Name=d.Name,Id=d.Id}; Hub.Cameras.Add(c);formats[c.Key]=new(){"2560x1440","1280x720"}; } if(Hub.S.Running)throw new Exception();engine.Start();tray=new System.Windows.Forms.NotifyIcon();trayStatus=new();trayPause=new();TrayIcon(0);TrayIcon(1);TrayIcon(2); }
    public async Task Exercise(BitmapSource image){
        var list=Hub.Cameras;
        var s=Hub.S;
        FakeSession.Frame=image;
        var temporary=new Worker(new CameraConfig{Seconds=30,Mode=0,Quality=100,Key="001122334455",Smart=new(){Enabled=true}}){Manual=true};
        bool released;
        lock(Hub.Disk){
            temporary.Launch();
            released=SpinWait.SpinUntil(()=>temporary.State=="saving",TimeSpan.FromSeconds(5))&&!temporary.Streaming;
        }
        try{
            if(!released||!await Task.Run(()=>SpinWait.SpinUntil(()=>temporary.State=="saved",TimeSpan.FromSeconds(4))))
                throw new Exception("Temporary stream during slow write: "+temporary.State+" "+temporary.Error);
        }finally{temporary.Cancel.Cancel();await temporary.Loop;}
        Console.WriteLine("PASS temporary camera closed before delayed storage write");
        foreach(var c in list){c.Enabled=true;c.Seconds=2;c.Smart.Enabled=true;}
        FakeSession.Frame=image;s.Running=true;
        await Task.Delay(3000);
        foreach(var job in engine.Jobs.Values)if(job.State!="same"||job.C.Samples.Count!=2)throw new Exception("Motion: "+job.State+" "+job.Error);
        if(list.Any(c=>c.Totals.Saved!=1||c.Totals.Skipped!=1||c.Totals.Savings!=.5||c.Totals.SkippedBytes!=c.Samples.Last()))throw new Exception("Smart counters");
        FakeSession.Busy=true;
        await Task.Delay(1400);
        if(engine.Jobs.Values.Any(w=>w.Streaming||w.State!="busy"))throw new Exception("yield");
        s.Running=false;await engine.Stop();tray?.Dispose();trayIcon?.Dispose();
        Console.WriteLine("PASS synthetic worker scheduling, motion suppression, yield to conference, tray icons");
    }
    public async Task Print(string path,int idx,int w,int h) {
        Navigate(idx);
        if(idx is 2 or 7 or 8){await Task.Delay(240);Update();}
        var root=(FrameworkElement)Content;
        root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
        var image=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){dc.DrawRectangle(Background,null,new Rect(0,0,w,h));}image.Render(drawing); image.Render(root);
        PngBitmapEncoder png=new();png.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(path);png.Save(file);
    }
}
class Verify {
    [STAThread] public static void Main(){
        var app=new Application();app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.Startup+=async(_,_)=>{try{await Check();app.Shutdown(0);}catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}};
        Environment.ExitCode=app.Run();
    }
    static void Assert(bool b,string key){if(!b)throw new Exception(key);Console.WriteLine("PASS "+key);}
    static void PolicyTests(BitmapSource image, DateTime t){
        Assert(!new CameraConfig().Smart.Enabled&&!new ExportSettings().SmartExport,"opt-in defaults");
        var c=JsonSerializer.Deserialize<CameraConfig>("""{"Threshold":2}""")!;
        Assert(c.Smart.Enabled&&c.Smart.Sensitivity==3&&c.Smart.ForceMinutes==0&&c.ReviewSensitivity,"legacy migration");
        Assert(!JsonSerializer.Deserialize<CameraConfig>("""{"Threshold":0}""")!.Smart.Enabled,"legacy disabled");
        c.Smart.ForceMinutes=15;
        c.Smart.Regions.Add(new(.1,.2,.3,.4,false));c.Smart.Calibration=new double[48];
        c.Totals=new CaptureTotals(3,4,300,400,1);
        var restored=JsonSerializer.Deserialize<CameraConfig>(JsonSerializer.Serialize(c))!;
        Assert(restored.Smart.Regions.SequenceEqual(c.Smart.Regions)&&restored.Smart.Calibration.Length==48&&restored.Smart.ForceMinutes==15&&restored.Totals==c.Totals,"settings round trip");
        CapturePolicy.UpdateGeometry(c.Smart,c,90,true,false,"");
        var r=c.Smart.Regions.Single();
        Assert(Math.Abs(r.X-.4)<1e-6&&Math.Abs(r.Y-.6)<1e-6&&c.Smart.Calibration.Length==0,"region remapping and calibration reset");
        var policy=new CapturePolicy(c.Smart);
        Assert(policy.Evaluate(image,t,false)==CaptureChoice.Save&&policy.Evaluate(image,t.AddMinutes(1),false)==CaptureChoice.Save,"retry after failed write");
        policy.Saved(t.AddMinutes(1));
        Assert(policy.Evaluate(image,t.AddMinutes(15),false)==CaptureChoice.Skip&&policy.Evaluate(image,t.AddMinutes(16),false)==CaptureChoice.Periodic,"periodic save boundary");
        policy.Saved(t.AddMinutes(16));
        Assert(policy.Evaluate(image,t.AddMinutes(17),false)==CaptureChoice.Skip&&policy.Evaluate(image,t.AddMinutes(17),true)==CaptureChoice.Save,"manual bypass and periodic reset");
    }
    static async Task Check(){
        var folder=Path.Combine(Directory.GetCurrentDirectory(),"Testing-"+Guid.NewGuid().ToString("N")[..5]);Directory.CreateDirectory(folder);
        Hub.S=new Settings{Root=folder};UI.Apply();
        var shell=new Shell();await shell.Meta();var cams=Hub.Cameras;Console.WriteLine(string.Join(", ",cams.Select(c=>c.Name)));Assert(cams.Count>=2,"synthetic devices");
        var a=cams[0];var b=cams[1];
        var c=new CameraConfig{Week=1<<1,Start=21*60,End=2*60};
        var day=new DateTime(2026,12,7);
        Assert(c.Scheduled(day.AddHours(21))&&c.Scheduled(day.AddHours(25))&&!c.Scheduled(day.AddHours(26))&&!c.Scheduled(day.AddHours(3)),"overnight");
        var image=new BitmapImage(new Uri(Path.GetFullPath("fixture.jpg")));image.Freeze();
        DetectorTests.Run();
        AdaptiveTests.Run();
        PolicyTests(image,day);
        await DispatcherTests.Run();
        Console.WriteLine("PASS one image dispatcher across transient callback threads");
        Assert(CaptureErrors.LowResources(new System.ComponentModel.Win32Exception(8)) &&
               CaptureErrors.LowResources(new IOException("wrapped",new OutOfMemoryException())) &&
               !CaptureErrors.LowResources(new IOException("offline")) &&
               CaptureErrors.RetrySeconds(1,true)==30 && CaptureErrors.RetrySeconds(8,true)==300 &&
               CaptureErrors.RetrySeconds(2,false)==10, "resource exhaustion and bounded retry");
        var frame=Worker.Adjust(image,new(){Rotate=90,FlipX=true});
        Assert(frame.PixelWidth==image.PixelHeight&&frame.IsFrozen,"transform");
        var jpg=Worker.Encode(frame,92);
        await IndexTests.Run(folder,jpg);
        var t=DateTime.Today.AddHours(8);
        var first=Hub.Store(a,t.AddDays(-10),jpg);
        var other=Path.Combine(Path.GetDirectoryName(first)!,"family.jpg");File.WriteAllBytes(other,jpg);
        for(int i=0;i<10;i++){Hub.Store(a,t.AddMinutes(i),jpg);Hub.Store(b,t.AddMinutes(i),jpg);}
        Assert(Hub.Photos(DateTime.Today,DateTime.Today.AddDays(1)).Count==20 && Hub.Days().Count==2,"two cameras same time");
        Assert(Hub.Photos(t.AddMinutes(1),t.AddMinutes(4),b.Key).Count==4,"inclusive time filter");
        Assert(Hub.Scan().Count==21,"storage counts");
        Hub.S.KeepDays=2;Hub.Scan(true);
        Assert(File.Exists(first),"clean off");
        Hub.S.Cleanup=true;Hub.Scan(true);
        Assert(File.Exists(other)&&!File.Exists(first)&&Hub.Stats!.Count==20,"safe retention");
        Hub.S.Cleanup=false;Hub.S.LimitGB=0.000001;
        try{Hub.Store(a,DateTime.Today,jpg);throw new Exception("limit");}catch(IOException){Console.WriteLine("PASS quota");}
        Hub.S.LimitGB=0;Hub.S.ReserveGB=1e6;
        try{Hub.Store(a,DateTime.Today,jpg);throw new Exception("reserve");}catch(IOException){Console.WriteLine("PASS reserve");}
        Hub.S.ReserveGB=2;
        using(var reached=new ManualResetEventSlim())
        using(var resume=new ManualResetEventSlim()){
            var scan=Task.Run(()=>Hub.Scan(false,()=>{
                reached.Set();
                if(!resume.Wait(TimeSpan.FromSeconds(12)))throw new TimeoutException("blocked scan");
            }));
            try{
                Assert(await Task.Run(()=>reached.Wait(TimeSpan.FromSeconds(4))),"scan barrier");
                await Task.Run(()=>Hub.Store(a,t.AddHours(2),jpg)).WaitAsync(TimeSpan.FromSeconds(4));
            }finally{resume.Set();}
            var stats=await scan;
            var nextScan=Hub.Scan();
            Assert(stats.Count==21 && stats.Bytes==21L*jpg.Length && nextScan.Bytes==stats.Bytes && nextScan.Count==stats.Count,
                "scan does not block capture or double-count concurrent saves");
        }
        var all=Hub.Photos(t,t.AddHours(1));var mp4=Path.Combine(folder,"QA.mp4");
        var options=new ExportSettings();
        Assert(Movie.Filter(all,options,cams,null,CancellationToken.None).Count==20,"keep all by default");
        options.SmartExport=true;
        var reduced=await Task.Run(()=>Movie.Filter(all,options,cams,null,CancellationToken.None));
        Assert(reduced.Count==2&&reduced.Select(x=>x.CameraKey).Distinct().Count()==2,"independent export cameras");
        await Movie.EncodeAsync(reduced,options,Path.Combine(folder,"Filtered.mp4"),false,new Progress<double>(),CancellationToken.None);
        Assert(all.All(x=>File.ReadAllBytes(x.Path).SequenceEqual(jpg)),"filtering preserves all originals");
        await Movie.EncodeAsync(all,new ExportSettings{Timestamp=true,Seconds=2,Rate=24},mp4,false,new Progress<double>(),CancellationToken.None);
        Assert(File.Exists(mp4)&&File.ReadAllBytes(first=all[0].Path).SequenceEqual(jpg),"export and unchanged original");
        foreach(string language in UI.Codes)foreach(int theme in new[]{1,2}){
            Hub.S.Language=language;Hub.S.Theme=theme;shell.Build();
            for(int i=0;i<9;i++){
                int width=theme==1||language=="zh-CN"?1210:1000;int height=theme==1||language=="zh-CN"?780:620;
                await shell.Print(language+"-"+theme+"-"+i+".png",i,width,height);await Task.Delay(12);
            }
            Console.WriteLine("PASS "+language+" "+theme);
        }
        await shell.Exercise(image);Console.WriteLine(folder);
    }
}
