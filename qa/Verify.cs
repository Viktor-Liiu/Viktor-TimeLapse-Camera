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
namespace Viktor;
public sealed class FakeSession : IAsyncDisposable {
    public static bool Busy;
    public static bool OtherAppActive()=>Busy;
    public static BitmapSource Frame=null!;
    public Task OpenAsync(string id,string size)=>Task.CompletedTask;
    public Task<BitmapSource> FrameAsync(CancellationToken token)=>Task.FromResult(Frame);
    public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
}
public partial class Shell {
    public async Task Meta() { await Task.Yield(); devices=new(){new("synthetic-a","Camera A"),new("synthetic-b","Camera B")}; foreach(var d in devices) { var c=new CameraConfig{Key=Hub.KeyFor(d.Id),Name=d.Name,Id=d.Id}; Hub.Cameras.Add(c);formats[c.Key]=new(){"2560x1440","1280x720"}; } if(Hub.S.Running)throw new Exception();engine.Start();tray=new System.Windows.Forms.NotifyIcon();trayStatus=new();trayPause=new();TrayIcon(0);TrayIcon(1);TrayIcon(2); }
    public async Task Exercise(BitmapSource image){
        var list=Hub.Cameras;
        var s=Hub.S;
        foreach(var c in list){c.Enabled=true;c.Seconds=2;c.Threshold=1;}
        FakeSession.Frame=image;s.Running=true;
        await Task.Delay(3000);
        foreach(var job in engine.Jobs.Values)if(job.State!="same"||job.C.Samples.Count!=2)throw new Exception("Motion: "+job.State+" "+job.Error);
        FakeSession.Busy=true;
        await Task.Delay(1400);
        if(engine.Jobs.Values.Any(w=>w.Streaming||w.State!="busy"))throw new Exception("yield");
        s.Running=false;await engine.Stop();tray?.Dispose();trayIcon?.Dispose();
        Console.WriteLine("PASS synthetic worker scheduling, motion suppression, yield to conference, tray icons");
    }
    public async Task Print(string path,int idx,int w,int h) {
        Navigate(idx);
        if(idx==2)await Task.Delay(140);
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
    static async Task Check(){
        var folder=Path.Combine(Directory.GetCurrentDirectory(),"Testing-"+Guid.NewGuid().ToString("N")[..5]);Directory.CreateDirectory(folder);
        Hub.S=new Settings{Root=folder};UI.Apply();
        var shell=new Shell();await shell.Meta();var cams=Hub.Cameras;Console.WriteLine(string.Join(", ",cams.Select(c=>c.Name)));Assert(cams.Count>=2,"synthetic devices");
        var a=cams[0];var b=cams[1];
        var c=new CameraConfig{Week=1<<1,Start=21*60,End=2*60};
        var day=new DateTime(2026,12,7);
        Assert(c.Scheduled(day.AddHours(21))&&c.Scheduled(day.AddHours(25))&&!c.Scheduled(day.AddHours(26))&&!c.Scheduled(day.AddHours(3)),"overnight");
        var image=new BitmapImage(new Uri(Path.GetFullPath("fixture.jpg")));image.Freeze();
        var frame=Worker.Adjust(image,new(){Rotate=90,FlipX=true});
        Assert(frame.PixelWidth==image.PixelHeight&&frame.IsFrozen,"transform");
        var jpg=Worker.Encode(frame,92);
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
        var all=Hub.Photos(t,t.AddHours(1));var mp4=Path.Combine(folder,"QA.mp4");
        await Movie.EncodeAsync(all,new ExportSettings{Timestamp=true,Seconds=2,Rate=24},mp4,false,new Progress<double>(),CancellationToken.None);
        Assert(File.Exists(mp4)&&File.ReadAllBytes(first=all[0].Path).SequenceEqual(jpg),"export and unchanged original");
        foreach(string language in UI.Codes)foreach(int theme in new[]{1,2}){
            Hub.S.Language=language;Hub.S.Theme=theme;shell.Build();
            for(int i=0;i<7;i++){
                int width=theme==1||language=="zh-CN"?1210:1000;int height=theme==1||language=="zh-CN"?780:620;
                await shell.Print(language+"-"+theme+"-"+i+".png",i,width,height);await Task.Delay(12);
            }
            Console.WriteLine("PASS "+language+" "+theme);
        }
        await shell.Exercise(image);Console.WriteLine(folder);
    }
}
