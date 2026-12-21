using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Forms=System.Windows.Forms;
using static Viktor.UI;

namespace Viktor;
public static class Program {
    [STAThread]public static void Main(string[] args){
        if(StudioWorker.TryRun(args))return;
        using var active=new Mutex(true,@"Local\ViktorTimeLapse.1",out var fresh);
        using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\ViktorTimeLapse.Open");
        if(!fresh){signal.Set();return;}
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        // If window creation just failed, attempting to create an error dialog
        // can itself terminate the application (including the WinForms tray).
        void Report(Exception e){
            Hub.Log(e.ToString());
            if(!CaptureErrors.LowResources(e))MessageBox.Show(e.Message,Hub.Title);
        }
        app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;Report(e.Exception);};
        Forms.Application.ThreadException+=(_,e)=>Report(e.Exception);
        Apply();
        var shell=new Shell();
        var reg=ThreadPool.RegisterWaitForSingleObject(signal,(_,_)=>app.Dispatcher.InvokeAsync(shell.Reveal),null,-1,false);
        app.Startup+=async (_,_)=>await shell.Boot(args.Contains("--tray")&&Hub.S.Configured);
        app.Run();
        reg.Unregister(null);GC.KeepAlive(active);
    }
}

public partial class Shell : Window {
    readonly Engine engine=new();
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(240)};
    readonly string[] pages={"monitor","cameras","playback","export","storage","activity","settings","d13.title","mv13.title"};
    readonly string[] icons={"\uE714","\uE90F","\uE768","\uE8B2","\uEDA2","\uE9D9","\uE713","\uE9D2","\uE80A"};
    bool compact;
    Action? layoutRail;
    readonly List<Button> nav=new();
    ContentControl pane=null!;
    TextBlock sidebar=null!,summary=null!;
    PlaybackPage? playback;
    ExportPage export=null!;
    Forms.NotifyIcon? tray;
    System.Drawing.Icon? trayIcon;
    int trayState=-1;
    [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr icon);
    void TrayIcon(int state){
        if(tray==null || trayState==state)return;
        using var bmp=new System.Drawing.Bitmap(32,32);
        using var g=System.Drawing.Graphics.FromImage(bmp);
        using var stream=Application.GetResourceStream(new Uri("pack://application:,,,/Camera.ico")).Stream;
        using var icon=new System.Drawing.Icon(stream,32,32);
        g.DrawIcon(icon,new System.Drawing.Rectangle(0,0,32,32));
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.FillEllipse(System.Drawing.Brushes.White,17,17,15,15);
        g.FillEllipse(state==0?System.Drawing.Brushes.SlateGray:state==1?System.Drawing.Brushes.LimeGreen:System.Drawing.Brushes.DarkOrange,19,19,11,11);
        var handle=bmp.GetHicon();
        System.Drawing.Icon updated;
        try{using var raw=System.Drawing.Icon.FromHandle(handle);updated=(System.Drawing.Icon)raw.Clone();}
        finally{DestroyIcon(handle);}
        tray.Icon=updated;trayIcon?.Dispose();trayIcon=updated;trayState=state;
    }
    Forms.ToolStripMenuItem? trayStatus,trayPause;
    Action? refresh;
    int page;
    string selected="";
    bool exiting,maintenance,awaken,working,preparing;
    DateTime nextSweep,autoAt;
    List<CamDevice> devices=new();
    CameraConfig? Current=>Hub.Cameras.FirstOrDefault(c=>c.Key==selected)??Hub.Cameras.FirstOrDefault();
    Worker? Job=>Current is {} c && engine.Jobs.TryGetValue(c.Key,out var job)?job:null;
    public Shell(){
        engine.Maximum=MaxFor;
        Title=Hub.Title; FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Yu Gothic UI");
        FontSize=14; MinWidth=1000;MinHeight=650;
        Width=Math.Min(SystemParameters.WorkArea.Width-22,1240);Height=Math.Min(SystemParameters.WorkArea.Height-26,820);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Icon=BitmapDecoder.Create(new Uri("pack://application:,,,/Camera.ico"),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames.OrderByDescending(b=>b.PixelWidth).First();
        Closing+=(_,e)=>{if(exiting)return;e.Cancel=true;HideToTray();};
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)HideToTray();};
        clock.Tick+=(_,_)=>Tick();
    }
    public async Task Boot(bool hidden){
        CreateTray();Build();
        if(Hub.S.Configured&&Hub.S.Startup&&!hidden)try{Hub.SetStartup();}catch(Exception e){Hub.Log(e.Message);}
        if(!hidden)Show();
        bool wasEmpty=Current==null;
        await FindDevices();
        if(exiting)return;
        engine.Start();
        if(page==0 || page==8 || (page==1 && wasEmpty))Navigate(page);
        SystemEvents.PowerModeChanged+=Power;
        clock.Start();Tick();StartUpdates();
    }
    async Task FindDevices(){
        try{
            devices=await CamSession.DevicesAsync();
            foreach(var d in devices){
                var key=Hub.KeyFor(d.Id);
                try{formats[key]=await CamSession.ProfileSizesAsync(d.Id);}catch(Exception ex){Hub.Log(ex.Message);}
                if(Hub.Cameras.Any(c=>c.Key==key))continue;
                Hub.Cameras.Add(new(){Key=key,Id=d.Id,Name=d.Name,Enabled=Hub.Cameras.Count==0&&!Hub.S.Configured});
            }
            if(selected=="")selected=(Hub.Cameras.FirstOrDefault(c=>c.Enabled)??Current)?.Key??"";
        }catch(Exception e){Hub.Log(e.Message);}
    }
    void Power(object? sender,PowerModeChangedEventArgs e){
        if(e.Mode==PowerModes.Resume)Dispatcher.InvokeAsync(async ()=>{await ResetJobs();nextSweep=default;Hub.Log(T("resume"));});
    }
    async Task ResetJobs(){
        if(working||exiting)return;working=true;
        try{await engine.Stop();await FindDevices();if(!exiting)engine.Start();if(page<=1||page==8)Navigate(page);}
        finally{working=false;}
    }
    void CreateTray(){
        DisposeTray();
        var menu=new Forms.ContextMenuStrip();
        trayStatus=new Forms.ToolStripMenuItem(){Enabled=false};menu.Items.Add(trayStatus);
        void Add(string name,Action act)=>menu.Items.Add(T(name),null,(_,_)=>Dispatcher.InvokeAsync(act));
        Add("open",Reveal);Add("snap",Snap);
        trayPause=new Forms.ToolStripMenuItem();trayPause.Click+=(_,_)=>Toggle();menu.Items.Add(trayPause);
        Add("playback",()=>{Reveal();Navigate(2);});Add("folder",()=>Hub.Explore(Hub.Root));
        menu.Items.Add(new Forms.ToolStripSeparator());Add("exit",async ()=>await Quit());
        tray=new Forms.NotifyIcon{Text=Hub.Title,Visible=true,ContextMenuStrip=menu};
        trayState=-1;TrayIcon(0);
        tray.DoubleClick+=(_,_)=>Reveal();
    }
    void DisposeTray(){
        var menu=tray?.ContextMenuStrip;
        tray?.Dispose();tray=null;
        menu?.Dispose();trayIcon?.Dispose();trayIcon=null;
    }
    public void Reveal(){Show();WindowState=WindowState.Normal;Activate();if(page==2)playback?.Refresh();}
    void HideToTray(){engine.Release();playback?.Stop();export?.SuspendPreview();Hide();}
    async Task Quit(){
        if(exiting)return;
        if(Hub.VideoBusy && MessageBox.Show(this,T("cancelVideo"),Hub.Title,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        exiting=true;clock.Stop();archiveTask?.Cancel();SystemEvents.PowerModeChanged-=Power;
        DisposeTray();ExportPage.CancelAll();export?.DisposePreview();playback?.Stop();SetThreadExecutionState(0x80000000);
        await Task.WhenAny(Task.WhenAll(engine.Stop(),ExportPage.WaitForIdleAsync()),Task.Delay(8000));
        if(Hub.S.Configured)Hub.Save();Application.Current.Shutdown();
    }
    public void Build(){
        Apply();Language=System.Windows.Markup.XmlLanguage.GetLanguage(Hub.S.Language);
        Background=BrushOf("Bg");Foreground=BrushOf("Ink");
        playback?.Stop();playback=null;export?.DisposePreview();export=new();
        export.Notify=text=>tray?.ShowBalloonTip(5000,Hub.Title,text,Forms.ToolTipIcon.Info);
        var side=new DockPanel{Margin=new Thickness(12,18,12,17)};
        var logo=new Image{Source=Icon,Width=38,Height=38};RenderOptions.SetBitmapScalingMode(logo,BitmapScalingMode.HighQuality);
        var mark=new Border{Background=BrushOf("Brand"),CornerRadius=new CornerRadius(10),Padding=new Thickness(3),Child=logo};
        var fold=Btn("",()=>{compact=!compact;layoutRail?.Invoke();});
        fold.Content=IconFor("\uE700");fold.Padding=new Thickness(6);fold.Width=36;fold.ToolTip=T("ix.sidebar");
        fold.BorderBrush=fold.Background=Brushes.Transparent;
        var brand=Row((mark,0),(Stack(0,Text("Viktor’s",16,true,"Navy"),Text("TimeLapse Camera",11,true,"Muted")),1),(fold,0));
        brand.Margin=new Thickness(2,0,0,21);DockPanel.SetDock(brand,Dock.Top);side.Children.Add(brand);
        sidebar=Text("",14,true,"Accent");summary=Text("",12,false,"Muted");
        var foot=Stack(7,sidebar,summary);foot.Margin=new Thickness(10,12,0,0);DockPanel.SetDock(foot,Dock.Bottom);side.Children.Add(foot);
        var buttons=new StackPanel();nav.Clear();
        for(int i=0;i<pages.Length;i++){
            int n=i;var b=Btn("",()=>Navigate(n));b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Margin=new Thickness(0,i==6?11:0,0,4);
            System.Windows.Automation.AutomationProperties.SetName(b,T(pages[i]));
            nav.Add(b);
        }
        foreach(int i in new[]{7,0,8,1,2,3,4,5,6})buttons.Children.Add(nav[i]);
        side.Children.Add(new ScrollViewer{Content=buttons,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var rail=new Border{Child=side,Background=BrushOf("Rail"),BorderBrush=BrushOf("Line"),BorderThickness=new Thickness(0,0,1,0)};
        layoutRail=()=>{
            rail.Width=compact?72:225;
            mark.Visibility=foot.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            ((FrameworkElement)brand.Children[1]).Visibility=mark.Visibility;
            brand.ColumnDefinitions[1].Width=brand.ColumnDefinitions[3].Width=new GridLength(compact?0:9);
            for(int i=0;i<nav.Count;i++){
                var b=nav[i];bool on=page==i;
                b.ToolTip=compact?T(pages[i]):null;b.Padding=new Thickness(compact?12:13,10,7,10);
                b.Background=b.BorderBrush=on?BrushOf("Soft"):Brushes.Transparent;
                b.Foreground=BrushOf(on?"Accent":"Muted");var icon=IconFor(icons[i]);icon.Foreground=b.Foreground;
                b.Content=compact?icon:Row((icon,-22),(Text(T(pages[i]),14,on,on?"Accent":"Ink"),1));
            }
        };
        var shell=new DockPanel();DockPanel.SetDock(rail,Dock.Left);shell.Children.Add(rail);
        pane=new ContentControl{Margin=new Thickness(27,24,21,21),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        shell.Children.Add(pane);Content=shell;Navigate(page);
    }
    public void Navigate(int index){
        engine.Release();playback?.Stop();refresh=null;page=index;
        layoutRail?.Invoke();
        pane.Content=null;
        if(index==2){
            playback??=new((a,b,key)=>{Navigate(3);export.Choose(a,b,key);});pane.Content=playback;playback.Refresh();
        }else if(index==3){pane.Content=export;export.Refresh();}
        else pane.Content=index switch{0=>MonitorPage(),1=>CameraPage(),4=>StoragePage(),5=>LogPage(),7=>DashboardPage(),8=>MultiViewPage(),_=>SettingsPage()};
        Update();
    }
    static TextBlock IconFor(string glyph)=>UI.Icon(glyph);
    [DllImport("kernel32.dll")]static extern uint SetThreadExecutionState(uint flags);
    async void Tick(){
        Update();
        CheckAlerts();
        bool hold=Hub.S.Awake && Hub.S.Running&&Hub.Cameras.Any(c=>c.Enabled&&c.Scheduled(DateTime.Now));
        if(hold!=awaken){SetThreadExecutionState(hold?0x80000001u:0x80000000u);awaken=hold;}
        if(DateTime.Now>=autoAt&&Hub.S.Configured){autoAt=DateTime.Now.AddMinutes(1);try{await export.AutoAsync();}catch(Exception e){Hub.Log(e.Message);}}
        if(DateTime.Now>=nextSweep&&!maintenance&&!Hub.VideoBusy){
            nextSweep=DateTime.Now.AddMinutes(15);maintenance=true;
            try{
                await Task.Run(()=>{
                    var root=Hub.Root;
                    if(Directory.Exists(root))Hub.Scan(true);
                    else if(!Hub.S.Configured){
                        var dir=Directory.GetParent(root);
                        while(dir!=null&&!dir.Exists)dir=dir.Parent;
                        if(dir!=null && !Hub.S.Configured && root==Hub.Root)
                            Hub.Stats=new Usage(0,0,Hub.Free(dir.FullName));
                    }
                });
                if(page==2 && playback!=null)await playback.UpdateCalendarAsync();
            }catch(Exception e){Hub.Log(e.Message);}finally{maintenance=false;}
        }
    }
    void Update(){
        var jobs=engine.Jobs.Values.ToList();
        var err=jobs.FirstOrDefault(w=>w.State=="fault");
        var remaining=jobs.Where(w=>w.Next>DateTime.Now).Select(w=>w.Next-DateTime.Now).Order().FirstOrDefault();
        string status=err!=null?T("fault"):jobs.Any(w=>w.State=="busy")?T("busy"):Hub.S.Running?T("running"):T("off");
        sidebar.Text="●  "+status;sidebar.Foreground=BrushOf(err==null?"Accent":"Warn");
        summary.Text=Hub.S.Running&&remaining.TotalSeconds>0?T("next")+"  "+remaining.ToString(@"hh\:mm\:ss"):T("enabled")+"   "+Hub.Cameras.Count(c=>c.Enabled)+" / "+Hub.Cameras.Count;
        if(tray!=null){
            TrayIcon(err!=null||jobs.Any(w=>w.State=="busy")?2:Hub.S.Running||jobs.Any(w=>w.Streaming)?1:0);
            string t=Hub.Title+"  •  "+status+"  "+summary.Text;
            if(tray.Text!=t[..Math.Min(120,t.Length)])tray.Text=t[..Math.Min(120,t.Length)];
            trayStatus!.Text=status+"   "+summary.Text;trayPause!.Text=T(Hub.S.Running?"pause":"start");
        }
        refresh?.Invoke();
    }
    async Task<bool> Prepare(){
        if(preparing||exiting||working)return false;
        preparing=true;
        try{
            var root=Hub.Root;
            await Task.Run(()=>Directory.CreateDirectory(root));
            if(exiting||working||Hub.Root!=root)return false;
            if(!Hub.S.Configured){Hub.SetStartup();Hub.S.Configured=true;nextSweep=default;}
            Hub.Save();
            return true;
        }finally{preparing=false;}
    }
    async void Toggle(){
        if(!Hub.S.Running){
            if(!Hub.Cameras.Any(c=>c.Enabled)){Reveal();Navigate(1);MessageBox.Show(this,T("enableOne"),Title);return;}
            if(!await Prepare())return;
        }else engine.Release();
        Hub.S.Running=!Hub.S.Running;Hub.Log(T(Hub.S.Running?"running":"off"));Hub.Save();Update();
    }
    async void Snap(){
        var job=Job;
        if(job!=null && await Prepare() && !job.Cancel.IsCancellationRequested)job.Manual=true;
    }
    ComboBox Picker(Action onChange){
        var combo=Combo(Hub.Cameras.Select(c=>c.Name+(devices.Any(d=>d.Id==c.Id)?"":" · "+T("offline"))),Hub.Cameras.IndexOf(Current!));
        combo.SelectionChanged+=(_,_)=>{if(combo.SelectedIndex>=0){selected=Hub.Cameras[combo.SelectedIndex].Key;onChange();}};
        return combo;
    }
    FrameworkElement Header(string key,FrameworkElement? action=null)=>Row((Text(T(key),28,true),1),(action??new Border(),0));
    FrameworkElement EmptyCameras()=>Stack(24,Header("cameras",Btn(T("refresh"),async ()=>await ResetJobs())),Card(Text(T("none"))));
    FrameworkElement MonitorPage(){
        var pick=Picker(()=>Navigate(0));pick.Width=246;
        var img=new Image{Stretch=Stretch.Uniform};
        var placeholder=Stack(12,IconFor("\uE714"),Text(T("previewHint"),15));placeholder.HorizontalAlignment=HorizontalAlignment.Center;placeholder.VerticalAlignment=VerticalAlignment.Center;
        foreach(TextBlock txt in placeholder.Children){txt.Foreground=Brushes.White;txt.HorizontalAlignment=HorizontalAlignment.Center;}
        ((TextBlock)placeholder.Children[0]).FontSize=40;
        var screen=new Grid{Background=BrushOf("Preview"),MinHeight=200,Height=Math.Clamp((ActualHeight>0?ActualHeight:Height)-462,200,610),ClipToBounds=true};
        screen.Children.Add(img);screen.Children.Add(placeholder);
        var overlay=Text("",12,true);overlay.Foreground=Brushes.White;
        screen.Children.Add(new Border{Child=overlay,VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Left,Background=new SolidColorBrush(Color.FromArgb(176,9,19,24)),Margin=new Thickness(14),Padding=new Thickness(11,5,11,5),CornerRadius=new CornerRadius(6)});
        var start=Btn("",Toggle,true);var live=Btn("",()=>{if(Job!=null){Job.Live=!Job.Live;Update();}});
        var now=Btn(T("snap"),Snap);
        var state=Text("",13,true,"Accent");
        var last=Text("",13,false,"Muted");var detail=Text("",13,false,"Muted");
        var next=Text("",18,true);var resolution=Text("",18,true);var room=Text("",18,true);
        var retry=Btn(T("ix.retry"),()=>Job?.RetryNow());
        var controls=Row((state,1),(retry,0),(live,0),(now,0),(start,0));
        var monitor=Card(Stack(14,screen,controls,detail),15);
        var facts=Row((Card(Field("next",next),15),1),(Card(Field("resolution",resolution),15),1),(Card(Field("daily",room),15),1));
        var path=Text(Hub.Root,13,true);path.TextTrimming=TextTrimming.CharacterEllipsis;path.TextWrapping=TextWrapping.NoWrap;
        var folder=Card(Row((Stack(4,path,last),1),(Btn(T("change"),()=>Navigate(4)),0),(Btn(T("folder"),()=>Hub.Explore(Hub.Root)),0)),15);
        refresh=()=>{
            var w=Job;var c=Current;var s=Hub.S;
            if(ActualHeight>0)screen.Height=Math.Clamp(ActualHeight-462,200,610);
            live.IsEnabled=now.IsEnabled=w!=null;
            img.Source=w?.Last;placeholder.Visibility=img.Source==null?Visibility.Visible:Visibility.Collapsed;
            overlay.Text=w?.Live==true&&w.Streaming?"●  "+T("preview"):w?.ObservedAt>default(DateTime)?w.ObservedAt.ToString("yyyy-MM-dd   HH:mm:ss"):T("monitor");
            state.Text=c==null?T("none"):T(w?.SlowWrite==true?"slowWrite":w?.State??"off");
            retry.Visibility=w!=null&&(w.State=="fault"||w.Health!="")?Visibility.Visible:Visibility.Collapsed;
            if(w?.Health is {Length:>0} issue)state.Text+="  ·  "+T(issue);
            state.Foreground=BrushOf(retry.IsVisible?"Warn":"Accent");
            start.Content=T(s.Running?"pause":"start");live.Content=T(w?.Live==true?"stopLive":"live");
            detail.Text=!string.IsNullOrEmpty(w?.Error)?w.Error:!s.Configured?T(s.Startup?"first":"firstNo"):c==null?"":Interval(c.Seconds)+"    ·    "+T(new[]{"modeAuto","modeOn","modeTemp"}[c.Mode])+"    ·    JPEG "+c.Quality+"%";
            if(c?.Adaptive.Enabled==true && s.Configured && string.IsNullOrEmpty(w?.Error))
                detail.Text=T(c.Adaptive.Continuous?"ix.continuous":"ix.interval")+"  ·  "+Interval(w?.CurrentSeconds??c.Seconds)+"  ·  JPEG "+c.Quality+"%";
            if(c?.Smart.Enabled==true && s.Configured && string.IsNullOrEmpty(w?.Error)){
                detail.Text+="    ·    "+T("sc.name");
                if(w?.LastComparison is {} result)detail.Text+="    ·    "+string.Format(T("sc.change"),result.Score,result.Tiles.Length,result.ActiveTiles);
            }
            detail.Foreground=BrushOf(!string.IsNullOrEmpty(w?.Error)?"Warn":"Muted");
            next.Text=w!=null&&w.Next>DateTime.Now?(w.Next-DateTime.Now).ToString(@"hh\:mm\:ss"): "—";
            resolution.Text=c!=null&&SizeFor(c)!=""?SizeFor(c):T("max");
            room.Text=c!=null&&Average(c)>0?(c.Samples.Count==0?"≈ ":"")+Hub.Size(Daily(c,c.Seconds)):T("sample");
            if(c?.Adaptive.Enabled==true&&Average(c)>0)
                room.Text=Hub.Size(Daily(c,Math.Max(2,c.Adaptive.MaxSeconds)))+" – "+Hub.Size(Daily(c,Math.Max(2,c.Adaptive.MinSeconds)));
            last.Text=Hub.Stats is {} st?$"{st.Count:N0} "+T("photos")+"   ·   "+Hub.Size(st.Bytes)+"   ·   "+Hub.Size(st.Free)+" "+T("free"):T("archive");
        };
        return Scroll(Stack(16,Header("monitor",pick),monitor,facts,folder));
    }
}
