using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Viktor;

internal sealed partial class VideoEffects
{
    sealed class AnalysisImage
    {
        public int W,H;
        public byte[] Y=Array.Empty<byte>();
        public short[] Detail=Array.Empty<short>();
        public double Light;
        public float Red=1,Blue=1;

        public static AnalysisImage Read(Bitmap image)
        {
            double scale=Math.Min(1,160d/Math.Max(image.Width,image.Height));
            int w=Math.Max(1,(int)Math.Round(image.Width*scale)),h=Math.Max(1,(int)Math.Round(image.Height*scale));
            using var scaled=new Bitmap(w,h,PixelFormat.Format24bppRgb);
            using(var g=Graphics.FromImage(scaled))
            {
                g.InterpolationMode=InterpolationMode.HighQualityBilinear;g.PixelOffsetMode=PixelOffsetMode.Half;
                using var border=new ImageAttributes();border.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(image,new Rectangle(0,0,w,h),0,0,image.Width,image.Height,GraphicsUnit.Pixel,border);
            }
            var output=new AnalysisImage{W=w,H=h,Y=new byte[w*h],Detail=new short[w*h]};
            var pixels=scaled.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            int[] hist=new int[256];double red=0,green=0,blue=0,neutral=0;
            try
            {
                var row=new byte[3*w];
                for(int y=0;y<h;y++){
                    Marshal.Copy(pixels.Scan0+y*pixels.Stride,row,0,row.Length);
                    for(int x=0;x<w;x++){
                        int j=x*3,b=row[j],g=row[j+1],r=row[j+2],l=(54*r+183*g+19*b+128)>>8;
                        hist[l]++;output.Y[y*w+x]=(byte)l;
                        // Use midtones near the neutral axis; avoid neutralizing a deliberately saturated sunset.
                        double chroma=(Math.Max(r,Math.Max(b,g))-Math.Min(r,Math.Min(b,g)))/(double)Math.Max(l,1);
                        double weight=l is <28 or >230 ? 0 : Math.Clamp(1-chroma/.6,0,1);
                        red+=weight*r;green+=weight*g;blue+=weight*b;neutral+=weight;
                    }
                }
            }finally{scaled.UnlockBits(pixels);}
            int trim=w*h/16,seen=0,total=0;double sum=0;
            for(int l=0;l<256;l++){
                int valid=Math.Max(0,Math.Min(seen+hist[l],w*h-trim)-Math.Max(seen,trim));
                sum+=valid*l;total+=valid;seen+=hist[l];
            }
            output.Light=sum/Math.Max(1,total);
            if(neutral>w*h*.02 && red>0 && green>0 && blue>0){
                output.Red=(float)Math.Clamp(green/red,.80,1.25);output.Blue=(float)Math.Clamp(green/blue,.80,1.25);
            }
            for(int y=2;y<h-2;y++)for(int x=2;x<w-2;x++){
                int i=y*w+x;
                output.Detail[i]=(short)(output.Y[i]-(output.Y[i-2]+output.Y[i+2]+output.Y[i-2*w]+output.Y[i+2*w])/4);
            }
            return output;
        }
    }

    readonly record struct Transform(double X,double Y,double Angle);
    readonly record struct Track(double X,double Y,double U,double V);
    static double Error(Track a,Transform t)
    {
        double dx=a.X+t.X-a.Y*t.Angle-a.U,dy=a.Y+t.Y+a.X*t.Angle-a.V;
        return dx*dx+dy*dy;
    }

