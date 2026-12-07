using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;
namespace Viktor;

public sealed class CameraConfig : IJsonOnDeserialized {
    public string Id {get;set;}="";
    public string Name {get;set;}="";
    public string Key {get;set;}="";
    public string Resolution {get;set;}="";
    public bool Enabled {get;set;}
    public int Seconds {get;set;}=60;
    public int Mode {get;set;}
    public int Quality {get;set;}=92;
    public int Rotate {get;set;}
    public bool FlipX {get;set;}
    public bool FlipY {get;set;}
    public SmartOptions Smart {get;set;}=new();
    public CaptureTotals Totals {get;set;}=new();
    public bool ReviewSensitivity {get;set;}
    [JsonPropertyName("Threshold"),JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public double OldThreshold {get;set;}
    void IJsonOnDeserialized.OnDeserialized(){
        // Preserve the intention of 1.1 settings. The two detectors use different units.
        Smart ??= new();
        Totals ??= new();
        if (OldThreshold > 0) {
            Smart.Enabled=true;
            Smart.Sensitivity=OldThreshold switch { <=0.5 => 5, <=1 => 4, <=2 => 3, <=5 => 2, _ => 1 };
            Smart.ForceMinutes=0;
            ReviewSensitivity=true;
            OldThreshold=0;
        }
    }
    public int Start {get;set;}
    public int End {get;set;}
    public int Week {get;set;}=127;
    public List<int> Samples {get;set;}=new();
    public string Actual {get;set;}="";
    public bool Scheduled(DateTime d) {
        int m=d.Hour*60+d.Minute;
        if(End!=Start && !(Start<End?m>=Start && m<End:m>=Start || m<End))return false;
        if(End<Start && m<End)d=d.AddDays(-1);
        return (Week & (1<<(int)d.DayOfWeek))!=0;
    }
    public int WindowSeconds => (End==Start?1440:(End-Start+1440)%1440)*60;
}
public sealed class Settings {
    public string Root {get;set;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),"Viktor TimeLapse");
    public string Language {get;set;}="en-US";
    public int Theme {get;set;}
    public bool Startup {get;set;}=true;
    public bool Awake {get;set;}
    public bool Running {get;set;}
    public bool Configured {get;set;}
    public int KeepDays {get;set;}
    public double LimitGB {get;set;}
    public double ReserveGB {get;set;}=2;
    public bool Cleanup {get;set;}
    public List<CameraConfig> Cameras {get;set;}=new();
}
public record Shot(DateTime Time,string Path,string CameraKey);
public record Usage(long Bytes,int Count,long Free);
public static class Hub {
    public const string Title="Viktor's TimeLapse Camera";
    public const string Author="Viktor (Xuanyu) Liu";
    public static readonly string Data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ViktorTimeLapse","Data");
    private static readonly object io=new();
    public static Settings S=Load<Settings>("settings");
    public static string Root=>S.Root;
    public static List<CameraConfig> Cameras=>S.Cameras;
    public static volatile bool VideoBusy;
    public static string LogFile=>Path.Combine(Data,"capture.log");
    public static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    public static T Load<T>(string name) where T:new() {
        lock(io) {try{return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Data,name+".json")))??new T();}catch{return new T();}}
    }
    public static void Save<T>(string name,T value) {
        lock(io){Directory.CreateDirectory(Data);
            var f=Path.Combine(Data,name+".json");
            File.WriteAllText(f+".new",JsonSerializer.Serialize(value,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(f+".new",f,true);
        }
    }
    public static void Save()=>Save("settings",S);
    public static void SetStartup(){
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if(S.Startup)key.SetValue("ViktorTimeLapse","\""+Environment.ProcessPath+"\" --tray");
        else key.DeleteValue("ViktorTimeLapse",false);
    }
    public static void Log(string text) {
        try {lock(io) {Directory.CreateDirectory(Data);
            if(File.Exists(LogFile)&&new FileInfo(LogFile).Length>4_000_000)File.Move(LogFile,LogFile+".1",true);
            File.AppendAllText(LogFile,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",Inv)+"   "+text.Replace("\r"," ").Replace("\n"," ")+Environment.NewLine);}}
        catch{}
    }
    public static void Explore(string folder){Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});}
    public static string KeyFor(string id)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..12];
    public static string DayPath(string root,DateTime day)=>Path.Combine(root,day.ToString("yyyy/MM/yyyy-MM-dd",Inv).Replace('/',Path.DirectorySeparatorChar));
    private static IEnumerable<string> Folders(string folder,string pattern){
        if(!Directory.Exists(folder))return Array.Empty<string>();
        return Directory.EnumerateDirectories(folder,pattern,new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint});
    }
    static List<DateTime> DaysAt(string root){
        var days=new List<DateTime>();
        foreach(var y in Folders(root,"????"))
        foreach(var m in Folders(y,"??"))
        foreach(var d in Folders(m,"????-??-??"))
            if(DateTime.TryParseExact(Path.GetFileName(d),"yyyy-MM-dd",Inv,DateTimeStyles.None,out var t)&&
                String.Equals(DayPath(root,t),d,StringComparison.OrdinalIgnoreCase)&&Directory.EnumerateFiles(d,"*_VTC_*.jpg").Any())days.Add(t);
        days.Sort();return days;
    }
    public static List<DateTime> Days()=>DaysAt(Root);
    static IEnumerable<Shot> ReadDay(string root,DateTime day,string key){
        var folder=DayPath(root,day);
        if(!Directory.Exists(folder))yield break;
        foreach(var file in Directory.EnumerateFiles(folder,"*_VTC_*.jpg",new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint})){
            var n=Path.GetFileNameWithoutExtension(file);
            if(n.Length!=40||n.AsSpan(23,5).ToString()!="_VTC_"||!n[28..].All(Uri.IsHexDigit))continue;
            var id=n[28..];if(key!=""&&id!=key)continue;
            if(DateTime.TryParseExact(n[..23],"yyyy-MM-dd_HH-mm-ss-fff",Inv,DateTimeStyles.None,out var dt)&&dt.Date==day)yield return new(dt,file,id);
        }
    }
    public static List<Shot> Photos(DateTime from,DateTime to,string cameraKey=""){
        var root=Root;
        IEnumerable<DateTime> dates=(to.Date-from.Date).TotalDays<=31 && to>=from?
            Enumerable.Range(0,(to.Date-from.Date).Days+1).Select(i=>from.Date.AddDays(i)):DaysAt(root).Where(d=>d>=from.Date&&d<=to.Date);
        return dates.SelectMany(d=>ReadDay(root,d,cameraKey)).Where(s=>s.Time>=from&&s.Time<=to).OrderBy(s=>s.Time).ThenBy(s=>s.CameraKey).ToList();
    }
    public static long Free(string root){
        if(!GetDiskFreeSpaceEx(root,out var free,out _,out _))throw new IOException(new System.ComponentModel.Win32Exception().Message);
        return (long)free;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="GetDiskFreeSpaceExW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool GetDiskFreeSpaceEx(string path,out ulong free,out ulong total,out ulong allFree);
    public static readonly object Disk=new();
    public static Usage? Stats;
    public static Usage Scan(bool maintain=false){
        lock(Disk){
            string root=Root;
            if(!Directory.Exists(root))throw new DirectoryNotFoundException(root);
            long bytes=0;int count=0;
            bool clean=maintain&&S.Cleanup&&!VideoBusy && root==Root;
            var queue=new List<(Shot shot,long size)>();
            foreach(var d in DaysAt(root)){
                foreach(var s in ReadDay(root,d,"")){
                    try{var len=new FileInfo(s.Path).Length;
                        bytes+=len;count++;
                        if(clean)queue.Add((s,len));}
                    catch(FileNotFoundException){}
                }
            }
            var free=Free(root);
            if(clean){
                var cutoff=DateTime.Today.AddDays(1-S.KeepDays);int removed=0;
                foreach(var item in queue.OrderBy(x=>x.shot.Time)){
                    if(!S.Cleanup||VideoBusy||root!=Root)break;
                    if(!(S.KeepDays>0 && item.shot.Time<cutoff) && !(S.LimitGB>0 && bytes>S.LimitGB*1e9))break;
                    try {File.Delete(item.shot.Path);bytes-=item.size;count--;removed++;}
                    catch(Exception e){Log(e.Message);}
                }
                if(removed>0){Log("Retention • "+removed+" JPEG");free=Free(root);}
            }
            return Stats=new Usage(bytes,count,free);
        }
    }
    public static string Store(CameraConfig c,DateTime stamp,byte[] jpeg){
        lock(Disk){
            var root=Root;
            if(!Directory.Exists(root))throw new DirectoryNotFoundException(root);
            var free=Free(root);
            if(free-jpeg.Length<S.ReserveGB*1e9)throw new IOException(UI.T("low"));
            var stat=Stats;
            if(S.LimitGB>0){
                stat??=Scan();
                if(stat.Bytes+jpeg.Length>S.LimitGB*1e9 && !S.Cleanup)throw new IOException(UI.T("limit"));
            }
            string dir=DayPath(root,stamp);
            Directory.CreateDirectory(dir);
            string file=Path.Combine(dir,stamp.ToString("yyyy-MM-dd_HH-mm-ss-fff",Inv)+"_VTC_"+c.Key+".jpg");
            using(var fs=new FileStream(file+".part",FileMode.CreateNew,FileAccess.Write))fs.Write(jpeg);
            File.Move(file+".part",file);
            if(stat!=null)Stats=new Usage(stat.Bytes+jpeg.Length,stat.Count+1,free-jpeg.Length);
            if(S.LimitGB>0 && S.Cleanup && Stats?.Bytes>S.LimitGB*1e9 && !VideoBusy)Scan(true);
            return file;
        }
    }
    public static string Size(double n)=>n>=1e12?$"{n/1e12:0.##} TB":n>=1e9?$"{n/1e9:0.##} GB":n>=1e6?$"{n/1e6:0.##} MB":$"{n/1e3:0.#} KB";
}
