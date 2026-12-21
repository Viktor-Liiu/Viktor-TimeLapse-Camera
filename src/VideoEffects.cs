using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace Viktor;

public sealed class EffectOptions
{
    public EffectOptions Copy()=>(EffectOptions)MemberwiseClone();
    public int Aspect { get; set; }
    public int CustomWidth { get; set; } = 1920;
    public int CustomHeight { get; set; } = 1080;
    public double FocusX { get; set; } = .5;
    public double FocusY { get; set; } = .5;
    public int Deflicker { get; set; }
    public double FlickerStrength { get; set; } = 75;
    public int FlickerRadius { get; set; } = 7;
    public bool Stabilize { get; set; }
    public bool AutoCrop { get; set; } = true;
    public double Stability { get; set; } = 80;
    public double MaxCrop { get; set; } = 12;
    public double Brightness { get; set; }
    public double Contrast { get; set; }
    public double Saturation { get; set; }
    public double Temperature { get; set; }
    public double Tint { get; set; }
    public double Highlights { get; set; }
    public double Shadows { get; set; }
    public double Sharpen { get; set; }
    public double Denoise { get; set; }
    public bool AutoWhiteBalance { get; set; }
}

// One value per photograph. Only the previous small image for each camera is retained.
internal struct EffectSample
{
    public double Light, Corrected, Motion;
    internal float Ratio, StepX, StepY, StepAngle, ShiftX, ShiftY, Angle, Scale;
    internal float Red, Blue, GainR, GainB, Exposure;
    internal bool NewScene;
}

internal sealed partial class VideoEffects
{
    readonly EffectOptions o;
    readonly Dictionary<string,AnalysisImage> previous = new(StringComparer.Ordinal);
    public VideoEffects(EffectOptions options) => o = options;
    public bool NeedsAnalysis => o.Deflicker is >=1 and <=5 || o.Stabilize || o.AutoWhiteBalance;
    static double Clamp(double v,double min,double max,double fallback=0) => double.IsFinite(v) ? Math.Clamp(v,min,max) : fallback;
    double Ratio(double source) => o.Aspect switch
    {
        1=>16d/9, 2=>9d/16, 3=>1, 4=>4d/3, 5=>21d/9,
        6=>(double)Math.Clamp(o.CustomWidth,2,8192)/Math.Clamp(o.CustomHeight,2,8192),
        _=>source
    };
    public (int W,int H) Dimensions(int w,int h,int size)
    {
        if(w<1 || h<1)throw new ArgumentOutOfRangeException(nameof(w));
        static int Even(double n) => Math.Max(2,(int)(Math.Min(n,int.MaxValue-2)/2+.5)*2);
        if(o.Aspect==6) return (Even(Math.Clamp(o.CustomWidth,2,8192)),Even(Math.Clamp(o.CustomHeight,2,8192)));
        double r=Ratio((double)w/h);
        if(size is >=1 and <=3)
        {
            (int a,int b)=size switch {1=>(3840,2160),2=>(1920,1080),_=>(1280,720)};
            (w,h)=r>=1?(a,b):(b,a);
        }
        return (Even(Math.Min(w,h*r)),Even(Math.Min(h,w/r)));
    }

    public EffectSample Analyze(Bitmap small,string cameraKey)
    {
        var image=AnalysisImage.Read(small);
        var sample=new EffectSample{Light=image.Light,Corrected=image.Light,Ratio=(float)small.Width/small.Height,
            Red=image.Red,Blue=image.Blue,NewScene=true,Scale=1};
        if(previous.TryGetValue(cameraKey,out var prev) && prev.W==image.W && prev.H==image.H)
        {
            var shift=o.Stabilize ? Estimate(prev,image) : default;
            sample.Motion=Motion(prev,image,shift,out bool cut);
            sample.NewScene=cut;
            if(!cut)
            {
                sample.StepX=(float)(shift.X/image.W); sample.StepY=(float)(shift.Y/image.H);
                sample.StepAngle=(float)shift.Angle;
            }
        }
        previous[cameraKey]=image;
        return sample;
    }

