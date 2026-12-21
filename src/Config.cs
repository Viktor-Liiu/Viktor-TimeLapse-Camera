using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using static Viktor.UI;
namespace Viktor;
public partial class Shell {
    readonly int[] intervals={2,5,10,15,30,60,300,600,1800,3600};
    readonly Dictionary<string,List<string>> formats=new();
    static string Interval(int s)=>s%3600==0?s/3600+" "+T("hours"):s%60==0?s/60+" "+T("mins"):s+" "+T("secs");
    string MaxFor(CameraConfig c)=>formats.GetValueOrDefault(c.Key)?.FirstOrDefault()??"";
    string SizeFor(CameraConfig c)=>c.Actual!=""?c.Actual:c.Resolution!=""?c.Resolution:MaxFor(c);
    double Average(CameraConfig c){
        var samples=c.Samples;if(samples.Count>0)return samples.Average();
        var v=SizeFor(c).Split('x');
        if(v.Length==2&&int.TryParse(v[0],out int w)&&int.TryParse(v[1],out int h))
            return w*(double)h*(0.07+0.16*Math.Pow(c.Quality/92.0,7));
        return 0;
    }
    double Daily(CameraConfig c,int seconds)=>Math.Ceiling((double)c.WindowSeconds/seconds)*Average(c);
    static string Hm(int m)=>$"{m/60:00}:{m%60:00}";
    static bool ParseTime(string v,out int m){
        var ok=DateTime.TryParseExact(v.Trim(),new[]{"H:mm","HH:mm"},Hub.Inv,DateTimeStyles.None,out var d);m=d.Hour*60+d.Minute;return ok;
    }
    static TextBox Input(string text)=>new(){Text=text};
    void Warn(string key)=>MessageBox.Show(this,T(key),Title,MessageBoxButton.OK,MessageBoxImage.Information);
    FrameworkElement CameraPage(){
        if(Current is not {} c)return EmptyCameras();
        var choose=Picker(()=>Navigate(1));var enabled=Check("useCam",c.Enabled);
        var sizes=new ComboBox();
        var error=Text("",13,false,"Warn");error.Visibility=Visibility.Collapsed;
        void SetSizes(List<string> list){
            var values=new List<string>{T("max")+(list.Count>0?"  ·  "+list[0]:"")};
            values.AddRange(list);if(c.Resolution!=""&&!values.Contains(c.Resolution))values.Add(c.Resolution);
            sizes.ItemsSource=values;sizes.SelectedIndex=Math.Max(0,values.IndexOf(c.Resolution));
        }
        SetSizes(formats.GetValueOrDefault(c.Key)??new());
        var scan=Btn(T("detect"),async ()=>{
            try{formats[c.Key]=await CamSession.FormatsAsync(c.Id);SetSizes(formats[c.Key]);}
            catch(Exception e){error.Visibility=Visibility.Visible;error.Text=e.Message;}
        });
        var mode=Combo(new[]{T("modeAuto"),T("modeOn"),T("modeTemp")},c.Mode);
        var interval=Combo(intervals.Select(Interval).Append(T("custom")),Array.IndexOf(intervals,c.Seconds) is int i&&i>=0?i:intervals.Length);
        var seconds=Input(c.Seconds.ToString());
        void Sync(){seconds.IsEnabled=interval.SelectedIndex==intervals.Length;if(!seconds.IsEnabled)seconds.Text=intervals[interval.SelectedIndex].ToString();}
        interval.SelectionChanged+=(_,_)=>Sync();Sync();
        var q=Input(c.Quality.ToString());
        var rot=Combo(new[]{"0°","90°","180°","270°"},c.Rotate/90);
        var mirror=Check("mirror",c.FlipX);var flip=Check("flip",c.FlipY);
        var smart=new SmartPanel(c,()=>engine.Jobs.GetValueOrDefault(c.Key));
        AdaptivePanel adaptive=null!;
        CameraScene? Snapshot(){
            if(!int.TryParse(seconds.Text,out var sec)||sec<2||sec>86400 || !int.TryParse(q.Text,out var quality)||quality<1||quality>100){
                Warn("invalid");return null;
            }
            if(!smart.TryRead(out var options)||!adaptive.TryRead(out var speed,out var health))return null;
            return new(){Seconds=sec,Quality=quality,Smart=options,Adaptive=speed,Health=health};
        }
        void LoadScene(CameraScene scene,bool builtin){
            var options=(scene.Smart??new()).Copy();
            if(builtin){
                if(!smart.TryRead(out var existing))return;
                options.Regions=existing.Regions;
                if(options.Denoise==existing.Denoise && options.IgnoreLighting==existing.IgnoreLighting && options.Local==existing.Local)
                    options.Calibration=existing.Calibration;
            }
            int idx=Array.IndexOf(intervals,scene.Seconds);
            interval.SelectedIndex=idx>=0?idx:intervals.Length;
            seconds.Text=scene.Seconds.ToString();q.Text=scene.Quality.ToString();
            smart.SetOptions(options);adaptive.SetOptions(scene.Adaptive??new(),scene.Health??new());
        }
        adaptive=new AdaptivePanel(c,Snapshot,LoadScene,()=>engine.Jobs.GetValueOrDefault(c.Key)?.RetryNow());
        var begin=Input(Hm(c.Start));var end=Input(Hm(c.End));
        var week=new WrapPanel();var days=new CheckBox[7];
        for(int j=1;j<=7;j++){int n=j%7;var box=new CheckBox{Content=CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)n),IsChecked=(c.Week&(1<<n))!=0,Margin=new Thickness(0,0,16,0)};days[n]=box;week.Children.Add(box);}
        var save=Btn(T("apply"),async ()=>{
            if(working)return;
            var mask=Enumerable.Range(0,7).Sum(n=>days[n].IsChecked==true?1<<n:0);
            if(!int.TryParse(seconds.Text,out int sec)||sec<2||sec>86400||!int.TryParse(q.Text,out int quality)||quality<1||quality>100||
                mask==0||
                !ParseTime(begin.Text,out int start)||!ParseTime(end.Text,out int stop)){Warn("invalid");return;}
            if(!smart.TryRead(out var options)||!adaptive.TryRead(out var speed,out var health))return;
            var res=sizes.SelectedIndex>0?sizes.SelectedItem?.ToString()??"":"";
            CapturePolicy.UpdateGeometry(options,c,rot.SelectedIndex*90,mirror.IsChecked==true,flip.IsChecked==true,res);
            working=true;IsEnabled=false;
            try{
                await engine.Stop();
                if(res!=c.Resolution||quality!=c.Quality){c.Samples=new();c.Actual="";}
                c.Quality=quality;c.Resolution=res;c.Mode=mode.SelectedIndex;c.Seconds=sec;c.Week=mask;c.Start=start;c.End=stop;
                c.Enabled=enabled.IsChecked==true;c.Rotate=rot.SelectedIndex*90;c.FlipX=mirror.IsChecked==true;c.FlipY=flip.IsChecked==true;
                c.Smart=options;c.ReviewSensitivity=false;
                c.Adaptive=speed;c.HealthOptions=health;c.Scenes=adaptive.Scenes;
                if(!Hub.Cameras.Any(v=>v.Enabled))Hub.S.Running=false;
                Hub.Save();Hub.Log(c.Name+" • "+T("applied"));Navigate(1);Feedback();
            }finally{IsEnabled=true;working=false;if(!exiting)engine.Start();}
        },true);
        var root=new DockPanel();
        var title=Header("cameras",Row((Btn(T("refresh"),async ()=>await ResetJobs()),0),(save,0)));
        title.Margin=new Thickness(0,0,6,15);DockPanel.SetDock(title,Dock.Top);root.Children.Add(title);
        var controls=Stack(15,Card(Stack(14,Row((choose,1),(enabled,0)),Row((Field("resolution",Row((sizes,1),(scan,0))),1.17),(Field("mode",mode),1)),Text(T("meeting"),13,false,"Muted"),error)),
          Card(Stack(13,Text(T("schedule"),18,true),Row((Field("every",interval),1.3),(Field("customTime",seconds),1),(Field("from",begin),1),(Field("until",end),1)),week,Text(T("overnight"),13,false,"Muted"))));
        if(c.ReviewSensitivity)controls.Children.Add(new Border{Margin=new Thickness(0,14,0,0),Padding=new Thickness(14,10,14,10),Background=BrushOf("Soft"),CornerRadius=new CornerRadius(8),Child=Text(T("sc.migrated"),13,false,"Accent")});
        smart.Margin=new Thickness(0,15,0,0);
        controls.Children.Add(smart);
        controls.Children.Add(adaptive);
        var image=Card(Stack(12,Text(T("image"),18,true),Row((Field("quality",q),1),(Field("rotate",rot),1)),Row((mirror,1),(flip,1))));
        image.Margin=new Thickness(0,15,0,0);controls.Children.Add(image);
        root.Children.Add(Scroll(controls));return root;
    }
    void Feedback(){sidebar.Text="✓  "+T("applied");tray?.ShowBalloonTip(1700,Title,T("applied"),System.Windows.Forms.ToolTipIcon.Info);}
    FrameworkElement StoragePage(){
        var s=Hub.S;var root=Input(s.Root);var keep=Input(s.KeepDays.ToString());var cap=Input(s.LimitGB.ToString());var reserve=Input(s.ReserveGB.ToString());var clean=Check("clean",s.Cleanup);
        var choose=Btn(T("browse"),()=>{
            var dial=new OpenFolderDialog{InitialDirectory=Directory.Exists(root.Text)?root.Text:Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)};
            if(dial.ShowDialog(this)==true)root.Text=dial.FolderName;
        });
        var stats=Text("",14,true,"Accent");var eta=Text("",13,false,"Muted");
        var save=Btn(T("apply"),async ()=>{
            if(Hub.VideoBusy||working||maintenance){Warn("wait");return;}
            static bool Number(string t,out double n)=>double.TryParse(t,NumberStyles.Float,CultureInfo.CurrentCulture,out n)&&double.IsFinite(n)&&n>=0&&n<1e7;
            if(!Path.IsPathFullyQualified(root.Text.Trim())||!int.TryParse(keep.Text,out int days)||days<0||days>36500||
                !Number(cap.Text,out double limit)||!Number(reserve.Text,out double min)){Warn("badDisk");return;}
            string path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Text.Trim()));
            bool cleanup=clean.IsChecked==true;
            if(cleanup && (!s.Cleanup||days!=s.KeepDays||limit!=s.LimitGB||path!=s.Root)&&
                MessageBox.Show(this,T("confirmClean"),Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            working=true;
            try{
                await Task.Run(()=>Directory.CreateDirectory(path));
                if(exiting||Hub.VideoBusy||maintenance){if(!exiting)Warn("wait");return;}
                IsEnabled=false;
                await engine.Stop();
                if(s.Root!=path){archiveTask?.Cancel();indexStatus="";s.LastReport=default;}
                lock(Hub.Disk){s.Root=path;s.KeepDays=days;s.ReserveGB=min;s.LimitGB=limit;s.Cleanup=cleanup;Hub.Stats=null;}
                Hub.Save();nextSweep=default;Navigate(4);Feedback();
            }finally{working=false;IsEnabled=true;if(!exiting)engine.Start();}
        },true);
        var table=new StackPanel();
        void Line(string a,string b,string d,string e,bool hi=false){
            var row=Row((Text(a,13,hi),1),(Text(b,13,hi),1),(Text(d,13,hi,"Accent"),1),(Text(e,13,hi),1));
            table.Children.Add(new Border{Child=row,Padding=new Thickness(9,6,9,6),CornerRadius=new CornerRadius(5),Background=hi?BrushOf("Soft"):Brushes.Transparent});
        }
        var info=Text("",13,false,"Muted");
        var skipped=Text("",16,true);var space=Text("",16,true,"Accent");var forced=Text("",16,true);
        var figures=Stack(6,Text(T("sc.stats"),15,true),Row((Field("sc.skip",skipped),1),(Field("sc.space",space),1.15),(Field("sc.force",forced),1)),Text(T("sc.about"),12,false,"Muted"));
        void ShowTotals(){
            var totals=Current?.Totals??new();
            figures.Visibility=Current?.Smart.Enabled==true||totals.Saved+totals.Skipped>0?Visibility.Visible:Visibility.Collapsed;
            skipped.Text=$"{totals.Skipped:N0} / {totals.Skipped+totals.Saved:N0}";
            space.Text=totals.SavedBytes+totals.SkippedBytes==0?"—":$"{Hub.Size(totals.SkippedBytes)}  ·  {totals.Savings:P1}";
            forced.Text=totals.Forced.ToString("N0");
        }
        void Recalc(){
            ShowTotals();
            table.Children.Clear();
            Line(T("every"),T("photos"),T("daily"),T("monthly"),true);
            if(Current is not {} c)return;
            double avg=Average(c);
            foreach(int sec in intervals.Append(c.Seconds).Distinct().Order()){
                double size=Daily(c,sec);
                Line(Interval(sec),Math.Ceiling(c.WindowSeconds/(double)sec).ToString("N0"),avg>0?Hub.Size(size):"—",avg>0?Hub.Size(size*30):"—",c.Seconds==sec);
            }
            info.Text=SizeFor(c)+"  ·  JPEG "+c.Quality+"%  ·  "+(c.Samples.Count==0?T("rough"):T("measured")+" ("+c.Samples.Count+")")+"  ·  "+(avg>0?Hub.Size(avg):"—")+" / "+T("perImage");
        }
        var picker=Picker(Recalc);picker.Width=230;Recalc();
        int samples=Current?.Samples.LastOrDefault()??0;
        refresh=()=>{
            ShowTotals();
            int n=Current?.Samples.LastOrDefault()??0;if(samples!=n){samples=n;Recalc();}
            var st=Hub.Stats;
            stats.Text=st!=null?$"{st.Count:N0} "+T("photos")+"   ·   "+Hub.Size(st.Bytes)+"   ·   "+Hub.Size(st.Free)+" "+T("free"):T("awaitScan");
            var enabled=Hub.Cameras.Where(c=>c.Enabled).ToList();
            var total=enabled.Sum(c=>Daily(c,c.Adaptive.Enabled?Math.Max(2,engine.Jobs.GetValueOrDefault(c.Key)?.CurrentSeconds??c.Seconds):c.Seconds)*System.Numerics.BitOperations.PopCount((uint)c.Week)/7);
            double usable=st==null?0:Math.Max(0,Math.Min(st.Free-s.ReserveGB*1e9,s.LimitGB>0?s.LimitGB*1e9-st.Bytes:double.MaxValue));
            eta.Text=total>0&&enabled.All(c=>Average(c)>0)?T("combined")+"   "+Hub.Size(total)+" / "+T("day")+(st!=null?"    ·    "+Math.Floor(usable/total).ToString("N0")+" "+T("remaining"):""):"";
        };
        return Scroll(Stack(14,Header("storage",save),
          Card(Stack(9,Row((root,1),(choose,0)),stats,eta)),
          Card(Stack(10,Row((Text(T("forecast"),18,true),1),(picker,0)),figures,info,table,Text(T("estimateNote"),12,false,"Muted"))),
          Card(Stack(12,Text(T("retention"),18,true),Row((Field("keep",keep),1),(Field("cap",cap),1),(Field("reserve",reserve),1)),clean,Text(T("diskNote"),13,false,"Muted")))));
    }
    FrameworkElement LogPage(){
        var output=Input("");output.FontFamily=new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");output.FontSize=13;
        output.IsReadOnly=true;output.TextWrapping=TextWrapping.Wrap;output.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        output.VerticalContentAlignment=VerticalAlignment.Top;output.Padding=new Thickness(12);
        void Read(){
            if(!File.Exists(Hub.LogFile)){output.Text=T("noLog");return;}
            using var file=new FileStream(Hub.LogFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(file.Length>260000)file.Seek(-260000,SeekOrigin.End);
            using var reader=new StreamReader(file);if(file.Position>0)reader.ReadLine();
            output.Text=string.Join(Environment.NewLine,reader.ReadToEnd().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries).TakeLast(600).Reverse());
        }
        Read();
        var p=new DockPanel();var head=Header("activity",Row((Btn(T("folder"),()=>Hub.Explore(Hub.Data)),0),(Btn(T("refresh"),Read),0)));
        head.Margin=new Thickness(0,0,0,18);DockPanel.SetDock(head,Dock.Top);p.Children.Add(head);p.Children.Add(output);return p;
    }
    FrameworkElement SettingsPage(){
        var s=Hub.S;var language=Combo(Names,Math.Max(0,Array.IndexOf(Codes,s.Language)));
        var theme=Combo(new[]{T("system"),T("light"),T("dark")},s.Theme);
        var startup=Check("startup",s.Startup);var awake=Check("awake",s.Awake);
        var warnings=Check("ix.alerts",s.NotifyIssues);var reports=Check("ix.daily",s.NotifySummary);
        var save=Btn(T("apply"),()=>{
            if(Hub.VideoBusy){Warn("wait");return;}
            s.Language=Codes[language.SelectedIndex];s.Theme=theme.SelectedIndex;
            s.Awake=awake.IsChecked==true;s.Startup=startup.IsChecked==true;
            s.NotifyIssues=warnings.IsChecked==true;s.NotifySummary=reports.IsChecked==true;
            if(s.Configured)Hub.SetStartup();Hub.Save();Build();CreateTray();Update();Feedback();
        },true);
        return Scroll(Stack(18,Header("settings",save),
          Card(Stack(15,Text(T("appearance"),18,true),Row((Field("language",language),1),(Field("theme",theme),1)))),
          Card(Stack(12,Text(T("background"),18,true),startup,awake,warnings,reports,Text(T("trayNote"),13,false,"Muted"))),
          ArchiveTools(),
          UpdateCard(),
          Card(Stack(11,Text(Hub.Title+"   "+typeof(Shell).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,18,true),Text("© 2026  "+Hub.Author),Text(T("privacy"),13,false,"Muted"),Row((Btn(T("notices"),()=>Hub.Explore(Path.Combine(AppContext.BaseDirectory,"Notices"))),1),(Btn(T("exit"),async ()=>await Quit()),1))))));
    }
}
