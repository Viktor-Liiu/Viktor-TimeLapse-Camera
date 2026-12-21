using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Viktor;

public record DayStats(DateTime Day,string CameraKey,int Photos,long Bytes,double Activity,double Hours,int Skipped,long SavedBytes);
public record PhotoPoint(Shot Shot,double? Score,bool Changed);

// One local cache per archive. The filesystem remains authoritative. No open
// database handle or database lock is held while reading a network directory.
public static class ArchiveIndex
{
    static readonly object gate=new();
    static long revision,lastWarning;
    static int pending;
    public static long Revision=>Interlocked.Read(ref revision);
    public static bool Busy=>Volatile.Read(ref pending)>0;
    public static string LastError {get;private set;}="";
    static void Changed()=>Interlocked.Increment(ref revision);
    internal static string FileFor(string root)=>Path.Combine(Hub.Data,"Index",
        Hub.KeyFor(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant())+".sqlite3");
    static void Warn(Exception e)
    {
        LastError=e.Message;
        if(Interlocked.Read(ref lastWarning)>Environment.TickCount64)return;
        Interlocked.Exchange(ref lastWarning,Environment.TickCount64+60000);
        Hub.Log("SQLite • "+e.Message);
    }
    static T Access<T>(string root,Func<IndexDatabase,T> query)
    {
        lock(gate)
        {
            string path=FileFor(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                using var db=new IndexDatabase(path);
                return query(db);
            }
            catch(IndexDatabase.Broken)
            {
                // Quarantine only this app's damaged cache. Never move a JPEG.
                var backup=path+"."+Guid.NewGuid().ToString("N")+".damaged";
                File.Move(path,backup);
                foreach(string suffix in new[]{"-wal","-shm","-journal"})
                    if(File.Exists(path+suffix))File.Move(path+suffix,backup+suffix);
                Hub.Log("SQLite • "+UI.T("ix.recovered"));
                using var db=new IndexDatabase(path);
                return query(db);
            }
        }
    }
    static void Write(string root,Action<IndexDatabase> body)
    {
        Access(root,db=>{body(db);return 0;});
        Changed();
    }
    static long Score(SmartResult? s)=>(long)Math.Round(Math.Clamp(s?.Score??0,0,100)*1000);
    static long Mask(SmartResult? s)=>s==null?0:s.Tiles.Aggregate(0L,(v,i)=>v|(1L<<i));
    public static void Record(string root,Shot shot,long bytes,SmartResult? comparison)
    {
        try
        {
            string name=Path.GetFileName(shot.Path);
            if(!Hub.ArchiveName(name,shot.Time.Date,out var time))return;
            Write(root,db=>{
                using var cmd=db.Prepare("INSERT OR REPLACE INTO photos(name,day,time,camera,bytes,modified,score,changed,tiles,seen) VALUES(?,?,?,?,?,0,?,?,?,?)");
                cmd.Set(1,name).Set(2,time.Date.Ticks).Set(3,time.Ticks).Set(4,shot.CameraKey)
                   .Set(5,bytes).Set(6,Score(comparison)).Set(7,comparison?.Changed==true?1:0)
                   .Set(8,Mask(comparison)).Set(9,DateTime.UtcNow.Ticks).Execute();
            });
        }catch(Exception e){Warn(e);}
    }
    public static void Skip(string root,string cameraKey,DateTime stamp,int bytes)
    {
        try
        {
            Write(root,db=>{
                using var q=db.Prepare("INSERT INTO skips(day,camera,count,bytes) VALUES(?,?,1,?) ON CONFLICT(day,camera) DO UPDATE SET count=count+1,bytes=bytes+excluded.bytes");
                q.Set(1,stamp.Date.Ticks).Set(2,cameraKey).Set(3,bytes).Execute();
            });
        }catch(Exception e){Warn(e);}
    }
    internal static void Remove(string root,string file)
    {
        try{Write(root,db=>{using var q=db.Prepare("DELETE FROM photos WHERE name=?");q.Set(1,Path.GetFileName(file)).Execute();});}
        catch(Exception e){Warn(e);}
    }