    public void Finish(IList<EffectSample> samples,IList<Shot> shots)
    {
        if(shots.Count!=samples.Count)throw new ArgumentException("Each photo needs one analysis sample.");
        // Preserve the caller's order while smoothing cameras and scene segments independently.
        var groups=new Dictionary<string,List<int>>(StringComparer.Ordinal);
        for(int i=0;i<shots.Count;i++)
        {
            var key=shots[i].CameraKey;
            if(!groups.TryGetValue(key,out var list))groups[key]=list=new();
            list.Add(i);
        }
        foreach(var list in groups.Values)
        {
            int start=0;
            for(int t=1;t<=list.Count;t++)
                if(t==list.Count || samples[list[t]].NewScene)
                {
                    Smooth(samples,list,start,t);
                    start=t;
                }
        }
        previous.Clear();
    }

    void Smooth(IList<EffectSample> samples,List<int> ids,int start,int end)
    {
        int count=end-start;
        double x=0,y=0,a=0;
        for(int j=start;j<end;j++)
        {
            int idx=ids[j];var s=samples[idx];
            if(j!=start){x+=s.StepX;y+=s.StepY;a+=s.StepAngle;}
            s.ShiftX=(float)x; s.ShiftY=(float)y; s.Angle=(float)a;
            s.Corrected=s.Light;s.Exposure=s.GainR=s.GainB=s.Scale=1;
            samples[idx]=s;
        }
        int radius=o.Deflicker switch { 2=>3,3=>7,4=>12,5=>Math.Clamp(o.FlickerRadius,1,60),_=>7 };
        double strength=o.Deflicker switch {1=>.88,2=>.42,3=>.72,4=>.96,5=>Clamp(o.FlickerStrength,0,100)/100,_=>0};
        // All measurements come from the untouched path, so repeated corrections cannot feed back.
        var pathX=ArrayPool<float>.Shared.Rent(count);
        var pathY=ArrayPool<float>.Shared.Rent(count);
        var pathA=ArrayPool<float>.Shared.Rent(count);
        double minScale=1,stability=Clamp(o.Stability,0,100)/100;
        try
        {
            for(int i=0;i<count;i++){var s=samples[ids[start+i]];pathX[i]=s.ShiftX;pathY[i]=s.ShiftY;pathA[i]=s.Angle;}
            Span<double> exposureWindow=stackalloc double[121];
            for(int i=0;i<count;i++)
            {
                int index=ids[start+i];var s=samples[index];
                if(strength>0 && count>1)
                {
                    // Fit a local trend in log luminance. Symmetric interior windows preserve
                    // gradual dawn/dusk exposure changes. Trim extremes before estimating flicker.
                    int left=Math.Max(0,i-radius),right=Math.Min(count-1,i+radius),len=right-left+1;
                    for(int k=left;k<=right;k++)exposureWindow[k-left]=Math.Log(Math.Max(4,samples[ids[start+k]].Light));
                    var window=exposureWindow[..len];window.Sort();
                    int trim=len>=5?len/6:0;
                    double meanLog=0;
                    for(int k=trim;k<len-trim;k++)meanLog+=window[k];
                    meanLog/=len-2*trim;
                    // Correct the one-sided edge bias using the local linear trend.
                    double sx=0,sy=0,sxy=0,sxx=0;
                    for(int k=left;k<=right;k++){double t=k-i,v=Math.Clamp(Math.Log(Math.Max(4,samples[ids[start+k]].Light)),window[trim],window[len-1-trim]);sx+=t;sy+=v;sxy+=t*v;sxx+=t*t;}
                    double denom=sxx-sx*sx/len;
                    double slope=denom>0?(sxy-sx*sy/len)/denom:0;
                    double delta=meanLog-slope*sx/len-Math.Log(Math.Max(4,s.Light));
                    double mix=o.Deflicker==1 ? strength*Math.Clamp(Math.Abs(delta)*20,0,1) : strength;
                    s.Exposure=(float)Math.Exp(Math.Clamp(delta*mix,Math.Log(.5),Math.Log(2)));
                    s.Corrected=Math.Clamp(s.Light*s.Exposure,0,255);
                }
                if(o.AutoWhiteBalance)
                {
                    double wr=0,wb=0,w=0;
                    for(int k=Math.Max(0,i-5);k<=Math.Min(count-1,i+5);k++){
                        var q=samples[ids[start+k]];int mass=6-Math.Abs(k-i);
                        wr+=mass*Math.Log(Math.Max(.01,q.Red));wb+=mass*Math.Log(Math.Max(.01,q.Blue));w+=mass;
                    }
                    s.GainR=(float)Math.Clamp(Math.Exp(wr/w),.80,1.25);s.GainB=(float)Math.Clamp(Math.Exp(wb/w),.80,1.25);
                }
                s.ShiftX=s.ShiftY=s.Angle=0;
                if(o.Stabilize && stability>0 && count>2)
                {
                    int r=3+(int)Math.Round(9*stability);
                    double px=0,py=0,pa=0,wt=0;
                    // Extend the endpoints while smoothing the interior of the path.
                    for(int d=-r;d<=r;d++){
                        int k=Math.Clamp(i+d,0,count-1),m=r+1-Math.Abs(d);
                        px+=pathX[k]*m;py+=pathY[k]*m;pa+=pathA[k]*m;wt+=m;
                    }
                    s.ShiftX=(float)Math.Clamp((pathX[i]-px/wt)*stability,-.10,.10);
                    s.ShiftY=(float)Math.Clamp((pathY[i]-py/wt)*stability,-.10,.10);
                    s.Angle=(float)Math.Clamp((pathA[i]-pa/wt)*stability,-.0698,.0698);
                    if(o.AutoCrop)
                    {
                        double low=0,high=1,minimum=1-Clamp(o.MaxCrop,0,35)/100;
                        if(Fit(s,1)<minimum){
                            for(int k=0;k<16;k++){double m=(low+high)/2;if(Fit(s,m)>=minimum)low=m;else high=m;}
                            s.ShiftX*=(float)low;s.ShiftY*=(float)low;s.Angle*=(float)low;
                        }
                        minScale=Math.Min(minScale,Math.Clamp(Fit(s,1),minimum,1));
                    }
                }
                samples[index]=s;
            }
            // One crop per continuous scene prevents visible zoom pumping.
            if(minScale<1) for(int i=start;i<end;i++){int idx=ids[i];var s=samples[idx];s.Scale=(float)minScale;samples[idx]=s;}
        }
        finally{ArrayPool<float>.Shared.Return(pathX);ArrayPool<float>.Shared.Return(pathY);ArrayPool<float>.Shared.Return(pathA);}
    }

