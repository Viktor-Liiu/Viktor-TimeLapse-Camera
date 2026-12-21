using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;
using static Viktor.UI;
namespace Viktor;

// A weighted prefix table needs one number per selected photo. A 24-hour
// target at 60 fps never requires allocating five million output frame records.
internal sealed class FrameMap
{
    readonly double[]? ends;
    readonly int step,length;
    internal int Count {get;}
    internal static double Weight(double motion)=>motion<2?1d/16:motion<8?.25:motion<30?1:2;
    internal FrameMap(int available,ExportSettings settings,IList<EffectSample>? samples)
    {
        step=settings.Seconds==0?Math.Clamp(settings.Step,1,1000000):1;
        length=(available-1)/step+1;
        if(settings.VariableSpeed){
            ends=new double[length];
            double total=0;
            for(int i=0;i<length;i++)ends[i]=total+=Weight(samples![i*step].Motion);
        }
        Count=settings.Seconds>0?checked(settings.Seconds*settings.Rate):
            ends==null?length:Math.Max(Math.Min(length,2),(int)Math.Round(ends[^1]));
    }
    internal int At(int frame)
    {
        if(frame<=0)return 0;
        if(frame>=Count-1)return (length-1)*step;
        if(ends==null)return (int)Math.Round(frame*(double)(length-1)/(Count-1))*step;
        int index=Array.BinarySearch(ends,(frame+.5)*ends[^1]/Count);
        return Math.Min(length-1,index<0?~index:index+1)*step;
    }
}

