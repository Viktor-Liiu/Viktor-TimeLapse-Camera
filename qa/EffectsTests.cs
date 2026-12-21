using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace Viktor;

internal static class EffectsTests
{
    static void Require(bool pass,string name){if(!pass)throw new InvalidOperationException("Video effects: "+name);}
    static Bitmap Solid(int w,int h,Color c,PixelFormat format=PixelFormat.Format24bppRgb){
        var b=new Bitmap(w,h,format);using var g=Graphics.FromImage(b);g.Clear(c);return b;
    }
    static Bitmap Pattern()
    {
        var b=new Bitmap(288,192,PixelFormat.Format24bppRgb);var random=new Random(3);
        using var g=Graphics.FromImage(b);g.Clear(Color.FromArgb(90,90,90));
        for(int i=0;i<2200;i++){int v=random.Next(55,245);using var p=new SolidBrush(Color.FromArgb(v,v,v));g.FillRectangle(p,random.Next(b.Width),random.Next(b.Height),random.Next(2,9),random.Next(2,9));}
        return b;
    }
    static Bitmap Move(Bitmap src,float x,float y,float angle)
    {
        var b=new Bitmap(src.Width,src.Height);using var g=Graphics.FromImage(b);
        g.Clear(Color.FromArgb(90,90,90));g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.TranslateTransform(src.Width*.5f+x,src.Height*.5f+y);g.RotateTransform(angle);g.TranslateTransform(-src.Width*.5f,-src.Height*.5f);
        g.DrawImage(src,new Rectangle(0,0,src.Width,src.Height));return b;
    }
    static Shot S(int i,string key="A")=>new(new DateTime(2026,1,1).AddMinutes(i),"synthetic",key);
    public static void Run()
    {
        var o=new EffectOptions();
        var fx=new VideoEffects(o);
        Require(!fx.NeedsAnalysis,"default cost");
        using var src=Pattern(); using var dst=new Bitmap(src.Width,src.Height,PixelFormat.Format32bppArgb);
        fx.Render(src,dst,default);
        for(int y=0;y<src.Height;y+=3)for(int x=0;x<src.Width;x+=5)
            Require(src.GetPixel(x,y).ToArgb()==dst.GetPixel(x,y).ToArgb(),"neutral default pixels");
        Require(fx.Dimensions(288,192,0)==(288,192),"original size");
        Require(fx.Dimensions(1080,1920,2)==(1080,1920),"portrait 1080p");
        o.Aspect=2;Require(fx.Dimensions(1920,1080,2)==(1080,1920),"vertical crop resolution");
        o.Aspect=6;o.CustomWidth=701;o.CustomHeight=503;Require(fx.Dimensions(1920,1080,3)==(702,504),"custom even size");
        o.Aspect=3;
        using(var split=Solid(100,50,Color.Red))
        using(var square=new Bitmap(50,50)){
            using(var g=Graphics.FromImage(split)){g.FillRectangle(Brushes.Blue,50,0,50,50);}
            o.FocusX=0;fx.Render(split,square,default);Require(square.GetPixel(25,25).R>240,"left focus");
            o.FocusX=1;fx.Render(split,square,default);Require(square.GetPixel(25,25).B>240,"right focus");
        }
        o=new EffectOptions{Deflicker=4,AutoWhiteBalance=true};fx=new VideoEffects(o);
        var v=new List<EffectSample>();var shots=new List<Shot>();
        for(int i=0;i<17;i++){
            int l=i==8?190:95+i;
            using var a=Solid(65,43,Color.FromArgb(l,l,l));v.Add(fx.Analyze(a,"A"));shots.Add(S(i,"A"));
            using var b=Solid(65,43,Color.FromArgb(150,135,118));v.Add(fx.Analyze(b,"B"));shots.Add(S(i,"B"));
        }
        fx.Finish(v,shots);
        Require(Math.Abs(v[16].Corrected-103)<10&&v[16].Light>180,"exposure spike attenuation");
        Require(v[32].Corrected>v[0].Corrected+10,"preserve gradual brightness trend");
        Require(Math.Abs(v[1].Light-v[^1].Light)<.01&&Math.Abs(v[1].Corrected-v[1].Light)<.5,"independent camera smoothing");
        using(var white=Solid(40,24,Color.FromArgb(150,135,118)))
        using(var balanced=new Bitmap(40,24)){fx.Render(white,balanced,v[1]);var c=balanced.GetPixel(20,12);Require(Math.Abs(c.R-c.B)<9,"white balance");}

        o=new(){Stabilize=true,MaxCrop=8,Stability=100};fx=new VideoEffects(o);v.Clear();shots.Clear();
        float[] offsets={0,4,-4,4,-4,4,-4,0};float[] angles={0,.7f,-.7f,.7f,-.7f,.7f,-.7f,0};
        var images=new List<Bitmap>();
        try{
            for(int i=0;i<offsets.Length;i++){var b=Move(src,offsets[i],0,angles[i]);images.Add(b);v.Add(fx.Analyze(b,"cam"));shots.Add(S(i,"cam"));}
            Require(Math.Abs(v[1].StepX-4d/src.Width)<.009 && v[1].StepAngle>.002,"robust horizontal and rotational tracking");
            fx.Finish(v,shots);Require(v.Any(s=>Math.Abs(s.ShiftX)>.005)&&v.All(s=>s.Scale>=.9199&&s.Scale<=1),"bounded stabilization");
            double before=0,after=0;
            for(int i=1;i<offsets.Length;i++){
                before+=Math.Abs(offsets[i]-offsets[i-1]);
                after+=Math.Abs(offsets[i]-v[i].ShiftX*src.Width-(offsets[i-1]-v[i-1].ShiftX*src.Width));
            }
            Require(after<before*.65,"stable path reduces visible translation");
            foreach(int i in Enumerable.Range(0,images.Count)){
                fx.Render(images[i],dst,v[i]);
                foreach(var xy in new[]{(0,0),(0,dst.Height-1),(dst.Width-1,0),(dst.Width-1,dst.Height-1)})
                    Require(dst.GetPixel(xy.Item1,xy.Item2).R>30,"automatic crop protects edges");
            }
            var zero=new VideoEffects(new());var same=zero.Analyze(images[0],"K");same=zero.Analyze(images[0],"K");
            Require(same.Motion<.01,"motion idle calibration");
            var tracking=new VideoEffects(o);tracking.Analyze(src,"K");
            using var unrelated=Solid(src.Width,src.Height,Color.DarkSlateBlue);
            var failed=tracking.Analyze(unrelated,"K");
            Require(failed.StepX==0&&failed.StepY==0&&failed.StepAngle==0,"untracked view does not inject a spurious transform");
        }finally{foreach(var b in images)b.Dispose();}
        o=new(){Saturation=-100,Brightness=10,Sharpen=30,Denoise=30};
        string json=JsonSerializer.Serialize(o);Require(JsonSerializer.Deserialize<EffectOptions>(json)!.Sharpen==30,"effect settings persistence");
        using(var color=Solid(7,5,Color.FromArgb(221,75,40)))
        using(var rendered=new Bitmap(7,5)){
            new VideoEffects(o).Render(color,rendered,default);var p=rendered.GetPixel(3,2);
            Require(p.R==p.G&&p.G==p.B&&p.R>80,"monochrome and brightness");
        }
        Console.WriteLine("PASS video framing, default pixels, exposure, white balance, motion, stabilization and color");
    }
}
