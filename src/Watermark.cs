using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using D=System.Drawing;
using D2=System.Drawing.Drawing2D;
using DI=System.Drawing.Imaging;

namespace Viktor;

public enum WatermarkKind { DateTime,Date,Time,Camera,Elapsed,Day,Number,Text,Logo,DayClock }

public sealed class WatermarkLayer
{
    public WatermarkKind Kind {get;set;}
    public bool Visible {get;set;}=true;
    public string Text {get;set;}="";
    public string Format {get;set;}="";
    public string Font {get;set;}="Segoe UI";
    public double FontSize {get;set;}=40;
    public bool Bold {get;set;}=true;
    public string Color {get;set;}="#FFFFFF";
    public bool Outline {get;set;}=true;
    public double OutlineWidth {get;set;}=2;
    public string OutlineColor {get;set;}="#101820";
    public bool Shadow {get;set;}=true;
    public bool Background {get;set;}
    public string BackgroundColor {get;set;}="#101820";
    public double BackgroundOpacity {get;set;}=55;
    public double Opacity {get;set;}=100;
    public double X {get;set;}=1;
    public double Y {get;set;}=1;
    public double LogoSize {get;set;}=20;
    public string LogoData {get;set;}="";
    public string LogoName {get;set;}="";

    public WatermarkLayer Copy()=>(WatermarkLayer)MemberwiseClone();
}

public sealed class WatermarkOptions
{
    public bool Enabled {get;set;}=true;
    public List<WatermarkLayer> Layers {get;set;}=new();
    [JsonIgnore] public bool HasVisibleLayers=>Enabled && Layers?.Any(x=>x is { Visible:true,Opacity:>0 } &&
        (x.Kind!=WatermarkKind.Logo || !string.IsNullOrEmpty(x.LogoData)) &&
        (x.Kind!=WatermarkKind.Text || !string.IsNullOrWhiteSpace(x.Text)))==true;
    public WatermarkOptions Copy()=>new(){Enabled=Enabled,Layers=(Layers??new()).OfType<WatermarkLayer>().Select(x=>x.Copy()).ToList()};
}

internal sealed class WatermarkRenderer : IDisposable
{
    readonly WatermarkOptions options;
    readonly bool legacy;
    readonly DateTime first;
    readonly CultureInfo culture=CultureInfo.CurrentCulture;
    readonly string dayPattern=DayPattern();
    readonly Dictionary<string,string> cameras=new(StringComparer.Ordinal);
    readonly Dictionary<WatermarkLayer,D.Bitmap> logos=new();
    readonly Dictionary<WatermarkLayer,(string Text,D.Size Frame,D.Bitmap Image)> sprites=new();
    readonly object gate=new();
    bool disposed;

