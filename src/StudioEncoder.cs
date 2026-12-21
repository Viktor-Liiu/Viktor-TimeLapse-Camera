using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static Viktor.UI;
namespace Viktor;

// Each export runs a single encoder, with a blocking pipe as backpressure.
// The raw BGRA pixels are copied in short chunks, never queued by the app.
internal static class StudioEncoder
{
    static string Name(int codec,int kind)=>(codec==1?"hevc":"h264")+
        (kind switch{1=>"_nvenc",2=>"_qsv",_=>"_amf"});
    static ProcessStartInfo Setup()
    {
        var exe=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
        if(!File.Exists(exe))throw new FileNotFoundException(exe);
        var info=new ProcessStartInfo(exe){
            RedirectStandardInput=true,RedirectStandardError=true,
            StandardErrorEncoding=Encoding.UTF8,CreateNoWindow=true,UseShellExecute=false
        };
        Add(info,"-hide_banner","-loglevel","error","-n","-xerror","-filter_threads","1","-filter_complex_threads","1");
        return info;
    }
    static void Add(ProcessStartInfo info,params string[] args){foreach(var arg in args)info.ArgumentList.Add(arg);}
    static void Options(ProcessStartInfo info,int codec,int quality,int kind)
    {
        int crf=(quality switch{0=>24,1=>19,_=>15})+(codec==1?3:0);
        string q=crf.ToString(Hub.Inv);
        if(kind==4){
            Add(info,"-c:v",codec==1?"libx265":"libx264","-threads","2","-preset","veryfast","-crf",q,"-pix_fmt","yuv420p");
            if(codec==1)Add(info,"-x265-params","log-level=error:pools=1:frame-threads=1:rc-lookahead=8:bframes=2");
            else Add(info,"-x264-params","rc-lookahead=8");
        }else{
            Add(info,"-c:v",Name(codec,kind),"-pix_fmt","nv12");
            if(kind==1)Add(info,"-preset","p4","-rc","vbr","-cq",q,"-b:v","0");
            if(kind==2)Add(info,"-global_quality",q,"-async_depth","2");
            if(kind==3)Add(info,"-rc","cqp","-qp_i",q,"-qp_p",q);
        }
    }
    static Process Start(ProcessStartInfo info)
    {
        var process=Process.Start(info)??throw new IOException(info.FileName);
        try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch{}
        return process;
    }
    static void Kill(Process p){try{if(!p.HasExited)p.Kill(true);}catch{}}
    static async Task<string> Errors(Process p)
    {
        var buf=new char[1024];
        var message=new StringBuilder();
        int n;
        while((n=await p.StandardError.ReadAsync(buf.AsMemory()).ConfigureAwait(false))>0){
            message.Append(buf,0,n);
            if(message.Length>2048)message.Remove(0,message.Length-2048);
        }
        return message.ToString().Trim();
    }
    static bool Probe(int codec,int kind,StudioWorker worker)
    {
        worker.Check();
        var info=Setup();
        Add(info,"-f","lavfi","-i","color=size=640x360:rate=24","-frames:v","3","-an");
        Options(info,codec,1,kind);
        Add(info,"-f","null","-");
        using var process=Start(info);
        using var cancel=worker.Token.Register(()=>Kill(process));
        var errors=Errors(process);
        if(!process.WaitForExit(8000)){Kill(process);process.WaitForExit();}
        errors.GetAwaiter().GetResult();worker.Check();
        return process.ExitCode==0;
    }
    internal static IEnumerable<string> Detect(int codec,StudioWorker worker)
    {
        for(int i=1;i<=3;i++){
            worker.Report("st.detecting",i/4d,Name(codec,i));
            if(Probe(codec,i,worker))yield return Name(codec,i);
        }
        yield return codec==1?"libx265":"libx264";
    }
    internal static string Encode(StudioRequest job,StudioWorker control,Bitmap canvas,int count,Action<int> render,StudioResult result)
    {
        if(File.Exists(job.Output))throw new IOException(T("st.duplicate"));
        var s=job.Settings;
        int chosen=4;
        if(s.Acceleration!=4)
        {
            for(int i=1;i<=3;i++){
                if(s.Acceleration!=0 && s.Acceleration!=i)continue;
                control.Report("st.detecting",0,Name(s.Codec,i));
                if(Probe(s.Codec,i,control)){chosen=i;break;}
            }
            if(chosen==4 && s.Acceleration!=0)result.Warning=T("st.fallback");
        }
        if(chosen!=4){
            try{EncodeWith(job,control,canvas,count,render,chosen);return Name(s.Codec,chosen);}
            catch(EncoderFailure e){
                control.Check();
                result.Warning=T("st.fallback")+"  "+e.Message;
                control.Report("st.fallback",0,Name(s.Codec,chosen));
                File.Delete(job.Output);
            }
        }
        EncodeWith(job,control,canvas,count,render,4);
        return s.Codec==1?"libx265":"libx264";
    }
    sealed class EncoderFailure(string error) : IOException(error);
    static void EncodeWith(StudioRequest job,StudioWorker control,Bitmap canvas,int count,Action<int> render,int kind)
    {
        var s=job.Settings;
        var info=Setup();
        Add(info,"-f","rawvideo","-pix_fmt","bgra","-video_size",canvas.Width+"x"+canvas.Height,
            "-framerate",s.Rate.ToString(Hub.Inv),"-threads","1","-i","pipe:0","-an");
        Options(info,s.Codec,s.Quality,kind);
        if(s.Codec==1)Add(info,"-tag:v","hvc1");
        Add(info,"-movflags","+faststart","-f","mp4",job.Output);
        string folder=Path.GetDirectoryName(job.Output)!;
        long reserve=string.Equals(Path.GetPathRoot(folder),Path.GetPathRoot(job.Root),StringComparison.OrdinalIgnoreCase)
            ?job.Reserve:0;
        long nextSpace=0;
        void CheckSpace(){
            if(Environment.TickCount64<nextSpace)return;
            if(Hub.Free(folder)<reserve+134217728)throw new IOException(T("low"));
            nextSpace=Environment.TickCount64+2000;
        }
        CheckSpace();
        using var process=Start(info);
        using var cancel=control.Token.Register(()=>Kill(process));
        var errors=Errors(process);
        var buffer=new byte[262144];
        string label=kind==4?"CPU":Name(s.Codec,kind);
        try
        {
            using(var input=process.StandardInput.BaseStream)
            {
                for(int i=0;i<count;i++)
                {
                    render(i);
                    CheckSpace();
                    var bits=canvas.LockBits(new Rectangle(0,0,canvas.Width,canvas.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                    try
                    {
                        int bytes=checked(bits.Stride*bits.Height);
                        for(int pos=0;pos<bytes;pos+=buffer.Length){
                            int n=Math.Min(buffer.Length,bytes-pos);
                            Marshal.Copy(IntPtr.Add(bits.Scan0,pos),buffer,0,n);
                            try{input.Write(buffer,0,n);}
                            catch(IOException){
                                if(!process.WaitForExit(2000))Kill(process);
                                throw new EncoderFailure(errors.GetAwaiter().GetResult());
                            }
                        }
                    }
                    finally{canvas.UnlockBits(bits);}
                    control.Report("ex.working",.995*(i+1)/count,i==0?label:"");
                }
            }
            if(!process.WaitForExit(120000)){Kill(process);throw new EncoderFailure(T("st.timeout"));}
            string error=errors.GetAwaiter().GetResult();
            control.Check();
            if(process.ExitCode!=0||!File.Exists(job.Output)||new FileInfo(job.Output).Length<128)
                throw new EncoderFailure(error.Length==0?"FFmpeg ("+process.ExitCode+")":error);
        }
        catch{Kill(process);control.Token.ThrowIfCancellationRequested();throw;}
    }
}
