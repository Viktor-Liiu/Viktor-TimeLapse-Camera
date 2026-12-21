using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace Viktor;
internal static class StudioTests
{
    static void Check(bool ok,string label)
    {
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine("PASS studio "+label);
    }
    static async Task<int> Decode(string file,int width,int height)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{"-v","error","-i",file,"-c:v","rawvideo","-pix_fmt","yuv420p","-threads","1","-f","rawvideo","-"})
            info.ArgumentList.Add(arg);
        using var p=Process.Start(info)!;
        var buf=new byte[65536];
        int total=0,n;
        while((n=await p.StandardOutput.BaseStream.ReadAsync(buf))>0)total+=n;
        await p.WaitForExitAsync();
        return p.ExitCode==0?total/(width*height*3/2):-1;
    }
    public static async Task Run(string root,DateTime start,byte[] jpeg,List<CameraConfig> cameras,string mp4)
    {
        EffectsTests.Run();WatermarkTests.Run(root);
        var rates=new[]{0,3,14,70}.Select(v=>new EffectSample{Motion=v}).ToList();
        var map=new FrameMap(4,new ExportSettings{VariableSpeed=true,Seconds=1,Rate=60},rates);
        var counts=Enumerable.Range(0,map.Count).Select(map.At).GroupBy(i=>i).Select(g=>g.Count()).ToArray();
        Check(counts.Length==4&&counts[0]<counts[1]&&counts[1]<counts[2]&&counts[2]<counts[3],"weighted duration and endpoints");
        var range=new PhotoRange(start,start.AddHours(1),"",false);
        var options=new ExportSettings{Acceleration=4,Timestamp=true,Seconds=2,Rate=24,
            Effects=new(){Aspect=6,CustomWidth=320,CustomHeight=180}};
        var request=new StudioRequest(StudioMode.Movie,root,range,options,cameras.ToArray(),"en-US",mp4);
        var client=new StudioClient();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var result=await client.RunAsync(request,_=>{},timeout.Token);
        Check(result.Source==20&&result.Kept==20&&result.Frames==48&&await Decode(mp4,320,180)==48,"isolated CPU export and full decode");
        options.SmartExport=true;options.Seconds=0;options.VariableSpeed=true;
        options.Effects.Deflicker=1;options.Effects.Stabilize=true;options.Effects.AutoWhiteBalance=true;options.Effects.Sharpen=12;
        options.Watermarks.Layers.Add(new(){Kind=WatermarkKind.Camera,X=0,Y=0});
        var frozen=options.Snapshot();
        frozen.Effects.Deflicker=0;frozen.Watermarks.Layers[0].X=1;
        Check(options.Effects.Deflicker==1&&options.Watermarks.Layers[0].X==0,"independent effect and watermark snapshots");
        var clip=Path.Combine(root,"Preview");
        var preview=await client.RunAsync(request with{Mode=StudioMode.Detail,Output=clip},_=>{},timeout.Token);
        Check(preview.Kept==2&&preview.Samples==2&&preview.Before.Length==2&&Directory.GetFiles(clip,"*.jpg").Length==4,"per-camera filtering, processed / original pairs and light curve");
        var filtered=Path.Combine(root,"Filtered.mp4");
        options.Codec=1;
        var encoded=await client.RunAsync(request with{Output=filtered},_=>{},timeout.Token);
        Check(encoded.Frames==2&&await Decode(filtered,320,180)==2,"H.265 with stabilized crop, variable speed and overlays");
        options.SmartExport=options.VariableSpeed=false;
        options.Step=3;
        var graph=await client.RunAsync(request with{Mode=StudioMode.Analyze,Output=""},_=>{},timeout.Token);
        Check(graph.Frames==7&&graph.Before.Length==7&&graph.After.Length==7,"luminance graph uses output frame selection");
        var badTarget=request with{Output=filtered};
        byte[] original=File.ReadAllBytes(filtered);
        try{await client.RunAsync(badTarget,_=>{},timeout.Token);throw new Exception("existing file replaced");}
        catch(IOException){Check(original.SequenceEqual(File.ReadAllBytes(filtered)),"worker never replaces a pre-existing file");}
        Check(range.Read(root,timeout.Token).All(x=>File.ReadAllBytes(x.Path).SequenceEqual(jpeg)),"originals untouched");
        using var cancel=new CancellationTokenSource();
        client.Pause(true);
        var paused=client.RunAsync(request with{Mode=StudioMode.Analyze,Output=""},_=>{},cancel.Token);
        await Task.Delay(500);
        Check(!paused.IsCompleted,"worker pause");
        cancel.Cancel();
        try{await paused;throw new Exception("worker ignored cancellation");}
        catch(OperationCanceledException){Check(true,"cancel while paused");}
    }
}
