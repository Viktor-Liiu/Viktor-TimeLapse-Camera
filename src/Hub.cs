using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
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

public sealed partial class CameraConfig : IJsonOnDeserialized {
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
public sealed partial class Settings {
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
    static readonly EnumerationOptions archiveEntries=new(){IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,BufferSize=65536};
    internal static readonly EnumerationOptions IndexEntries=new(){IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint,BufferSize=65536};
    static IEnumerable<(string Folder, DateTime Day)> DayDirectories(string root,CancellationToken token=default){
        if(!Directory.Exists(root))yield break;
        foreach(var y in Directory.EnumerateDirectories(root,"????",archiveEntries)){
            token.ThrowIfCancellationRequested();
            foreach(var m in Directory.EnumerateDirectories(y,"??",archiveEntries)){
                token.ThrowIfCancellationRequested();
                foreach(var d in Directory.EnumerateDirectories(m,"????-??-??",archiveEntries)){
                    token.ThrowIfCancellationRequested();
                    if(DateTime.TryParseExact(Path.GetFileName(d),"yyyy-MM-dd",Inv,DateTimeStyles.None,out var t)
                        && string.Equals(DayPath(root,t),d,StringComparison.OrdinalIgnoreCase))yield return (d,t);
                }
            }
        }
    }
    internal static List<DateTime> CalendarDays(string root,string key,CancellationToken token)=>
        DayDirectories(root,token).Where(d=>Directory.EnumerateFiles(d.Folder,"*_VTC_"+(key==""?"*":key)+".jpg",archiveEntries).Any()).Select(d=>d.Day).ToList();
    static List<DateTime> DaysAt(string root)=>DayDirectories(root)
        .Where(d=>Directory.EnumerateFiles(d.Folder,"*_VTC_*.jpg",archiveEntries).Any()).Select(d=>d.Day).Order().ToList();
    public static List<DateTime> Days()=>DaysAt(Root);
    internal static bool ArchiveName(ReadOnlySpan<char> name,DateTime day,out DateTime time){
        time=default;
        if(name.Length!=44 || !name[23..28].SequenceEqual("_VTC_") || !name.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase))return false;
        foreach(char c in name[28..40])if(!Uri.IsHexDigit(c))return false;
        return DateTime.TryParseExact(name[..23],"yyyy-MM-dd_HH-mm-ss-fff",Inv,DateTimeStyles.None,out time)&&time.Date==day;
    }
    static IEnumerable<Shot> ReadDay(string root,DateTime day,string key){
        var folder=DayPath(root,day);
        if(!Directory.Exists(folder))yield break;
        foreach(var file in Directory.EnumerateFiles(folder,"*_VTC_*.jpg",archiveEntries)){
            string n=Path.GetFileName(file);
            if(!ArchiveName(n,day,out var dt))continue;
            string id=n.Substring(28,12);if(key==""||id==key)yield return new(dt,file,id);
        }
    }
    public static List<Shot> Photos(DateTime from,DateTime to,string cameraKey=""){
        var root=Root;
        IEnumerable<DateTime> dates=(to.Date-from.Date).TotalDays<=31 && to>=from?
            Enumerable.Range(0,(to.Date-from.Date).Days+1).Select(i=>from.Date.AddDays(i)):DaysAt(root).Where(d=>d>=from.Date&&d<=to.Date);
        return dates.SelectMany(d=>ReadDay(root,d,cameraKey)).Where(s=>s.Time>=from&&s.Time<=to).OrderBy(s=>s.Time).ThenBy(s=>s.CameraKey).ToList();
    }
    // Enumerate only matching archive photographs, a day at a time. The
    // parent UI counts them without retaining a second list of paths.
    internal static IEnumerable<Shot> ArchiveShots(string root,DateTime from,DateTime to,string camera,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!Directory.Exists(root))throw new DirectoryNotFoundException(root);
        var dates=(to.Date-from.Date).TotalDays<=31 && to>=from ?
            Enumerable.Range(0,(to.Date-from.Date).Days+1).Select(i=>from.Date.AddDays(i)):
            DayDirectories(root,token).Where(d=>d.Day>=from.Date&&d.Day<=to.Date).Select(d=>d.Day).Order();
        foreach(var day in dates){
            token.ThrowIfCancellationRequested();
            var folder=DayPath(root,day);
            try{
                if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)continue;
            }catch(Exception e) when(e is DirectoryNotFoundException or FileNotFoundException){
                // A missing date is normal. A disconnected archive must fail
                // so that the automatic export cursor can retry this period.
                if(!Directory.Exists(root))throw new DirectoryNotFoundException(root);
                continue;
            }
            foreach(var path in Directory.EnumerateFiles(folder,"*_VTC_*.jpg",IndexEntries)){
                token.ThrowIfCancellationRequested();
                var n=Path.GetFileName(path);
                if(!ArchiveName(n,day,out var time)||time<from||time>to)continue;
                string key=n.Substring(28,12);
                if(camera==""||camera==key)yield return new(time,path,key);
            }
        }
    }
    public static long Free(string root){
        if(!GetDiskFreeSpaceEx(root,out var free,out _,out _))throw new IOException(new System.ComponentModel.Win32Exception().Message);
        return (long)free;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="GetDiskFreeSpaceExW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool GetDiskFreeSpaceEx(string path,out ulong free,out ulong total,out ulong allFree);
    public static readonly object Disk=new();
    // Directory traversal and journal reconciliation have separate locks. Writers
    // only wait on the scan gate when enforcing a configured size limit needs it.
    static readonly object scanGate=new();
    static Usage? usage;
    static long generation;
    static string? usageRoot;
    static ScanState? activeScan;
    static PriorityQueue<ArchiveFile,long>? oldest;
    readonly record struct ArchiveFile(string Path, DateTime Time, long Length);
    sealed class ScanState(string root,long generation){
        public readonly string Root=root;
        public readonly long Generation=generation;
        public readonly ConcurrentDictionary<string,ArchiveFile> Pending=new(StringComparer.OrdinalIgnoreCase);
    }
    public static Usage? Stats {
        get=>Volatile.Read(ref usage);
        set{
            lock(Disk){
                generation++;
                oldest=null;
                usageRoot=Root;
                Volatile.Write(ref usage,value);
            }
        }
    }
    static bool Current(ScanState scan)=>scan.Generation==generation && string.Equals(scan.Root,Root,StringComparison.OrdinalIgnoreCase);
    static void Publish(string root,Usage value){usageRoot=root;Volatile.Write(ref usage,value);}

    public static Usage Scan(bool maintain=false)=>Scan(maintain,null);
    internal static Usage Scan(bool maintain, Action? afterEnumeration){
        lock(scanGate)return ScanCore(maintain,afterEnumeration);
    }
    static Usage ScanCore(bool maintain,Action? afterEnumeration=null){
        ScanState scan;
        PriorityQueue<ArchiveFile,long>? candidates;
        lock(Disk){
            scan=new(Root,generation);
            activeScan=scan;
            bool quota=S.Cleanup&&S.LimitGB>0;
            candidates=quota || (maintain&&S.Cleanup&&S.KeepDays>0) ? new() : null;
        }
        try{
            if(!Directory.Exists(scan.Root))throw new DirectoryNotFoundException(scan.Root);
            using var inventory=new ArchiveIndex.Inventory(scan.Root,true);
            long bytes=0;int count=0;
            foreach(var (folder,day) in DayDirectories(scan.Root)){
                inventory.OpenDay(day);
                // EnumerateFiles pre-populates FileInfo.Length from the directory
                // listing on Windows, including SMB. No file opens or per-file stat.
                foreach(var file in new DirectoryInfo(folder).EnumerateFiles("*_VTC_*.jpg",IndexEntries)){
                    if(!ArchiveName(file.Name,day,out var time))continue;
                    inventory.Observe(file,time);
                    long size=file.Length;
                    bytes+=size;count++;
                    if(candidates!=null)candidates.Enqueue(new(file.FullName,time,size),time.Ticks);
                    scan.Pending.TryRemove(file.FullName,out _);
                }
                inventory.EndDay();
            }
            inventory.Complete();
            afterEnumeration?.Invoke();
            var free=Free(scan.Root);
            Usage result;
            lock(Disk){
                // Writers register before the atomic rename. If enumeration saw a
                // new file, it already removed that journal entry and counted it.
                foreach(var file in scan.Pending.Values){
                    bytes+=file.Length;count++;
                    candidates?.Enqueue(file,file.Time.Ticks);
                }
                result=new(bytes,count,free);
                if(!Current(scan))return result;
                Publish(scan.Root,result);
                oldest=S.Cleanup&&S.LimitGB>0 ? candidates : null;
                activeScan=null;
            }
            if(maintain && candidates!=null){
                int removed=0;
                while(true){
                    lock(Disk){
                        if(!Current(scan) || VideoBusy || !S.Cleanup || !candidates.TryPeek(out var file,out _))break;
                        bool expired=S.KeepDays>0 && file.Time.Date<DateTime.Today.AddDays(1-S.KeepDays);
                        bool overLimit=S.LimitGB>0 && usage!.Bytes>S.LimitGB*1e9;
                        if(!expired&&!overLimit)break;
                        candidates.Dequeue();
                        if(DeleteOldest(scan.Root,file))removed++;
                    }
                }
                if(removed>0){
                    lock(Disk){if(Current(scan))Publish(scan.Root,usage! with {Free=Free(scan.Root)});}
                    Log("Retention • "+removed+" JPEG");
                }
            }
            lock(Disk)return Current(scan)?usage!:result;
        }finally{lock(Disk){if(ReferenceEquals(activeScan,scan))activeScan=null;}}
    }

    // The candidate may have changed since enumeration. Only unlink a matching
    // archive file under ordinary directories, never a redirected path.
    static bool DeleteOldest(string root,ArchiveFile file,bool admittingPhoto=false){
        try{
            var info=new FileInfo(file.Path);
            for(var dir=info.Directory;dir!=null && !string.Equals(dir.FullName,root,StringComparison.OrdinalIgnoreCase);dir=dir.Parent)
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            if((info.Attributes&FileAttributes.ReparsePoint)!=0 || info.Length!=file.Length)return false;
            if((VideoBusy&&!admittingPhoto) || !S.Cleanup)return false;
            File.Delete(file.Path);
            ArchiveIndex.Remove(root,file.Path);
        }catch(IOException e){Log(e.Message);return false;}
         catch(UnauthorizedAccessException e){Log(e.Message);return false;}
        var current=usage!;
        Publish(root,new(current.Bytes-file.Length,current.Count-1,current.Free));
        return true;
    }

    public static string Store(CameraConfig c,DateTime stamp,byte[] jpeg){
        while(true){
            lock(Disk){
                string root=Root;
                bool known=usage!=null && string.Equals(usageRoot,root,StringComparison.OrdinalIgnoreCase);
                double limit=S.LimitGB*1e9;
                if(limit>0 && jpeg.Length>limit)throw new IOException(UI.T("limit"));
                bool over=limit>0 && known && usage!.Bytes+jpeg.Length>limit;
                if(over && !S.Cleanup)throw new IOException(UI.T("limit"));
                bool needsScan=limit>0 && (!known || (over && (oldest==null || activeScan!=null)));
                if(!needsScan)return WritePhoto(root,c,stamp,jpeg,limit);
            }
            // A hard quota on an unindexed archive needs a baseline before the
            // first admission. Join any existing scan without holding Disk.
            lock(scanGate){
                lock(Disk){
                    bool known=usage!=null && string.Equals(usageRoot,Root,StringComparison.OrdinalIgnoreCase);
                    if(S.LimitGB<=0 || (known && (usage!.Bytes+jpeg.Length<=S.LimitGB*1e9 || oldest!=null || !S.Cleanup)))continue;
                }
                ScanCore(false);
            }
        }
    }

    // Called under Disk, serializing admission, final rename and accounting.
    static string WritePhoto(string root,CameraConfig c,DateTime stamp,byte[] jpeg,double limit){
        var free=Free(root);
        if(free-jpeg.Length<S.ReserveGB*1e9)throw new IOException(UI.T("low"));
        string dir=DayPath(root,stamp);
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,stamp.ToString("yyyy-MM-dd_HH-mm-ss-fff",Inv)+"_VTC_"+c.Key+".jpg");
        string temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        var added=new ArchiveFile(file,stamp,jpeg.Length);
        ScanState? journal=null;
        try{
            using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))fs.Write(jpeg);
            // The new JPEG is staged before reclaiming old ones. Never delete
            // originals merely because writing the staged image was attempted.
            if(limit>0 && usage!.Bytes+jpeg.Length>limit){
                if(File.Exists(file))throw new IOException(file);
                int removed=0;
                while(usage.Bytes+jpeg.Length>limit){
                    // Explicit hard quotas with cleanup enabled still apply while
                    // exporting. Never drop a scheduled photo to keep an MP4 alive.
                    if(!S.Cleanup || oldest==null || !oldest.TryDequeue(out var item,out _))throw new IOException(UI.T("limit"));
                    if(DeleteOldest(root,item,true))removed++;
                }
                if(removed>0){
                    // The staged JPEG already occupies space. Preserve the same
                    // units as the pre-write query used below.
                    free=Free(root)+jpeg.Length;
                    Log("Retention • "+removed+" JPEG");
                }
            }
            if(activeScan is {} scan && Current(scan) && scan.Pending.TryAdd(file,added)){
                journal=scan;
            }
            File.Move(temp,file);
        }catch{
            journal?.Pending.TryRemove(file,out _);
            try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
        if(usage is {} stat && string.Equals(usageRoot,root,StringComparison.OrdinalIgnoreCase))
            Publish(root,new(stat.Bytes+jpeg.Length,stat.Count+1,free-jpeg.Length));
        oldest?.Enqueue(added,stamp.Ticks);
        return file;
    }
    public static string Size(double n)=>n>=1e12?$"{n/1e12:0.##} TB":n>=1e9?$"{n/1e9:0.##} GB":n>=1e6?$"{n/1e6:0.##} MB":$"{n/1e3:0.#} KB";
}