    double Fit(EffectSample s,double fraction)
    {
        double ar=Math.Max(.001,s.Ratio),aspect=Ratio(ar);
        double cw=Math.Min(1,aspect/ar),ch=Math.Min(1,ar/aspect);
        double cx=(1-cw)*Clamp(o.FocusX,0,1,.5)+cw/2+s.ShiftX*fraction;
        double cy=(1-ch)*Clamp(o.FocusY,0,1,.5)+ch/2+s.ShiftY*fraction;
        double angle=s.Angle*fraction,cos=Math.Abs(Math.Cos(angle)),sin=Math.Abs(Math.Sin(angle));
        return Math.Min(2*Math.Min(cx,1-cx)/(cw*cos+ch*sin/ar),2*Math.Min(cy,1-cy)/(ch*cos+cw*sin*ar));
    }

    public void Render(Bitmap src,Bitmap dst,EffectSample sample)
    {
        double w=src.Width,h=src.Height,aspect=(double)dst.Width/dst.Height;
        double cw=Math.Min(w,h*aspect),ch=Math.Min(h,w/aspect);
        double cx=(w-cw)*Clamp(o.FocusX,0,1,.5)+cw/2+sample.ShiftX*w;
        double cy=(h-ch)*Clamp(o.FocusY,0,1,.5)+ch/2+sample.ShiftY*h;
        double scale=sample.Scale>0 ? sample.Scale : 1;
        using(var g=Graphics.FromImage(dst))
        {
            g.CompositingMode=CompositingMode.SourceCopy;
            g.Clear(Color.Black);
            if(src.Width==dst.Width && src.Height==dst.Height && sample.Angle==0 && sample.ShiftX==0 && sample.ShiftY==0 && scale==1)
                g.DrawImageUnscaled(src,0,0);
            else
            {
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.Half;
                g.TranslateTransform(dst.Width/2f,dst.Height/2f);
                g.ScaleTransform((float)(dst.Width/(cw*scale)),(float)(dst.Height/(ch*scale)));
                g.RotateTransform((float)(-sample.Angle*180/Math.PI));
                g.TranslateTransform((float)-cx,(float)-cy);
                using var edges=new ImageAttributes();edges.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src,new Rectangle(0,0,src.Width,src.Height),0,0,src.Width,src.Height,GraphicsUnit.Pixel,edges);
            }
        }
        Tone(dst,sample);
    }
}