internal static class StudioPipeline
{
    static FileStream OpenPhoto(string path)
    {
        FileStream file=new(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,FileOptions.SequentialScan);
        if(file.Length<=128L*1024*1024)return file;
        file.Dispose();throw new InvalidDataException(T("st.large"));
    }
    static (int w,int h) Dimensions(string path)
    {
        using var file=OpenPhoto(path);
        var frame=BitmapFrame.Create(file,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        return (frame.PixelWidth,frame.PixelHeight);
    }
    static BitmapSource ReadImage(string path,int width)
    {
        using var file=OpenPhoto(path);
        var source=new BitmapImage();
        source.BeginInit();source.StreamSource=file;source.CacheOption=BitmapCacheOption.OnLoad;
        source.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        if(width!=0)source.DecodePixelWidth=width;
        source.EndInit();source.Freeze();return source;
    }
    static Bitmap ToBitmap(BitmapSource source)
    {
        var frame=new FormatConvertedBitmap(source,System.Windows.Media.PixelFormats.Bgra32,null,0);
        var target=new Bitmap(frame.PixelWidth,frame.PixelHeight,PixelFormat.Format32bppArgb);
        try
        {
            var bits=target.LockBits(new Rectangle(0,0,target.Width,target.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try{frame.CopyPixels(System.Windows.Int32Rect.Empty,bits.Scan0,bits.Stride*target.Height,bits.Stride);}
            finally{target.UnlockBits(bits);}
            return target;
        }
        catch{target.Dispose();throw;}
    }
    static SmartDetector Detector(StudioRequest job,string key)
    {
        var s=job.Settings;
        var options=new SmartOptions{Enabled=true,Sensitivity=Math.Clamp(s.SmartSensitivity,0,5),
            Denoise=s.ReduceNoise,IgnoreLighting=s.IgnoreLighting,Local=true,ForceMinutes=0};
        if(s.UseCameraRegions && job.Cameras.FirstOrDefault(c=>c.Key==key)?.Smart?.Regions is {Count:>0} areas)
        {
            options.Regions=areas.ToList();
            if(!SmartDetector.HasArea(options.Regions))throw new InvalidOperationException(T("ex.noArea"));
        }
        return new SmartDetector(options);
    }
    internal static StudioResult Run(StudioRequest job,StudioWorker control)
    {
        var s=job.Settings;
        var result=new StudioResult();
        if(job.Mode==StudioMode.Detect){
            result.Encoder=string.Join(", ",StudioEncoder.Detect(s.Codec,control));
            return result;
        }
        if(s.Rate<1||s.Rate>60||s.Seconds<0||s.Seconds>86400)throw new InvalidDataException(T("ex.badNumber"));
        control.Report("ex.preparing");
        var shots=new List<Shot>();
        foreach(var photo in job.Range.Read(job.Root,control.Token)){
            if((shots.Count&127)==0)control.Check();
            shots.Add(photo);
        }
        control.Check();
        if(shots.Count==0)throw new InvalidOperationException(T("ex.empty"));
        result.Source=shots.Count;
        shots.Sort((a,b)=>a.Time==b.Time?string.CompareOrdinal(a.CameraKey,b.CameraKey):a.Time.CompareTo(b.Time));
        var sourceSize=Dimensions(shots[0].Path);
        var effects=new VideoEffects(s.Effects);
        (result.Width,result.Height)=effects.Dimensions(sourceSize.w,sourceSize.h,s.Size);
        if(result.Width<2||result.Height<2||result.Width*1L*result.Height>36_000_000)throw new InvalidDataException(T("st.large"));
        bool sample=effects.NeedsAnalysis||s.VariableSpeed||job.Preview||job.Mode==StudioMode.Analyze;
        bool scan=sample||s.SmartExport;
        var data=new List<EffectSample>(sample?shots.Count:0);
        var numbers=new List<int>(s.SmartExport?shots.Count:0);
        if(scan)
        {
            var detectors=new Dictionary<string,SmartDetector>();
            int kept=0;
            for(int i=0;i<shots.Count;i++)
            {
                control.Check();
                var shot=shots[i];
                var thumb=ReadImage(shot.Path,320);
                control.Report("st.analyzing",(i+1d)/shots.Count);
                if(s.SmartExport)
                {
                    var first=!detectors.TryGetValue(shot.CameraKey,out var detector);
                    if(first)detectors.Add(shot.CameraKey,detector=Detector(job,shot.CameraKey));
                    var compare=detector!.Compare(thumb);
                    if(compare.ActiveTiles==0)throw new InvalidOperationException(T("ex.noArea"));
                    if(!first&&!compare.Changed)continue;
                    detector.Accept();
                    numbers.Add(i+1);
                }
                shots[kept++]=shot;
                if(sample){
                    using var bitmap=ToBitmap(thumb);
                    data.Add(effects.Analyze(bitmap,shot.CameraKey));
                }
            }
            shots.RemoveRange(kept,shots.Count-kept);
            control.Check();
            if(sample)effects.Finish(data,shots);
        }
        result.Kept=shots.Count;
        if(result.Kept==0)throw new InvalidOperationException(T("ex.empty"));
        var timeline=new FrameMap(shots.Count,s,data);
        result.Frames=timeline.Count;
        if(sample){
            // The graph uses output time, even when retiming skips or repeats shots.
            int ticks=Math.Min(256,timeline.Count);
            var points=Enumerable.Range(0,ticks).Select(i=>timeline.At((int)Math.Round(
                i*(double)(timeline.Count-1)/Math.Max(1,ticks-1)))).ToArray();
            result.Before=points.Select(i=>data[i].Light).ToArray();
            result.After=points.Select(i=>data[i].Corrected).ToArray();
        }
        if(job.Mode==StudioMode.Analyze)return result;
        using var marks=new WatermarkRenderer(s.Watermarks,s.Timestamp,job.Cameras,shots[0].Time);
        int w=result.Width,h=result.Height;
        bool quick=job.Mode==StudioMode.Quick;
        int start=0,stride=1;
        if(job.Preview)
        {
            double scale=Math.Min(1,(quick?768d:1920d)/Math.Max(w,h));
            w=Math.Max(2,(int)Math.Round(w*scale));h=Math.Max(2,(int)Math.Round(h*scale));
            stride=quick?Math.Max(1,(int)Math.Ceiling(s.Rate/12d)):1;
            start=Math.Clamp((int)Math.Floor(job.Offset*timeline.Count),0,timeline.Count-1);
            result.Start=(double)start/s.Rate;
            result.Samples=(Math.Min(5*s.Rate,timeline.Count-start)+stride-1)/stride;
            result.Fps=(double)s.Rate/stride;
        }
        using var canvas=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        int previous=-1;
        void Render(int frame,int previewIndex=-1)
        {
            control.Check();
            int index=timeline.At(frame);
            if(previous!=index||previewIndex>=0)
            {
                var shot=shots[index];
                if(previewIndex>=0 && index==previous)
                {
                    foreach(var suffix in new[]{".jpg","-raw.jpg"})
                        File.Copy(Path.Combine(job.Output,(previewIndex-1)+suffix),Path.Combine(job.Output,previewIndex+suffix));
                    return;
                }
                if(previewIndex>=0)
                {
                    int maxEdge=quick?960:1920;
                    int width=(int)Math.Max(1,Math.Min(sourceSize.w,maxEdge*Math.Min(1,sourceSize.w/(double)sourceSize.h)));
                    using var source=ToBitmap(ReadImage(shot.Path,width));
                    source.Save(Path.Combine(job.Output,previewIndex+"-raw.jpg"),ImageFormat.Jpeg);
                    effects.Render(source,canvas,sample?data[index]:default);
                }
                else
                {
                    using var file=OpenPhoto(shot.Path);
                    using var source=new Bitmap(file);
                    effects.Render(source,canvas,sample?data[index]:default);
                }
                marks.Draw(canvas,shot,s.SmartExport?numbers[index]:index+1);
                previous=index;
            }
        }
        if(job.Preview){
            Directory.CreateDirectory(job.Output);
            for(int k=0;k<result.Samples;k++){
                control.Report("st.previewing",(k+1d)/result.Samples);
                Render(start+k*stride,k);
                string file=Path.Combine(job.Output,k+".jpg");
                if(!File.Exists(file))canvas.Save(file,ImageFormat.Jpeg);
            }
        }else{
            result.Encoder=StudioEncoder.Encode(job,control,canvas,timeline.Count,i=>Render(i),result);
        }
        return result;
    }
}
