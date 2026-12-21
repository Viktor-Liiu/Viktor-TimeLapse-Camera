using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Viktor.UI;
namespace Viktor;

internal enum StudioMode { Movie, Quick, Detail, Analyze, Detect }
internal sealed record PhotoRange(DateTime From, DateTime To, string Camera, bool Daily)
{
    internal IEnumerable<Shot> Read(string root,CancellationToken token)
    {
        foreach(var item in Hub.ArchiveShots(root,From,To,Camera,token))
            if(!Daily || (item.Time.TimeOfDay>=From.TimeOfDay && item.Time.TimeOfDay<=To.TimeOfDay))
                yield return item;
    }
}
internal sealed record StudioRequest(StudioMode Mode, string Root, PhotoRange Range, ExportSettings Settings,
    CameraConfig[] Cameras, string Language, string Output, double Offset=0, long Reserve=0)
{
    public bool Preview=>Mode is StudioMode.Quick or StudioMode.Detail;
}
internal sealed class StudioResult
{
    public int Source {get;set;}
    public int Kept {get;set;}
    public int Frames {get;set;}
    public int Width {get;set;}
    public int Height {get;set;}
    public int Samples {get;set;}
    public double Start {get;set;}
    public double Fps {get;set;}
    public double[] Before {get;set;}=Array.Empty<double>();
    public double[] After {get;set;}=Array.Empty<double>();
    public string Encoder {get;set;}="";
    public string Warning {get;set;}="";
    public long Peak {get;set;}
}
internal sealed record StudioMessage(string Phase,double Value=0,string Detail="",StudioResult? Result=null);

// Commands and progress travel over the private inherited pipes. The worker
// never starts the tray, acquires the instance mutex or opens a camera.
internal sealed class StudioWorker : IDisposable
{
    readonly ManualResetEventSlim resume=new(true);
    readonly CancellationTokenSource stop=new();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly StreamWriter output=new(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
    string phase="";
    long yieldUntil;
    internal CancellationToken Token=>stop.Token;
    internal void Check()
    {
        Token.ThrowIfCancellationRequested();
        resume.Wait(Token);
        long ms=Interlocked.Read(ref yieldUntil)-Environment.TickCount64;
        if(ms>0)Token.WaitHandle.WaitOne((int)Math.Min(500,ms));
        Token.ThrowIfCancellationRequested();
    }
    internal void Report(string key,double value=0,string detail="")
    {
        if(phase==key && clock.ElapsedMilliseconds<200 && value<1 && detail=="")return;
        phase=key;clock.Restart();
        Send(new(key,Math.Clamp(value,0,1),detail));
    }
    void Send(StudioMessage message)=>output.WriteLine(JsonSerializer.Serialize(message));
    public void Dispose(){output.Dispose();resume.Dispose();stop.Dispose();}
    void Commands(StreamReader input)
    {
        try
        {
            while(input.ReadLine() is {} command){
                if(command=="cancel")break;
                if(command=="pause")resume.Reset();
                if(command=="resume")resume.Set();
                if(command=="capture")Interlocked.Exchange(ref yieldUntil,Environment.TickCount64+200);
            }
            stop.Cancel();
        }
        catch(Exception){try{stop.Cancel();}catch(ObjectDisposedException){}}
    }
    internal static bool TryRun(string[] args)
    {
        if(args.Length!=1 || args[0]!="--studio-worker")return false;
        Environment.ExitCode=1;
        if(!Console.IsInputRedirected || !Console.IsOutputRedirected)return true;
        using var worker=new StudioWorker();
        try
        {
            using var self=Process.GetCurrentProcess();
            try{self.PriorityClass=ProcessPriorityClass.BelowNormal;}catch{}
            var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false));
            var job=JsonSerializer.Deserialize<StudioRequest>(input.ReadLine()??"")??throw new InvalidDataException();
            UI.LoadLanguage(job.Language);
            new Thread(()=>worker.Commands(input)){IsBackground=true,Name="Export controls"}.Start();
            var result=StudioPipeline.Run(job,worker);
            result.Peak=self.PeakWorkingSet64;
            worker.Send(new("done",1,"",result));
            Environment.ExitCode=0;
        }
        catch(Exception e)
        {
            try{worker.Send(new("error",0,e.Message));}catch(IOException){}
        }
        return true;
    }
}

internal sealed class StudioClient
{
    Process? process;
    readonly object gate=new();
    public bool Paused {get;private set;}
    public void Pause(bool value){Paused=value;Signal(value?"pause":"resume");}
    public void Signal(string command)
    {
        lock(gate){
            try{process?.StandardInput.WriteLine(command);}
            catch(Exception e) when(e is IOException or InvalidOperationException){}
        }
    }
    public async Task<StudioResult> RunAsync(StudioRequest request,Action<StudioMessage> progress,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info=new ProcessStartInfo(Environment.ProcessPath!){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)
        };
        info.ArgumentList.Add("--studio-worker");
        info.Environment["DOTNET_PROCESSOR_COUNT"]="2";
        using var child=Process.Start(info)??throw new IOException(T("ex.fail"));
        void Kill(){try{if(!child.HasExited)child.Kill(true);}catch{}}
        using var registration=token.Register(()=>{
            Signal("cancel");
            _=Task.Delay(2500).ContinueWith(_=>Kill(),TaskScheduler.Default);
        });
        try
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
            lock(gate){process=child;if(Paused)Signal("pause");}
            if(token.IsCancellationRequested)Signal("cancel");
            StudioResult? final=null;string error="";
            while(await child.StandardOutput.ReadLineAsync().ConfigureAwait(false) is {} line)
            {
                var message=JsonSerializer.Deserialize<StudioMessage>(line)??throw new InvalidDataException();
                if(message.Phase=="error")error=message.Detail;
                else if(message.Result!=null)final=message.Result;
                else progress(message);
            }
            await child.WaitForExitAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(child.ExitCode!=0 || final==null)
                throw new IOException(error.Length>0?error:T("st.exit")+" ("+child.ExitCode+")");
            return final;
        }
        finally{lock(gate)process=null;Kill();}
    }
}