    static Transform Estimate(AnalysisImage a,AnalysisImage b)
    {
        int w=a.W,h=a.H,search=Math.Min(11,Math.Min(w,h)/8),margin=search+7;
        if(w<3*margin || h<2*margin+9)return default;
        var tracks=new List<Track>(40);
        Span<int> costs=stackalloc int[23*23];
        int side=2*search+1;
        for(int gy=0;gy<5;gy++)for(int gx=0;gx<7;gx++)
        {
            int x=margin+(w-2*margin-1)*gx/6,y=margin+(h-2*margin-1)*gy/4;
            int texture=0;
            for(int v=-4;v<=4;v+=2)for(int u=-4;u<=4;u+=2)texture+=Math.Abs(a.Detail[(y+v)*w+x+u]);
            if(texture<80)continue;
            int dx=0,dy=0,best=int.MaxValue,second=int.MaxValue;
            for(int j=-search;j<=search;j++)for(int i=-search;i<=search;i++)
            {
                int cost=0;
                for(int v=-4;v<=4;v+=2){int ai=(y+v)*w+x,bi=ai+j*w+i;
                    for(int u=-4;u<=4;u+=2)cost+=Math.Min(80,Math.Abs(a.Detail[ai+u]-b.Detail[bi+u]));}
                costs[(j+search)*side+i+search]=cost;
                if(cost<best){best=cost;dx=i;dy=j;}
            }
            if(Math.Abs(dx)==search || Math.Abs(dy)==search || best>Math.Min(330,texture*.85))continue;
            for(int j=-search;j<=search;j++)for(int i=-search;i<=search;i++)
                if(Math.Abs(i-dx)>1 || Math.Abs(j-dy)>1)second=Math.Min(second,costs[(j+search)*side+i+search]);
            if(second<=best*1.12+8)continue;
            int k=(dy+search)*side+dx+search;
            static double Sub(int left,int center,int right)=>Math.Clamp(.5*(left-right)/Math.Max(1,left+right-2*center),-.5,.5);
            double px=x-(w-1)/2d,py=y-(h-1)/2d;
            tracks.Add(new(px,py,px+dx+Sub(costs[k-1],best,costs[k+1]),py+dy+Sub(costs[k-side],best,costs[k+side])));
        }
        if(tracks.Count<5)return default;
        int most=0;double bestResidual=double.MaxValue;Transform winner=default;
        for(int i=0;i<tracks.Count;i++)for(int j=i+1;j<tracks.Count;j++)
        {
            var p=tracks[i];var q=tracks[j];
            double x=q.X-p.X,y=q.Y-p.Y,len=x*x+y*y;
            if(len<18*18)continue;
            double angle=(x*(q.V-p.V)-y*(q.U-p.U))/len;
            if(Math.Abs(angle)>.065)continue;
            var t=new Transform(p.U-p.X+angle*p.Y,p.V-p.Y-angle*p.X,angle);
            int votes=0;double error=0;
            foreach(var pt in tracks){double d=Error(pt,t);if(d<2.56){votes++;error+=d;}}
            if(votes>most || (votes==most && error<bestResidual)){most=votes;bestResidual=error;winner=t;}
        }
        if(most<Math.Max(5,tracks.Count*.55))return default;
        double ax=0,ay=0,bx=0,by=0;
        foreach(var p in tracks)if(Error(p,winner)<2.56){ax+=p.X;ay+=p.Y;bx+=p.U;by+=p.V;}
        ax/=most;ay/=most;bx/=most;by/=most;
        double dot=0,cross=0,spread=0,minX=double.MaxValue,maxX=double.MinValue,minY=minX,maxY=maxX;
        foreach(var p in tracks)if(Error(p,winner)<2.56){
            double x=p.X-ax,y=p.Y-ay,u=p.U-bx,v=p.V-by;
            dot+=x*u+y*v;cross+=x*v-y*u;spread+=x*x+y*y;
            minX=Math.Min(minX,p.X);maxX=Math.Max(maxX,p.X);minY=Math.Min(minY,p.Y);maxY=Math.Max(maxY,p.Y);
        }
        if(spread<most*100 || maxX-minX<w*.26 || maxY-minY<h*.20)return default;
        double rot=Math.Atan2(cross,dot),tx=bx-ax*Math.Cos(rot)+ay*Math.Sin(rot),ty=by-ax*Math.Sin(rot)-ay*Math.Cos(rot);
        return Math.Abs(rot)<=.065 && Math.Abs(tx)<w*.09 && Math.Abs(ty)<h*.12 ? new(tx,ty,rot) : default;
    }

    static double Motion(AnalysisImage a,AnalysisImage b,Transform t,out bool cut)
    {
        Span<double> tile=stackalloc double[24];Span<int> counts=stackalloc int[24];tile.Clear();counts.Clear();
        double sum=0,n=0,different=0;
        int w=a.W,h=a.H;double shift=Math.Clamp(b.Light-a.Light,-72,72),c=Math.Cos(t.Angle),s=Math.Sin(t.Angle);
        for(int y=0;y<h;y+=2)for(int x=0;x<w;x+=2){
            double xx=x-(w-1)/2d, yy=y-(h-1)/2d;
            int u=(int)Math.Round(c*xx-s*yy+(w-1)/2d+t.X),v=(int)Math.Round(s*xx+c*yy+(h-1)/2d+t.Y);
            if(u<0 || u>=w || v<0 || v>=h)continue;
            double diff=Math.Abs(b.Y[v*w+u]-Math.Clamp(a.Y[y*w+x]+shift,0,255));
            double residual=Math.Clamp((diff-4)/55,0,1);
            int cell=(y*4/h)*6+x*6/w;tile[cell]+=residual;counts[cell]++;sum+=residual;n++;
            if(diff>38)different++;
        }
        double peak=0;for(int i=0;i<24;i++)if(counts[i]>0)peak=Math.Max(peak,tile[i]/counts[i]);
        cut=n>0 && different/n>.63;
        return 100*Math.Max(sum/Math.Max(1,n),.52*peak);
    }
}