    public WatermarkRenderer(WatermarkOptions options,bool legacyTimestamp,IReadOnlyList<CameraConfig> cameras,DateTime first)
    {
        this.options=options.Copy();legacy=legacyTimestamp;this.first=first;
        foreach(var c in cameras)if(!string.IsNullOrEmpty(c.Key))this.cameras[c.Key]=c.Name;
        var logoAssets=new Dictionary<string,D.Bitmap>(StringComparer.Ordinal);
        try
        {
            if(this.options.Enabled)
                foreach(var l in this.options.Layers.Where(x=>x.Visible && x.Kind==WatermarkKind.Logo && !string.IsNullOrEmpty(x.LogoData)))
                {
                    if(logoAssets.TryGetValue(l.LogoData,out var other)){logos[l]=other;continue;}
                    try
                    {
                        if(l.LogoData.Length>12_000_000)throw new FormatException();
                        byte[] bytes=Convert.FromBase64String(l.LogoData);
                        ReadOnlySpan<byte> signature=[137,80,78,71,13,10,26,10];
                        if(bytes.Length<24||!bytes.AsSpan(0,8).SequenceEqual(signature)||
                            !bytes.AsSpan(12,4).SequenceEqual("IHDR"u8)||
                            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4)) is 0 or >2048||
                            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4)) is 0 or >2048)
                            throw new InvalidDataException();
                        using var memory=new MemoryStream(bytes);
                        // App imports are normalized PNGs, at most 1024 pixels on the long edge.
                        using var decoded=D.Image.FromStream(memory,false,true);
                        if(decoded.Width>2048 || decoded.Height>2048)throw new InvalidDataException();
                        logos[l]=logoAssets[l.LogoData]=new D.Bitmap(decoded);
                    }
                    catch(Exception ex) when(ex is ArgumentException or FormatException or InvalidDataException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
                    {throw new InvalidDataException(UI.T("wm.invalidLogo"),ex);}
                }
        }
        catch{Dispose();throw;}
    }

    internal static double Bound(double x,double min,double max,double fallback)=>double.IsFinite(x)?Math.Clamp(x,min,max):fallback;
    static string DayPattern()
    {
        string label=UI.T("wm.dayValue");
        return label=="wm.dayValue"?"Day {0}":label;
    }
    internal static string Caption(WatermarkLayer l,Shot shot,int number,DateTime first,string camera)
        =>Caption(l,shot,number,first,camera,CultureInfo.CurrentCulture,DayPattern());
    static string Caption(WatermarkLayer l,Shot shot,int number,DateTime first,string camera,CultureInfo culture,string dayPattern)
    {
        string fallback=l.Kind switch{WatermarkKind.Date=>"yyyy-MM-dd",WatermarkKind.Time=>"HH:mm:ss",_=>"yyyy-MM-dd HH:mm:ss"};
        if(l.Kind is WatermarkKind.DateTime or WatermarkKind.Date or WatermarkKind.Time)
        {
            try{return shot.Time.ToString(string.IsNullOrWhiteSpace(l.Format)?fallback:l.Format,culture);}
            catch(FormatException){return shot.Time.ToString(fallback,CultureInfo.InvariantCulture);}
        }
        if(first==default)first=shot.Time;
        var elapsed=shot.Time>first?shot.Time-first:TimeSpan.Zero;
        return l.Kind switch{
            WatermarkKind.Camera=>camera,
            WatermarkKind.Elapsed=>FormattableString.Invariant($"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"),
            WatermarkKind.Day=>string.Format(culture,dayPattern,Math.Max(1,1+(shot.Time.Date-first.Date).Days)),
            WatermarkKind.DayClock=>string.Format(culture,dayPattern,Math.Max(1,1+(shot.Time.Date-first.Date).Days))+" · "+shot.Time.ToString("HH:mm:ss",culture),
            WatermarkKind.Number=>"#"+Math.Max(1,number).ToString("D4",CultureInfo.InvariantCulture),
            WatermarkKind.Text=>l.Text??"",_=>""
        };
    }
    static D.Color ColorOf(string value,string fallback,int opacity=255)
    {
        var hex=value?.Trim().TrimStart('#');
        if(hex?.Length!=6 || !int.TryParse(hex,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int color))
            color=int.Parse(fallback,NumberStyles.HexNumber,CultureInfo.InvariantCulture);
        return D.Color.FromArgb(opacity,color>>16,(color>>8)&255,color&255);
    }
    static D.Font FontOf(string name,float size,bool bold)
    {
        var style=bold?D.FontStyle.Bold:D.FontStyle.Regular;
        try{return new D.Font(string.IsNullOrWhiteSpace(name)?"Segoe UI":name,size,style,D.GraphicsUnit.Pixel);}
        catch(ArgumentException){return new D.Font("Segoe UI",size,D.FontStyle.Regular,D.GraphicsUnit.Pixel);}
    }
    static D.Bitmap TextSprite(D.Graphics g,WatermarkLayer l,string text,int width,int height,float scale)
    {
        float size=Math.Max(1,(float)Bound(l.FontSize,8,200,40)*scale);
        using var font=FontOf(l.Font,size,l.Bold);
        using var format=new D.StringFormat{Trimming=D.StringTrimming.EllipsisCharacter,FormatFlags=D.StringFormatFlags.LineLimit};
        float stroke=l.Outline?Math.Max(.5f,(float)Bound(l.OutlineWidth,.5,14,2)*scale):0;
        float shadow=l.Shadow?Math.Max(1,2*scale):0;
        int pad=Math.Max(1,(int)Math.Ceiling(Math.Max(stroke,shadow)+(l.Background?size*.18f:1)));
        pad=Math.Min(pad,Math.Min(width,height)/4);
        int maxW=Math.Max(1,width-2*pad),maxH=Math.Max(1,height-2*pad);
        var measured=g.MeasureString(text,font,new D.SizeF(maxW,maxH),format);
        int w=Math.Clamp((int)Math.Ceiling(measured.Width)+2*pad,1,width);
        int h=Math.Clamp((int)Math.Ceiling(measured.Height)+2*pad,1,height);
        var bmp=new D.Bitmap(w,h,DI.PixelFormat.Format32bppPArgb);
        try
        {
            using var ink=D.Graphics.FromImage(bmp);
            ink.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            ink.SmoothingMode=D2.SmoothingMode.AntiAlias;
            if(l.Background)ink.Clear(ColorOf(l.BackgroundColor,"101820",(int)Math.Round(2.55*Bound(l.BackgroundOpacity,0,100,55))));
            var rect=new D.RectangleF(pad,pad,Math.Max(1,w-2*pad),Math.Max(1,h-2*pad));
            void Print(D.Brush brush,float dx,float dy)
            {
                var r=rect;r.Offset(dx,dy);ink.DrawString(text,font,brush,r,format);
            }
            if(shadow>0){using var b=new D.SolidBrush(D.Color.FromArgb(150,0,0,0));Print(b,shadow,shadow);}
            if(stroke>0)
            {
                using var b=new D.SolidBrush(ColorOf(l.OutlineColor,"101820"));
                // GDI+ DrawString supports font fallback for mixed-script text.
                for(int i=0;i<8;i++){double a=i*Math.PI/4;Print(b,stroke*(float)Math.Cos(a),stroke*(float)Math.Sin(a));}
            }
            using var fill=new D.SolidBrush(ColorOf(l.Color,"FFFFFF"));Print(fill,0,0);return bmp;
        }
        catch{bmp.Dispose();throw;}
    }

    public void Draw(D.Bitmap frame,Shot shot,int number)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(!legacy&&!options.HasVisibleLayers)return;
            using var g=D.Graphics.FromImage(frame);
            g.PageUnit=D.GraphicsUnit.Pixel;g.CompositingMode=D2.CompositingMode.SourceOver;
            g.InterpolationMode=D2.InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=D2.PixelOffsetMode.HighQuality;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float scale=Math.Min(frame.Width,frame.Height)/1080f;
            int pad=Math.Min((int)Math.Round(22*scale),(Math.Min(frame.Width,frame.Height)-1)/2);
            int width=frame.Width-2*pad,height=frame.Height-2*pad;
            if(options.Enabled)
                foreach(var l in options.Layers.Where(x=>x.Visible && x.Opacity>0))
                {
                    D.Bitmap bitmap;int w,h;
                    if(l.Kind==WatermarkKind.Logo)
                    {
                        if(!logos.TryGetValue(l,out var logo))continue;
                        bitmap=logo;
                        double edge=Math.Min(width,height)*Bound(l.LogoSize,2,95,20)/100;
                        double ratio=edge/Math.Max(logo.Width,logo.Height);
                        w=Math.Max(1,(int)Math.Round(logo.Width*ratio));h=Math.Max(1,(int)Math.Round(logo.Height*ratio));
                    }
                    else
                    {
                        string label=Caption(l,shot,number,first,cameras.GetValueOrDefault(shot.CameraKey)??shot.CameraKey,culture,dayPattern);
                        if(string.IsNullOrWhiteSpace(label))continue;
                        if(label.Length>1024)label=label[..1024];
                        if(!sprites.TryGetValue(l,out var cached)||cached.Text!=label||cached.Frame!=frame.Size)
                        {
                            bitmap=TextSprite(g,l,label,width,height,scale);
                            cached.Image?.Dispose();sprites[l]=(label,frame.Size,bitmap);
                        }
                        else bitmap=cached.Image;
                        w=bitmap.Width;h=bitmap.Height;
                    }
                    int x=pad+(int)Math.Round((width-w)*Bound(l.X,0,1,1));
                    int y=pad+(int)Math.Round((height-h)*Bound(l.Y,0,1,1));
                    var target=new D.Rectangle(x,y,w,h);
                    double opacity=Bound(l.Opacity,0,100,100)/100;
                    if(opacity>=1 && bitmap.Size==target.Size)g.DrawImageUnscaled(bitmap,target.Location);
                    else
                    {
                        using var a=new DI.ImageAttributes();
                        a.SetColorMatrix(new DI.ColorMatrix{Matrix33=(float)opacity});
                        a.SetWrapMode(D2.WrapMode.TileFlipXY);
                        g.DrawImage(bitmap,target,0,0,bitmap.Width,bitmap.Height,D.GraphicsUnit.Pixel,a);
                    }
                }
            if(legacy)
            {
                int size=Math.Max(10,Math.Min(frame.Width/14,frame.Height/22));
                using var font=FontOf("Segoe UI",size,false);
                using var format=new D.StringFormat{Alignment=D.StringAlignment.Far,LineAlignment=D.StringAlignment.Far};
                string text=shot.Time.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
                var box=g.MeasureString(text,font);
                float dx=frame.Width-size,dy=frame.Height-size,border=Math.Max(1,size/7);
                using var back=new D.SolidBrush(D.Color.FromArgb(166,0,0,0));
                g.FillRectangle(back,dx-box.Width-border,dy-box.Height-border,box.Width+border*2,box.Height+border*2);
                g.DrawString(text,font,D.Brushes.White,new D.PointF(dx,dy),format);
            }
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            foreach(var s in sprites.Values)s.Image.Dispose();
            foreach(var logo in logos.Values.Distinct())logo.Dispose();
            sprites.Clear();logos.Clear();disposed=true;
        }
    }
}
