using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static Viktor.UI;

namespace Viktor;

public partial class Shell
{
    readonly Stopwatch dashboardUptime = Stopwatch.StartNew();
    int dashboardSpan = 7;
    int dashboardGeneration;

    FrameworkElement DashboardPage()
    {
        int generation = ++dashboardGeneration;
        var lifetime = new CancellationTokenSource();
        List<DayStats>? days = null;
        string archive = Hub.Root;
        DateTime today = DateTime.Today;
        long revision = -1;
        bool reading = false;
        DateTime retryAfter = DateTime.MinValue;
        var loadState = Text("", 12, false, "Muted");
        var trend = new StackPanel();
        var cameras = new StackPanel();
        var uptime = Text("—",13,true,"Muted");
        var metricGrid = new UniformGrid { Columns = 4, Margin = new Thickness(-4,0,-4,0) };
        TextBlock Metric(string key, string glyph)
        {
            var label = Text(T(key),13,false,"Muted");
            var icon = UI.Icon(glyph,15);
            icon.Foreground = BrushOf("Accent");
            var num = Text("—",25,true);
            num.TextWrapping=TextWrapping.NoWrap;
            num.TextTrimming=TextTrimming.CharacterEllipsis;
            var box=Card(Stack(7,Row((icon,0),(label,1)),num),12);
            box.Margin=new Thickness(4);
            metricGrid.Children.Add(box);
            return num;
        }
        var saved = Metric("d13.saved","\uE74E");
        var skipped = Metric("d13.skipped","\uE893");
        var avoided = Metric("d13.avoided","\uEDA2");
        var free = Metric("d13.free","\uE977");
        var diskNote = Text("",13,false,"Muted");
        var interval = Combo(new[]{T("d13.week"),T("d13.month")}, dashboardSpan==7?0:1);
        interval.MinWidth=125;
        AutomationProperties.SetName(interval,T("d13.period"));
        var chartCard=Card(Stack(12,Row((Text(T("d13.history"),18,true),1),(interval,0)),trend));
        var emptyHealth=Text(T("d13.noCameras"),13,false,"Muted");
        var cameraCard=Card(Stack(12,Row((Text(T("d13.cameras"),18,true),1),
            (Btn(T("mv13.title"),()=>Navigate(8)),0)),cameras));
        var statusLine=Row((diskNote,1),(loadState,0));
        var body=Stack(12,Row((Text(T("d13.title"),28,true),1),(uptime,0)),metricGrid,
            statusLine,chartCard,cameraCard);
        var scroll=Scroll(body);
        scroll.SizeChanged+=(_,_)=>metricGrid.Columns=scroll.ActualWidth<650?2:4;

        var liveRows=new Dictionary<string,(TextBlock State,TextBlock Activity)>();
        DateTime lastLive = DateTime.MinValue;
        long recentBytes = 0;
        int historyDays = 7;
        string roster="";
        void SetLive()
        {
            var now=DateTime.Now;
            var age=dashboardUptime.Elapsed;
            uptime.Text=T("d13.uptime")+"   "+(age.Days>0?string.Format(T("d13.daysShort"),age.Days)+" ":"")+age.ToString(@"hh\:mm\:ss");
            foreach(var (key,row) in liveRows)
            {
                var c=Hub.Cameras.FirstOrDefault(x=>x.Key==key);
                engine.Jobs.TryGetValue(key,out var w);
                bool offline=c==null || !devices.Any(d=>d.Id==c.Id);
                string state=offline?"offline":w?.Health is {Length:>0} health?health:w?.SlowWrite==true?"slowWrite":w?.State??"off";
                row.State.Text=T(state);
                row.State.Foreground=BrushOf(offline||state is "fault" or "busy" or "slowWrite"||!string.IsNullOrEmpty(w?.Health)?"Warn":"Accent");
                row.State.ToolTip=!string.IsNullOrEmpty(w?.Error)?w.Error:null;
                bool capturing=Hub.S.Running&&c?.Enabled==true&&c.Scheduled(now);
                int seconds=w?.CurrentSeconds>0?w.CurrentSeconds:c?.Seconds??0;
                row.Activity.Text=capturing ? Interval(seconds) : "—";
            }
            var st=Hub.Stats;
            free.Text=st==null?"—":Hub.Size(st.Free);
            free.ToolTip=free.Text;
            string available=T("d13.unknown");
            if(st!=null && recentBytes>0)
            {
                double headroom=Math.Max(0,Math.Min(st.Free-Hub.S.ReserveGB*1e9,
                    Hub.S.LimitGB>0 ? Hub.S.LimitGB*1e9-st.Bytes : double.MaxValue));
                available=string.Format(T("d13.remaining"),Math.Floor(headroom/(recentBytes/(double)historyDays)));
            }
            diskNote.Text=available;
            lastLive=now;
        }
        void Render()
        {
            var current=days?.Where(d=>d.Day.Date==today);
            recentBytes=days?.Where(x=>x.Day.Date>=today.AddDays(-7)&&x.Day.Date<today).Sum(x=>x.Bytes)??0;
            historyDays=days is {Count:>0}?Math.Clamp((today-days.Min(d=>d.Day.Date)).Days,1,7):7;
            saved.Text=current?.Sum(d=>(long)d.Photos).ToString("N0")??"—";
            skipped.Text=current?.Sum(d=>(long)d.Skipped).ToString("N0")??"—";
            avoided.Text=current==null?"—":Hub.Size(current.Sum(d=>d.SavedBytes));
            foreach(var v in new[]{saved,skipped,avoided})v.ToolTip=v.Text;
            DrawDashboardTrend(trend,days,today,dashboardSpan);
            cameras.Children.Clear();
            liveRows.Clear();
            var sizes=(days??new()).GroupBy(d=>d.CameraKey).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Bytes));
            var activity=(current??Enumerable.Empty<DayStats>()).ToDictionary(d=>d.CameraKey);
            var keys=Hub.Cameras.Select(c=>c.Key).Concat(sizes.Keys).Distinct().ToList();
            if(keys.Count==0)cameras.Children.Add(emptyHealth);
            else
            {
                double total=Math.Max(1,sizes.Values.Sum());
                Grid Cells(FrameworkElement a,FrameworkElement b,FrameworkElement c,FrameworkElement d,FrameworkElement e)=>
                    Row((a,1.2),(b,1.2),(c,.78),(d,.78),(e,1));
                cameras.Children.Add(Cells(Text(T("ex.camera"),12,false,"Muted"),Text(T("d13.state"),12,false,"Muted"),
                    Text(T("every"),12,false,"Muted"),Text(T("d13.activity"),12,false,"Muted"),Text(T("d13.disk"),12,false,"Muted")));
                foreach(string key in keys)
                {
                    var cfg=Hub.Cameras.FirstOrDefault(c=>c.Key==key);
                    var name=Text(cfg?.Name??key,14,true);
                    name.TextWrapping=TextWrapping.NoWrap;
                    name.TextTrimming=TextTrimming.CharacterEllipsis;
                    name.ToolTip=(cfg?.Name??key)+" · "+key;
                    var state=Text("",13,true,"Accent");var timing=Text("",13);
                    sizes.TryGetValue(key,out long bytes);
                    var bar=new ProgressBar{Minimum=0,Maximum=1,Value=bytes/total,Height=4};
                    var storage=Stack(4,Text(days==null?"—":Hub.Size(bytes),13,true),bar);
                    string rate=activity.TryGetValue(key,out var day)?(day.Activity/100).ToString("P0"):"—";
                    var row=Cells(name,state,timing,Text(rate,13),storage);
                    cameras.Children.Add(new Border{BorderBrush=BrushOf("Line"),BorderThickness=new Thickness(0,1,0,0),
                        Margin=new Thickness(0,7,0,0),Padding=new Thickness(0,8,0,0),Child=row});
                    liveRows[key]=(state,timing);
                }
            }
            roster=string.Join("\n",Hub.Cameras.Select(c=>c.Key));
            SetLive();
        }
        async Task Read()
        {
            if(reading || lifetime.IsCancellationRequested)return;
            reading=true;
            long observed=ArchiveIndex.Revision;
            string root=Hub.Root;
            loadState.Text=T("d13.loading");
            try
            {
                var data=await ArchiveIndex.SummaryAsync(root,"*",lifetime.Token);
                if(generation!=dashboardGeneration||page!=7||root!=Hub.Root||lifetime.IsCancellationRequested)return;
                if(data.Count==0 && ArchiveIndex.LastError.Length>0)
                {
                    loadState.Text=T("d13.readError");loadState.ToolTip=ArchiveIndex.LastError;
                    revision=-1;return;
                }
                days=data; archive=root;revision=observed;today=DateTime.Today;
                loadState.Text=ArchiveIndex.Busy?T("d13.indexing"):"";
                Render();
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(page==7 && !lifetime.IsCancellationRequested){loadState.Text=T("d13.readError");loadState.ToolTip=e.Message;}
            }
            finally{reading=false;retryAfter=DateTime.Now.AddSeconds(10);}
        }
        interval.SelectionChanged+=(_,_)=>{dashboardSpan=interval.SelectedIndex==1?30:7;DrawDashboardTrend(trend,days,today,dashboardSpan);};
        scroll.Unloaded+=(_,_)=>lifetime.Cancel();
        Render();
        refresh=()=>{
            if(DateTime.Now-lastLive>TimeSpan.FromSeconds(1)){
                if(archive!=Hub.Root){days=null;archive=Hub.Root;revision=-1;retryAfter=DateTime.MinValue;Render();}
                else if(roster!=string.Join("\n",Hub.Cameras.Select(c=>c.Key)))Render();
                else SetLive();
            }
            if(DateTime.Now>=retryAfter && (revision!=ArchiveIndex.Revision || today!=DateTime.Today || days==null))
                _=Read();
            else if(!reading&&days!=null)loadState.Text=ArchiveIndex.Busy?T("d13.indexing"):"";
        };
        _=Read();
        return scroll;
    }

    static void DrawDashboardTrend(Panel host,List<DayStats>? data,DateTime end,int span)
    {
        host.Children.Clear();
        if(data==null){host.Children.Add(Text("—",18,false,"Muted"));return;}
        var start=end.AddDays(1-span);
        var groups=data.Where(d=>d.Day.Date>=start&&d.Day.Date<=end).GroupBy(d=>d.Day.Date)
            .ToDictionary(g=>g.Key,g=>(Saved:g.Sum(d=>(long)d.Photos),Skipped:g.Sum(d=>(long)d.Skipped)));
        var max=Math.Max(1,groups.Values.Select(v=>v.Saved+v.Skipped).DefaultIfEmpty().Max());
        var legend=new WrapPanel();
        void Key(string text,string brush)
        {
            var p=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,18,6)};
            p.Children.Add(new Border{Width=10,Height=10,CornerRadius=new CornerRadius(2),Background=BrushOf(brush),Margin=new Thickness(0,0,6,0)});
            p.Children.Add(Text(T(text),12,false,"Muted"));legend.Children.Add(p);
        }
        Key("d13.photos","Fill");Key("d13.skips","CheckLine");
        host.Children.Add(legend);
        const double plotHeight=118;
        var plot=new Grid{Height=plotHeight+28,ClipToBounds=true};
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var axis=new Grid{Height=plotHeight,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Top};
        foreach(var (label,anchor) in new[]{(max.ToString("N0"),VerticalAlignment.Top),("0",VerticalAlignment.Bottom)})
        {var t=Text(label,11,false,"Muted");t.VerticalAlignment=anchor;axis.Children.Add(t);}
        grid.Children.Add(axis);Grid.SetColumn(plot,1);grid.Children.Add(plot);host.Children.Add(grid);
        foreach(double y in new[]{0d,plotHeight/2,plotHeight})plot.Children.Add(new Border{Height=1,Background=BrushOf("Line"),
            IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,y,0,0)});
        var bars=new UniformGrid{Rows=1,Columns=span,VerticalAlignment=VerticalAlignment.Top,Height=plotHeight};
        for(int i=0;i<span;i++)
        {
            var day=start.AddDays(i);
            groups.TryGetValue(day,out var n);
            var bar=new Grid{Background=Brushes.Transparent};
            string tip=day.ToString("D")+"\n"+T("d13.photos")+"  "+n.Saved.ToString("N0")+"\n"+T("d13.skips")+"  "+n.Skipped.ToString("N0");
            bar.ToolTip=tip;AutomationProperties.SetName(bar,tip);
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Bottom,MaxWidth=44,Margin=new Thickness(span==7?4:1.5,0,span==7?4:1.5,0)};
            if(n.Skipped>0)stack.Children.Add(new Border{Height=plotHeight*n.Skipped/max,Background=BrushOf("CheckLine"),CornerRadius=new CornerRadius(2,2,0,0)});
            if(n.Saved>0)stack.Children.Add(new Border{Height=plotHeight*n.Saved/max,Background=BrushOf("Fill"),CornerRadius=new CornerRadius(n.Skipped==0?2:0,n.Skipped==0?2:0,0,0)});
            bar.Children.Add(stack);bars.Children.Add(bar);
        }
        plot.Children.Add(bars);
        foreach(var (date,anchor) in new[]{(start,HorizontalAlignment.Left),(start.AddDays(span/2),HorizontalAlignment.Center),(end,HorizontalAlignment.Right)})
        {var text=Text(date.ToString("M"),11,false,"Muted");text.HorizontalAlignment=anchor;text.VerticalAlignment=VerticalAlignment.Bottom;plot.Children.Add(text);}
    }
}
