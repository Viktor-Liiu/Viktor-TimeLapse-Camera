using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Viktor;

internal static class IndexTests
{
    static void Check(bool ok,string test)
    {
        if(!ok)throw new Exception("Archive index: "+test+" "+ArchiveIndex.LastError);
        Console.WriteLine("PASS index "+test);
    }

    public static async Task Run(string folder,byte[] jpeg)
    {
        var previous=Hub.S;
        var root=Path.Combine(folder,"index-測試's");
        Directory.CreateDirectory(root);
        Hub.S=new Settings{Root=root,ReserveGB=0};
        Hub.Stats=null;
        try
        {
            var a=new CameraConfig{Key="00000000AA01"};
            var b=new CameraConfig{Key="00000000BB02"};
            var day=new DateTime(2026,4,16);
            for(int i=0;i<5;i++)Hub.Store(i%2==0?a:b,day.AddMinutes(i),jpeg);
            Hub.Scan();
            var report=await ArchiveIndex.SummaryAsync(root,"");
            Check(report.Count==1 && report[0].Photos==5 && report[0].Bytes==5L*jpeg.Length && Math.Abs(report[0].Hours-4/60d)<.00001,"legacy inventory and covered span");
            Check((await ArchiveIndex.DayAsync(root,day,a.Key)).All(x=>x.Score==null),"unscored imports");
            await ArchiveIndex.AnalyzeAsync(root,day,"",null,CancellationToken.None);
            var photos=await ArchiveIndex.DayAsync(root,day,"");
            Check(photos.Count==5 && photos.All(x=>x.Score==0) && photos.Count(x=>x.Changed)==2,"per-camera legacy analysis");
            var time=day.AddHours(1);
            var fn=Hub.Store(a,time,jpeg);
            ArchiveIndex.Record(root,new(time,fn,a.Key),jpeg.Length,new(true,6.25,2.4,new[]{1,6,27},48));
            ArchiveIndex.Skip(root,a.Key,time.AddMinutes(1),350);
            Hub.Scan();Hub.Scan();
            var days=await ArchiveIndex.SummaryAsync(root,"*");
            var first=days.Single(v=>v.CameraKey==a.Key);
            Check(first.Photos==4 && first.Activity==25 && first.Skipped==1 && first.SavedBytes==350,"repeat scan preserves live scores and daily savings");
            Check((await ArchiveIndex.LatestAsync(root))[a.Key].Path==fn && (await ArchiveIndex.DayAsync(root,day,a.Key)).Last().Score==6.25,"latest shot and precision");
            var edit=photos[2].Shot.Path;
            File.SetLastWriteTimeUtc(edit,File.GetLastWriteTimeUtc(edit).AddSeconds(5));
            var pending=await ArchiveIndex.DayAsync(root,day,"");
            Check(pending.Count(p=>p.Score==null)==1 && pending[2].Score==null,"changed file invalidates only its cached score");
            await ArchiveIndex.AnalyzeAsync(root,day,"",null,CancellationToken.None);
            var resumed=await ArchiveIndex.DayAsync(root,day,"");
            Check(resumed[2].Score==0 && resumed.Last().Score==6.25 && resumed.Count(p=>p.Changed)==3,"partial analysis preserves existing live scores");
            Check((await ArchiveIndex.SummaryAsync(folder,"")).Count==0,"archive isolation");
            using(var incomplete=new ArchiveIndex.Inventory(root,true))incomplete.Complete();
            Check((await ArchiveIndex.SummaryAsync(root,"")).Single().Photos==6,"partial directory listing preserves a day still on disk");
            Check(Hub.CalendarDays(root,b.Key,CancellationToken.None).SequenceEqual(new[]{day}) &&
                Hub.CalendarDays(root,"00000000CC03",CancellationToken.None).Count==0,"uncached dates respect the camera filter");
            File.Delete(fn);
            Hub.Scan();
            Check((await ArchiveIndex.SummaryAsync(root,"")).Single().Photos==5,"removal reconciliation");
            var original=File.ReadAllBytes(photos[0].Shot.Path);
            File.WriteAllText(ArchiveIndex.FileFor(root),new string('x',4096));
            Hub.Scan();
            Check((await ArchiveIndex.SummaryAsync(root,"")).Single().Photos==5 &&
                File.ReadAllBytes(photos[0].Shot.Path).SequenceEqual(original),"damaged database rebuilt without altering JPEGs");
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            try{await ArchiveIndex.AnalyzeAsync(root,day,"",null,cancel.Token);throw new Exception("cancellation ignored");}
            catch(OperationCanceledException){Check(true,"cancellation");}
            try{Hub.CalendarDays(root,"",cancel.Token);throw new Exception("directory cancellation ignored");}
            catch(OperationCanceledException){Check(true,"directory fallback cancellation");}
            Directory.Move(Hub.DayPath(root,day),Path.Combine(root,"removed-day"));
            Hub.Scan();
            Check((await ArchiveIndex.SummaryAsync(root,"")).All(d=>d.Photos==0),"confirmed missing day is removed from the index");
        }
        finally{Hub.S=previous;Hub.Stats=null;}
    }
}
