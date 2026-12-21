using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using D=System.Drawing;
using DI=System.Drawing.Imaging;

namespace Viktor;

internal static class WatermarkTests
{
    static void Check(bool pass,string detail)
    {if(!pass)throw new InvalidOperationException("Watermarks: "+detail);}
    static D.Bitmap Frame(int w=640,int h=360)
    {
        var b=new D.Bitmap(w,h,DI.PixelFormat.Format32bppArgb);
        using var g=D.Graphics.FromImage(b);g.Clear(D.Color.Black);return b;
    }
    static D.Rectangle Bounds(D.Bitmap b)
    {
        int left=b.Width,top=b.Height,right=-1,bottom=-1;
        for(int y=0;y<b.Height;y++)
            for(int x=0;x<b.Width;x++)
                if((b.GetPixel(x,y).ToArgb() & 0xffffff)!=0)
                {left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
        return right<left?D.Rectangle.Empty:D.Rectangle.FromLTRB(left,top,right+1,bottom+1);
    }
    public static void Run(string isolatedRoot)
    {
        Directory.CreateDirectory(isolatedRoot);
        var first=new DateTime(2025,6,1,5,10,0);var stamp=new DateTime(2025,6,12,8,35,20);
        var shot=new Shot(stamp,"","demo");var cams=new[]{new CameraConfig{Key="demo",Name="東京 • Москва"}};
        string Caption(WatermarkKind kind,string fmt="")=>WatermarkRenderer.Caption(new(){Kind=kind,Format=fmt},shot,12,first,cams[0].Name);
        Check(Caption(WatermarkKind.Elapsed)=="267:25:20","elapsed hours across days");
        Check(Caption(WatermarkKind.Day)==string.Format(UI.T("wm.dayValue"),12),"calendar day");
        Check(Caption(WatermarkKind.DayClock).EndsWith(" · 08:35:20"),"day and time");
        Check(Caption(WatermarkKind.Number)=="#0012","original sequence number");
        Check(Caption(WatermarkKind.Camera)==cams[0].Name,"camera name");
        Check(Caption(WatermarkKind.DateTime,"yyyyMMdd_HHmmss")=="20250612_083520","custom date");
        Check(Caption(WatermarkKind.Date,"'")=="2025-06-12","invalid date format fallback");
        using(var bare=Frame(120,90))
        using(var renderer=new WatermarkRenderer(new(),false,cams,first))
        {renderer.Draw(bare,shot,12);Check(Bounds(bare).IsEmpty,"default clear");}
        using(var stampOnly=Frame())
        using(var renderer=new WatermarkRenderer(new(),true,cams,first))
        {renderer.Draw(stampOnly,shot,12);var area=Bounds(stampOnly);Check(area.Y>250&&area.X>320,"legacy lower-right");}
        using(var textOnly=Frame(360,240))
        using(var renderer=new WatermarkRenderer(new(){Layers=new(){new(){Kind=WatermarkKind.Camera,FontSize=90,
            Background=false,Shadow=false,Outline=false,Color="#00FF00"}}},false,cams,first))
        {
            renderer.Draw(textOnly,shot,1);var area=Bounds(textOnly);Check(area.Width>50&&area.Height>8,"Unicode text ink");
            bool green=false;
            for(int y=area.Top;y<area.Bottom&&!green;y++)
                for(int x=area.Left;x<area.Right&&!green;x++){var p=textOnly.GetPixel(x,y);green=p.G>120&&p.B==0&&p.R==0;}
            Check(green,"font color");
        }

        string file=Path.Combine(isolatedRoot,"logo-"+Guid.NewGuid().ToString("N")+".png");
        try
        {
            using(var original=new D.Bitmap(96,48,DI.PixelFormat.Format32bppArgb))
            {
                using(var g=D.Graphics.FromImage(original)){g.Clear(D.Color.Transparent);g.FillRectangle(D.Brushes.Red,0,0,48,48);}
                original.Save(file,DI.ImageFormat.Png);
            }
            string logo=WatermarkPanel.ImportLogo(file);
            var style=new WatermarkOptions{Layers=new(){new(){Kind=WatermarkKind.Logo,LogoData=logo,X=0,Y=0,LogoSize=40,Opacity=50}}};
            var roundTrip=JsonSerializer.Deserialize<WatermarkOptions>(JsonSerializer.Serialize(style))!;
            var clone=roundTrip.Copy();roundTrip.Layers[0].X=1;
            Check(clone.Layers[0].X==0,"independent model");
            using(var pic=Frame(320,180))
            using(var r=new WatermarkRenderer(clone,false,cams,first))
            {
                clone.Layers[0].X=1;r.Draw(pic,shot,1);
                var px=pic.GetPixel(13,13);Check(px.R is >=125 and <=130 && px.G==0,"logo opacity");
                Check((pic.GetPixel(55,13).ToArgb()&0xffffff)==0,"PNG transparency");
            }
            var bounds=new List<D.Rectangle>();
            for(int i=0;i<9;i++)
            {
                var l=new WatermarkLayer{Kind=WatermarkKind.Text,Text="日本語 / русский / 简繁",FontSize=56,
                    Color="#FFFFFF",Outline=true,Background=true,BackgroundColor="#307090",X=i%3/2d,Y=i/3/2d};
                using var pic=Frame(480,270);
                using var r=new WatermarkRenderer(new(){Layers=new(){l}},false,cams,first);r.Draw(pic,shot,1);
                var rect=Bounds(pic);Check(rect.Width>45&&rect.Height>8,"Unicode watermark");bounds.Add(rect);
                r.Draw(pic,shot,1); // repeated sizes and labels use cached image.
            }
            Check(bounds[0].Left<10&&bounds[4].Contains(240,135)&&bounds[8].Right>470,"anchors left/center/right");
            Check(bounds[0].Top<10&&bounds[8].Bottom>260,"anchors top/bottom");

            var last=new WatermarkLayer{Kind=WatermarkKind.Text,Text="白",FontSize=120,Background=true,BackgroundOpacity=100,
                BackgroundColor="#0000FF",X=.23,Y=.71};
            var below=last.Copy();below.BackgroundColor="#FF0000";
            using(var ordered=Frame(300,470))
            using(var r=new WatermarkRenderer(new(){Layers=new(){below,last}},false,cams,first))
            {
                r.Draw(ordered,shot,1);var rect=Bounds(ordered);var corner=ordered.GetPixel(rect.X,rect.Y);
                Check(rect.Y>250 && rect.X<100 && corner.B>240 && corner.R<15,"free position, stacking, portrait");
            }
            using(var clear=Frame(90,70))
            using(var r=new WatermarkRenderer(new(){Enabled=false,Layers=new(){last}},false,cams,first))
            {r.Draw(clear,shot,1);Check(Bounds(clear).IsEmpty,"global switch");}
            using(var clear=Frame(90,70))
            using(var r=new WatermarkRenderer(new(){Layers=new(){new(){Visible=false,Kind=WatermarkKind.Text,Text="hide"}}},false,cams,first))
            {r.Draw(clear,shot,1);Check(Bounds(clear).IsEmpty,"layer switch");}
        }
        finally{File.Delete(file);}
        Console.WriteLine("PASS watermark captions, dynamic dates, template snapshots, legacy clock, Unicode, transparency, nine anchors, free positioning and layers");
    }
}