    // Read old rows one day at a time. Repeated scans only write deltas.
    internal sealed class Inventory : IDisposable
    {
        readonly string root;
        readonly long started=DateTime.UtcNow.Ticks;
        readonly HashSet<long> prior=new();
        readonly Dictionary<string,(long bytes,long modified)> known=new(StringComparer.OrdinalIgnoreCase);
        readonly List<(string file, DateTime time,long bytes,long modified)> edits=new();
        bool failed,disposed;
        public Inventory(string root,bool entire)
        {
            this.root=root;
            Interlocked.Increment(ref pending);
            if(entire)Try(()=>Access(root,db=>{
                using var q=db.Prepare("SELECT DISTINCT day FROM photos");
                while(q.Read())prior.Add(q.Number(0));
                return 0;
            }));
        }
        void Try(Action body)
        {
            if(failed)return;
            try{body();}catch(Exception e){failed=true;Warn(e);}
        }
        public void OpenDay(DateTime d)
        {
            if(failed)return;
            prior.Remove(d.Date.Ticks);
            known.Clear();
            Try(()=>Access(root,db=>{
                using var q=db.Prepare("SELECT name,bytes,modified FROM photos WHERE day=? AND seen<=?");
                q.Set(1,d.Date.Ticks).Set(2,started);
                while(q.Read())known[q.Text(0)]=(q.Number(1),q.Number(2));
                return 0;
            }));
        }
        public void Observe(FileInfo info,DateTime time)
        {
            if(failed)return;
            try
            {
                var name=info.Name;
                long size=info.Length,modified=info.LastWriteTimeUtc.Ticks;
                if(known.Remove(name,out var old) && old.bytes==size && old.modified==modified)return;
                edits.Add((name,time,size,modified));
                if(edits.Count>=512)Flush();
            }
            catch(Exception e){failed=true;Warn(e);}
        }
        void Flush()
        {
            if(edits.Count==0||failed)return;
            Try(()=>Write(root,db=>db.Transaction(()=>{
                using var q=db.Prepare("""
                    INSERT INTO photos(name,day,time,camera,bytes,modified,seen) VALUES(?,?,?,?,?,?,?)
                    ON CONFLICT(name) DO UPDATE SET
                      score=CASE WHEN photos.modified=0 AND photos.bytes=excluded.bytes THEN photos.score ELSE -1 END,
                      changed=CASE WHEN photos.modified=0 AND photos.bytes=excluded.bytes THEN photos.changed ELSE 0 END,
                      tiles=CASE WHEN photos.modified=0 AND photos.bytes=excluded.bytes THEN photos.tiles ELSE 0 END,
                      bytes=excluded.bytes,modified=excluded.modified,seen=excluded.seen
                    WHERE photos.seen<=excluded.seen
                    """);
                foreach(var x in edits)q.Set(1,x.file).Set(2,x.time.Date.Ticks).Set(3,x.time.Ticks)
                    .Set(4,x.file.Substring(28,12)).Set(5,x.bytes).Set(6,x.modified).Set(7,started).Execute();
            })));
            edits.Clear();
        }
        public void EndDay()
        {
            Flush();
            if(known.Count==0||failed)return;
            Try(()=>Write(root,db=>db.Transaction(()=>{
                using var q=db.Prepare("DELETE FROM photos WHERE name=? AND seen<=?");
                foreach(string file in known.Keys)q.Set(1,file).Set(2,started).Execute();
            })));
            known.Clear();
        }
        public void Complete()
        {
            // An inaccessible year or month may be absent from a share's directory
            // listing. Only a confirmed missing date is grounds to prune its rows.
            if(prior.Count>0)Try(()=>{
                if(!Directory.Exists(root))throw new DirectoryNotFoundException(root);
                prior.RemoveWhere(d=>{
                    try{File.GetAttributes(Hub.DayPath(root,new DateTime(d)));return true;}
                    catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return false;}
                    catch(Exception e) when(e is UnauthorizedAccessException or IOException){return true;}
                });
            });
            if(prior.Count>0)Try(()=>Write(root,db=>db.Transaction(()=>{
                using var q=db.Prepare("DELETE FROM photos WHERE day=? AND seen<=?");
                foreach(long d in prior)q.Set(1,d).Set(2,started).Execute();
            })));
            if(!failed)LastError="";
        }
        public void Dispose(){if(!disposed){disposed=true;Interlocked.Decrement(ref pending);}}
    }

    public static Task<List<DayStats>> SummaryAsync(string root,string cameraKey,CancellationToken token=default)
        =>Task.Run(()=>Summary(root,cameraKey,token),token);

    static List<DayStats> Summary(string root,string key,CancellationToken token)
    {
        try
        {
            return Access(root,db=>{
                var list=new List<DayStats>();
                // Aggregate camera coverage as the day's first-to-last span.
                using var q=db.Prepare("""
                    WITH items AS (
                      SELECT day,camera,count(*) n,sum(bytes) b,sum(changed) changes,
                        sum(CASE WHEN score>=0 THEN 1 ELSE 0 END) analyzed,min(time) first,max(time) last,0 skipped,0 saved
                      FROM photos GROUP BY day,camera
                      UNION ALL
                      SELECT day,camera,0,0,0,0,NULL,NULL,count,bytes FROM skips
                    )
                    SELECT day,CASE WHEN ?1='' THEN '' ELSE camera END k,sum(n),sum(b),
                    sum(changes),sum(analyzed),max(last)-min(first),sum(skipped),sum(saved)
                    FROM items WHERE ?1 IN ('','*') OR camera=?1 GROUP BY day,k ORDER BY day,k
                    """);
                q.Set(1,key);
                while(q.Read())
                {
                    token.ThrowIfCancellationRequested();
                    list.Add(new(new DateTime(q.Number(0)),q.Text(1),(int)q.Number(2),q.Number(3),
                        100.0*q.Number(4)/Math.Max(1,q.Number(5)),q.Number(6)/(double)TimeSpan.TicksPerHour,(int)q.Number(7),q.Number(8)));
                }
                return list;
            });
        }catch(Exception e) when(e is not OperationCanceledException){Warn(e);return new();}
    }
    static Shot? ReadShot(string root,IndexDatabase.Statement q)
    {
        var day=new DateTime(q.Number(1)).Date;
        string name=q.Text(0);
        if(!Hub.ArchiveName(name,day,out var time))return null;
        return new(time,Path.Combine(Hub.DayPath(root,day),name),name.Substring(28,12));
    }
    public static Task<Dictionary<string,Shot>> LatestAsync(string root,CancellationToken token=default)
        =>Task.Run(()=>{
            try{return Access(root,db=>{
                var result=new Dictionary<string,Shot>();
                using var q=db.Prepare("SELECT name,time FROM photos JOIN (SELECT camera id,MAX(time) t FROM photos GROUP BY camera) ON camera=id AND time=t");
                while(q.Read()){token.ThrowIfCancellationRequested();if(ReadShot(root,q) is {} shot)result[shot.CameraKey]=shot;}
                return result;
            });}catch(Exception e) when(e is not OperationCanceledException){Warn(e);return new Dictionary<string,Shot>();}
        },token);

    public static Task<List<PhotoPoint>> DayAsync(string root,DateTime day,string cameraKey,CancellationToken token=default)
        =>Task.Run(()=>Day(root,day.Date,cameraKey,token),token);
    static List<PhotoPoint> Day(string root,DateTime day,string key,CancellationToken token)
    {
        string folder=Hub.DayPath(root,day);
        var files=new List<Shot>();
        using(var inventory=new Inventory(root,false))
        {
            if(!Directory.Exists(folder))return new();
            inventory.OpenDay(day);
            foreach(var f in new DirectoryInfo(folder).EnumerateFiles("*_VTC_*.jpg",Hub.IndexEntries))
            {
                token.ThrowIfCancellationRequested();
                if(!Hub.ArchiveName(f.Name,day,out var t))continue;
                inventory.Observe(f,t);
                var id=f.Name.Substring(28,12);
                if(key==""||id==key)files.Add(new(t,f.FullName,id));
            }
            inventory.EndDay();
        }
        var cached=new Dictionary<string,(long score,bool changed)>(StringComparer.OrdinalIgnoreCase);
        try{Access(root,db=>{
            using var q=db.Prepare("SELECT name,score,changed FROM photos WHERE day=? AND score>=0");
            q.Set(1,day.Ticks);
            while(q.Read()){token.ThrowIfCancellationRequested();cached[q.Text(0)]=(q.Number(1),q.Number(2)!=0);}
            return 0;
        });}catch(Exception e) when(e is not OperationCanceledException){Warn(e);}
        var result=new List<PhotoPoint>(files.Count);
        var cameras=new HashSet<string>();
        foreach(var s in files.OrderBy(s=>s.Time).ThenBy(s=>s.CameraKey))
        {
            bool hit=cached.TryGetValue(Path.GetFileName(s.Path),out var p);
            result.Add(new(s,hit?p.score/1000d:null,cameras.Add(s.CameraKey)||(hit&&p.changed)));
        }
        return result;
    }

    static readonly SemaphoreSlim analysis=new(1,1);
    public static async Task AnalyzeAsync(string root, DateTime day,string cameraKey,IProgress<int>? progress,CancellationToken token)
    {
        await analysis.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var points=await DayAsync(root,day,cameraKey,token).ConfigureAwait(false);
            if(!points.Any(p=>p.Score==null)){progress?.Report(100);return;}
            // Resume from each missing run, decoding just its reference photo
            // on the same camera. Never re-read the rest of a scored day.
            var required=new bool[points.Count];
            var needsReference=new HashSet<string>();
            for(int i=points.Count-1;i>=0;i--)
            {
                var point=points[i];
                required[i]=needsReference.Remove(point.Shot.CameraKey)||!point.Score.HasValue;
                if(!point.Score.HasValue)needsReference.Add(point.Shot.CameraKey);
            }
            var detectors=new Dictionary<string,SmartDetector>();
            var changes=new List<(string name,SmartResult? result)>();
            void Commit()
            {
                if(changes.Count==0)return;
                Write(root,db=>db.Transaction(()=>{
                    using var q=db.Prepare("UPDATE photos SET score=?,changed=?,tiles=? WHERE name=? AND score<0");
                    foreach(var x in changes)q.Set(1,Score(x.result)).Set(2,x.result?.Changed==true?1:0)
                        .Set(3,Mask(x.result)).Set(4,x.name).Execute();
                }));
                changes.Clear();
            }
            int percent=-1;
            for(int i=0;i<points.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                if(!required[i])continue;
                var p=points[i];
                var shot=p.Shot;
                try
                {
                    var image=await FrameProcessing.DecodeAsync(shot.Path,320,token).ConfigureAwait(false);
                    bool first=!detectors.TryGetValue(shot.CameraKey,out var detector);
                    detector??=new SmartDetector(new SmartOptions());
                    var value=await FrameProcessing.Run(()=>{
                        token.ThrowIfCancellationRequested();
                        var r=detector.Compare(image);detector.Accept();return r;
                    }).ConfigureAwait(false);
                    if(first)detectors.Add(shot.CameraKey,detector);
                    if(!p.Score.HasValue)changes.Add((Path.GetFileName(shot.Path),first?null:value));
                }
                catch(Exception e) when(e is IOException or InvalidDataException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException){ }
                if(changes.Count>=64)Commit();
                int done=(i+1)*100/points.Count;
                if(done!=percent){percent=done;progress?.Report(done);}
            }
            Commit();
            progress?.Report(100);
        }
        finally{analysis.Release();}
    }
}
