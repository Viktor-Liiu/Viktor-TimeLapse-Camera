using System;
using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Viktor;

internal sealed partial class VideoEffects
{
    void Tone(Bitmap image,EffectSample sample)
    {
        double brightness=Clamp(o.Brightness,-100,100),contrast=Clamp(o.Contrast,-100,100);
        double sat=Clamp(o.Saturation,-100,100)/100,temperature=Clamp(o.Temperature,-100,100)/100;
        double tint=Clamp(o.Tint,-100,100)/100,shadows=Clamp(o.Shadows,-100,100),highlights=Clamp(o.Highlights,-100,100);
        double sharpen=Clamp(o.Sharpen,0,100)/100,denoise=Clamp(o.Denoise,0,100)/100;
        double exposure=o.Deflicker>0 && sample.Exposure>0 ? sample.Exposure : 1;
        double wr=o.AutoWhiteBalance && sample.GainR>0 ? sample.GainR : 1;
        double wb=o.AutoWhiteBalance && sample.GainB>0 ? sample.GainB : 1;
        if(brightness==0 && contrast==0 && sat==0 && temperature==0 && tint==0 && shadows==0 && highlights==0 &&
            sharpen==0 && denoise==0 && exposure==1 && wr==1 && wb==1)return;
        // Approximate a photographic exposure in gamma-encoded RGB while keeping
        // neutral greys neutral. A neutral default takes the exact-copy path above.
        double red=wr*Math.Pow(1.36,temperature+.4*tint);
        double green=Math.Pow(1.36,-tint);
        double blue=wb*Math.Pow(1.36,-temperature+.4*tint);
        double norm=.2126*red+.7152*green+.0722*blue;
        double slope=Math.Pow(2,contrast/100d);
        double offset=128*(1-slope)+brightness*.85;
        var lutR=new double[256];var lutG=new double[256];var lutB=new double[256];var zones=new double[256];
        for(int i=0;i<256;i++){
            lutR[i]=i*red/norm*slope*exposure+offset;
            lutG[i]=i*green/norm*slope*exposure+offset;
            lutB[i]=i*blue/norm*slope*exposure+offset;
            double x=i/255d;
            zones[i]=1.35*shadows*Math.Pow(1-x,3)*Math.Sqrt(x)+1.35*highlights*Math.Pow(x,3)*Math.Sqrt(1-x);
        }
        int w=image.Width,h=image.Height,length=checked(w*4);
        bool spatial=sharpen>0 || denoise>0;
        var data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
        var pool=ArrayPool<byte>.Shared;
        var p=pool.Rent(length);var line=pool.Rent(length);var next=pool.Rent(length);var output=pool.Rent(length);
        try
        {
            void Read(int y,byte[] buffer)=>Marshal.Copy(data.Scan0+y*data.Stride,buffer,0,length);
            Read(0,line);
            if(spatial)Array.Copy(line,p,length);
            for(int y=0;y<h;y++){
                Read(Math.Min(y+1,h-1),next);
                for(int i=0;i<length;i+=4)
                {
                    int b=line[i],g=line[i+1],r=line[i+2];
                    if(spatial)
                    {
                        int left=Math.Max(0,i-4),right=Math.Min(length-4,i+4);
                        int gray=(54*r+183*g+19*b)>>8;
                        // Edge-aware four-neighbour denoise. Sharpen the luminance
                        // with a bounded unsharp mask to avoid chromatic halos.
                        double weight=1,sr=r,sg=g,sb=b;
                        int surrounding=0;
                        void Neighbour(byte[] row,int k){
                            int val=(54*row[k+2]+183*row[k+1]+19*row[k])>>8;
                            surrounding+=val;
                            double a=Math.Max(0,1-Math.Abs(val-gray)/(5+denoise*27));
                            weight+=a;sr+=a*row[k+2];sg+=a*row[k+1];sb+=a*row[k];
                        }
                        Neighbour(line,left);Neighbour(line,right);Neighbour(p,i);Neighbour(next,i);
                        double detail=Math.Clamp(gray-surrounding*.25,-28,28)*sharpen*1.4;
                        r=Byte(r+(sr/weight-r)*denoise+detail);
                        g=Byte(g+(sg/weight-g)*denoise+detail);
                        b=Byte(b+(sb/weight-b)*denoise+detail);
                    }
                    double rr=lutR[r],gg=lutG[g],bb=lutB[b];
                    double lum=.2126*rr+.7152*gg+.0722*bb;
                    double z=zones[Byte(lum)];
                    output[i]=Byte(bb+(bb-lum)*sat+z);
                    output[i+1]=Byte(gg+(gg-lum)*sat+z);
                    output[i+2]=Byte(rr+(rr-lum)*sat+z);
                    output[i+3]=line[i+3];
                }
                Marshal.Copy(output,0,data.Scan0+y*data.Stride,length);
                (p,line,next)=(line,next,p);
            }
        }
        finally
        {
            pool.Return(p);pool.Return(line);pool.Return(next);pool.Return(output);image.UnlockBits(data);
        }
    }

    static byte Byte(double n)=>(byte)Math.Clamp((int)(n+.5),0,255);
}
