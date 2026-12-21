using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static Viktor.UI;

namespace Viktor;

public sealed class ExportSettings
{
    public int Rate { get; set; } = 30;
    public int Size { get; set; }
    public int Codec { get; set; }
    public int Quality { get; set; } = 1;
    public int Step { get; set; } = 1;
    public int Seconds { get; set; }
    public bool Timestamp { get; set; }
    public bool SmartExport { get; set; }
    public int SmartSensitivity { get; set; }
    public bool ReduceNoise { get; set; } = true;
    public bool IgnoreLighting { get; set; } = true;
    public bool UseCameraRegions { get; set; }
    public int Frequency { get; set; }
    public DateTime NextPeriod { get; set; }
    public string ScheduleRoot { get; set; } = "";

    public int Acceleration {get;set;}
    public bool VariableSpeed {get;set;}
    public EffectOptions Effects {get;set;}=new();
    public WatermarkOptions Watermarks {get;set;}=new();
    public int Preset {get;set;}=6;
    public bool Notify {get;set;}=true;
    internal ExportSettings Snapshot(){
        var copy=(ExportSettings)MemberwiseClone();
        copy.Effects=Effects.Copy();
        copy.Watermarks=Watermarks.Copy();
        return copy;
    }
}

public sealed partial class ExportPage : Grid
{
    static readonly int[] Rates={15,24,25,30,60};
    readonly List<string> keys=new();
    readonly ComboBox source=new(),size,fps,codec,quality,frequency,accel,sensitivity,preset,section;
    readonly DatePicker dayA=new(){SelectedDate=DateTime.Today},dayB=new(){SelectedDate=DateTime.Today};
    readonly TextBox timeA=new(){Text="00:00:00"},timeB=new(){Text="23:59:59"},step=new(),duration=new();
    readonly CheckBox stamp,daily,smart,denoise,lighting,regions,variable,notify;
    readonly TextBlock estimate=Text("",14,true),status=Text("",12,false,"Muted"),gpuStatus=Text("",12,false,"Muted");
    readonly Button batch,make,queueButton,analyze,detect,cancel;
    readonly ProgressBar progress=new(){Minimum=0,Maximum=1,Height=4,Visibility=Visibility.Collapsed};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(420)};
    readonly DispatcherTimer progressTimer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    readonly StudioPreview preview;
    readonly EffectsPanel effects;
    readonly WatermarkPanel watermarks;
    readonly ExportSettings settings;
    readonly ScrollViewer editor=Scroll(new Border());
    readonly Grid stage=new();
    readonly StackPanel queueList=new();
    readonly Border queueView;
    readonly FrameworkElement[] panes;
    int revision;
    bool building=true,applying,disposed,prepared;
    string? lastFolder,cache;
    DateTime holdUntil;
    CancellationTokenSource? reading;
    internal Action<string>? Notify;
    string CameraKey=>source.SelectedIndex>=0&&source.SelectedIndex<keys.Count?keys[source.SelectedIndex]:"";
    string VideoFolder=>Path.Combine(Hub.Root,"Videos");
    static ComboBox Menu(int index,params string[] labels)=>Combo(labels.Select(T),Math.Clamp(index,0,labels.Length-1));
    static FrameworkElement Section(string title,params FrameworkElement[] body)
        =>Card(Stack(12,new FrameworkElement[]{Text(T(title),16,true)}.Concat(body).ToArray()),14);
    public ExportPage()
    {
        var s=settings=Hub.Load<ExportSettings>("export");
        s.Effects??=new();s.Watermarks??=new();
        size=Menu(s.Size,"ex.original","4K UHD","1080p","720p");
        fps=Combo(Rates.Select(x=>x+" fps"),Math.Max(0,Array.IndexOf(Rates,s.Rate)));
        codec=Combo(new[]{"H.264 / AVC","H.265 / HEVC"},s.Codec==1?1:0);
        quality=Menu(s.Quality,"ex.normal","ex.high","ex.ultra");
        frequency=Menu(s.Frequency,"ex.off","ex.day","ex.week","ex.month");
        accel=Menu(s.Acceleration,"ex.adaptive","NVIDIA NVENC","Intel Quick Sync","AMD AMF","CPU");
        preset=Menu(s.Preset,"st.recommended","st.high","st.smooth","st.small","st.social","st.original","custom");
        sensitivity=Menu(s.SmartSensitivity,"ex.adaptive","ex.s1","ex.s2","ex.s3","ex.s4","ex.s5");
        step.Text=s.Step.ToString();duration.Text=s.Seconds.ToString();
        smart=Check("ex.skip",s.SmartExport);denoise=Check("ex.noise",s.ReduceNoise);lighting=Check("ex.light",s.IgnoreLighting);
        regions=Check("ex.regions",s.UseCameraRegions);daily=Check("ex.repeat",false);stamp=Check("ex.stamp",s.Timestamp);
        variable=Check("st.variable",s.VariableSpeed);notify=Check("st.notify",s.Notify);
        preview=new StudioPreview((mode,offset)=>_=PreviewAsync(mode==0?StudioMode.Quick:StudioMode.Detail,offset));
        effects=new EffectsPanel(s.Effects,()=>{Custom();Changed();});
        watermarks=new WatermarkPanel(s.Watermarks,()=>Changed());
        detect=Btn(T("st.detect"),()=>_=PreviewAsync(StudioMode.Detect));
        analyze=Btn(T("ex.analyze"),()=>_=PreviewAsync(StudioMode.Analyze));
        var settingsBlock=Stack(12,
            Section("ex.range",Row((Field("ex.start",dayA),1.35),(Field("ex.timeA",timeA),1)),
                Row((Field("ex.end",dayB),1.35),(Field("ex.timeB",timeB),1)),source,daily),
            Section("ex.movie",Field("st.preset",preset),
                Row((Field("ex.size",size),1),(Field("ex.rate",fps),1)),
                Row((Field("ex.codec",codec),1),(Field("ex.quality",quality),1)),
                Row((Field("st.encoder",accel),1),(detect,0)),gpuStatus,Text(T("st.cpuHint"),12,false,"Muted")));
        detect.VerticalAlignment=VerticalAlignment.Bottom;
        gpuStatus.Visibility=Visibility.Collapsed;
        var speed=Stack(12,Section("st.speed",Row((Field("ex.step",step),1),(Field("ex.seconds",duration),1)),
            variable,Text(T("st.speedHint"),12,false,"Muted")),
            Section("ex.smart",smart,Field("ex.sensitivity",sensitivity),denoise,lighting,regions,
                Text(T("ex.smartHint"),12,false,"Muted"),analyze));
        var schedule=Stack(12,Section("ex.auto",Field("ex.frequency",frequency),Text(T("st.autoHint"),13,false,"Muted"),notify,
            Btn(T("ex.apply"),SaveSchedule,true)),Section("st.batch",Text(T("st.batchHint"),13,false,"Muted"),BatchControls()));
        panes=new FrameworkElement[]{settingsBlock,speed,effects,Stack(10,Card(stamp,14),watermarks),schedule};
        section=Menu(0,"st.video","st.motion","st.effects","st.watermark","st.schedule");
        section.FontWeight=FontWeights.SemiBold;
        section.SelectionChanged+=(_,_)=>ShowPane();
        ShowPane();
        var apply=Btn(T("ex.apply"),SaveSchedule);
        var right=new Grid();
        right.RowDefinitions.Add(new(){Height=GridLength.Auto});right.RowDefinitions.Add(new());
        right.Children.Add(Row((section,1),(apply,0)));
        editor.Margin=new Thickness(0,10,0,0);SetRow(editor,1);right.Children.Add(editor);
        queueButton=Btn(T("st.queue"),ToggleQueue);
        var title=Text(T("ex.title"),27,true);title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
        var header=Row((title,1),(queueButton,0),(Btn(T("ex.open"),OpenFolder),0));
        queueView=Card(Scroll(queueList),12);queueView.Visibility=Visibility.Collapsed;
        stage.Children.Add(preview);stage.Children.Add(queueView);
        var body=Row((stage,1),(right,-390));body.Margin=new Thickness(0,14,0,12);
        body.SizeChanged+=(_,_)=>body.ColumnDefinitions[2].Width=new GridLength(Math.Clamp(body.ActualWidth*.425,350,442));
        make=Btn(T("ex.make"),()=>_=ManualAsync(),true);
        batch=Btn(T("st.batch"),()=>{section.SelectedIndex=4;editor.ScrollToEnd();});
        cancel=Btn(T("ex.cancel"),()=>current?.Cancel());cancel.Visibility=Visibility.Collapsed;
        status.TextTrimming=TextTrimming.CharacterEllipsis;status.TextWrapping=TextWrapping.NoWrap;
        status.MaxHeight=32;
        var reports=Stack(4,estimate,status,progress);
        var footer=Card(Row((reports,1),(cancel,0),(batch,0),(make,0)),13);
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new());RowDefinitions.Add(new(){Height=GridLength.Auto});
        Children.Add(header);SetRow(body,1);Children.Add(body);SetRow(footer,2);Children.Add(footer);
        preset.SelectionChanged+=(_,_)=>ApplyPreset();
        foreach(var box in new[]{size,fps,codec,quality})box.SelectionChanged+=(_,_)=>{Custom();Changed();};
        codec.SelectionChanged+=(_,_)=>gpuStatus.Visibility=Visibility.Collapsed;
        accel.SelectionChanged+=(_,_)=>Changed();source.SelectionChanged+=(_,_)=>Changed(true);
        sensitivity.SelectionChanged+=(_,_)=>Changed();
        foreach(var d in new[]{dayA,dayB})d.SelectedDateChanged+=(_,_)=>Changed(true);
        foreach(var t in new[]{timeA,timeB})t.TextChanged+=(_,_)=>Changed(true);
        foreach(var t in new[]{step,duration})t.TextChanged+=(_,_)=>Changed();
        foreach(var box in new[]{smart,variable,daily,denoise,lighting,regions,stamp}){
            box.Checked+=(_,_)=>Changed(box==daily);
            box.Unchecked+=(_,_)=>Changed(box==daily);
        }
        timer.Tick+=async(_,_)=>{timer.Stop();await EstimateAsync();};
        Loaded+=(_,_)=>{Refresh();UpdateQueue();};
        Unloaded+=(_,_)=>{timer.Stop();reading?.Cancel();revision++;SuspendPreview();};
        progressTimer.Tick+=(_,_)=>UpdateQueue();
        building=false;Refresh();
    }
    void ShowPane()
    {
        if(section.SelectedIndex<0)return;
        editor.Content=panes[section.SelectedIndex];editor.ScrollToTop();
    }
    void Custom(){if(!applying&&!building)preset.SelectedIndex=6;}
    void ApplyPreset()
    {
        int index=preset.SelectedIndex;
        if(building||applying||index<0||index>=6)return;
        applying=true;
        try{
            size.SelectedIndex=index switch{1=>1,5=>0,_=>2};
            fps.SelectedIndex=index==2?4:3;
            codec.SelectedIndex=index==3?1:0;
            quality.SelectedIndex=index switch{3=>0,1 or 5=>2,_=>1};
            effects.SetAspect(index==4?2:0);
        }finally{applying=false;}
        Changed();
    }
    public void Refresh()
    {
        string prior=CameraKey;
        bool was=building;building=true;
        keys.Clear();keys.Add("");source.Items.Clear();source.Items.Add(T("ex.all"));
        foreach(var camera in Hub.Cameras){
            keys.Add(camera.Key);
            source.Items.Add(camera.Name+(Hub.Cameras.Count(c=>c.Name==camera.Name)>1?" · "+camera.Key[..Math.Min(6,camera.Key.Length)]:""));
        }
        SelectCamera(prior);building=was;
        if(!prepared||countedRoot!=Hub.Root||countedRange?.Camera!=CameraKey)Changed(true);
        else if(cache==null && IsLoaded){photoCount=null;timer.Stop();timer.Start();}
    }
    void SelectCamera(string key){
        if(!keys.Contains(key)){keys.Add(key);source.Items.Add(key);}
        source.SelectedIndex=keys.IndexOf(key);
    }
    public void Choose(DateTime from,DateTime to,string cameraKey)
    {
        dayA.SelectedDate=from.Date;dayB.SelectedDate=to.Date;
        timeA.Text=from.ToString("HH:mm:ss",CultureInfo.InvariantCulture);timeB.Text=to.ToString("HH:mm:ss",CultureInfo.InvariantCulture);
        daily.IsChecked=false;SelectCamera(cameraKey);section.SelectedIndex=0;
        if(queueView.IsVisible)ToggleQueue();
        Changed(true);
    }
    void OpenFolder(){
        string folder=lastFolder??VideoFolder;
        _=Open();
        async Task Open(){try{await Task.Run(()=>Hub.Explore(folder));}catch(Exception e){Report(e);}}
    }
    PhotoRange GetRange()
    {
        static TimeSpan Parse(string txt,bool end){
            var input=txt.Trim();
            if(!TimeSpan.TryParseExact(input,new[]{@"h\:mm",@"hh\:mm",@"h\:mm\:ss",@"hh\:mm\:ss"},CultureInfo.InvariantCulture,out var result)||result.TotalHours>=24)
                throw new FormatException(T("ex.badDate"));
            if(end)result+=TimeSpan.FromSeconds(input.Count(c=>c==':')==1?60:1)-TimeSpan.FromTicks(1);
            return result;
        }
        if(dayA.SelectedDate is not DateTime a||dayB.SelectedDate is not DateTime b)throw new FormatException(T("ex.badDate"));
        var from=a.Date+Parse(timeA.Text,false);var to=b.Date+Parse(timeB.Text,true);
        bool each=daily.IsChecked==true;
        if(from>to||each&&from.TimeOfDay>to.TimeOfDay)throw new FormatException(T("ex.badDate"));
        return new(from,to,CameraKey,each);
    }
    ExportSettings ReadOptions()
    {
        int nth=1;
        if(!int.TryParse(duration.Text,out int sec)||sec<0||sec>86400||
           sec==0&&(!int.TryParse(step.Text,out nth)||nth<1||nth>1000000))throw new FormatException(T("ex.badNumber"));
        return new(){
            Rate=Rates[fps.SelectedIndex],Size=size.SelectedIndex,Codec=codec.SelectedIndex,
            Quality=quality.SelectedIndex,Step=nth,Seconds=sec,Timestamp=stamp.IsChecked==true,
            SmartExport=smart.IsChecked==true,SmartSensitivity=sensitivity.SelectedIndex,
            ReduceNoise=denoise.IsChecked==true,IgnoreLighting=lighting.IsChecked==true,UseCameraRegions=regions.IsChecked==true,
            VariableSpeed=variable.IsChecked==true,Acceleration=accel.SelectedIndex,Preset=preset.SelectedIndex,
            Effects=settings.Effects,Watermarks=settings.Watermarks,Notify=notify.IsChecked==true
        };
    }
    void SaveSchedule()
    {
        try{
            var previous=Hub.Load<ExportSettings>("export");var s=ReadOptions();
            s.Frequency=frequency.SelectedIndex;s.ScheduleRoot=Hub.Root;
            s.NextPeriod=previous.Frequency==s.Frequency&&previous.ScheduleRoot==Hub.Root&&previous.NextPeriod!=default?
                previous.NextPeriod:Current(s.Frequency,DateTime.Today);
            Hub.Save("export",s);
            holdUntil=DateTime.MinValue;
            Status(T("ex.applied"));
        }catch(Exception e){Report(e);}
    }
    void Changed(bool range=false){
        if(building||applying||disposed)return;
        revision++;timer.Stop();reading?.Cancel();
        if(range){prepared=false;ClearCache();}
        else if(prepared)preview.MarkStale();
        step.IsEnabled=!int.TryParse(duration.Text,out int seconds)||seconds==0;
        sensitivity.IsEnabled=denoise.IsEnabled=lighting.IsEnabled=regions.IsEnabled=smart.IsChecked==true;
        if(IsLoaded)timer.Start();
    }
    int? photoCount;
    PhotoRange? countedRange;
    string? countedRoot;
    static string Estimate(ExportSettings s,int w,int h,int frames)
    {
        double bytes=w*(double)h*frames*(s.Quality switch{0=>.045,1=>.09,_=>.17})*(s.Codec==1?.7:1)/8;
        return "  ·  ≈ "+Hub.Size((long)Math.Max(1024,bytes));
    }
    async Task EstimateAsync()
    {
        int id=revision;
        using var operation=new CancellationTokenSource();reading?.Cancel();reading=operation;
        try{
            var range=GetRange();var s=ReadOptions();string root=Hub.Root;
            if(photoCount==null||!prepared||range!=countedRange||root!=countedRoot){
                var token=operation.Token;
                var data=await Task.Run(()=>{
                    int n=0;string? first=null;
                    foreach(var shot in range.Read(root,token)){first??=shot.Path;n++;}
                    return (n,first);
                },token);
                if(id!=revision||token.IsCancellationRequested)return;
                countedRoot=root;countedRange=range;photoCount=data.n;
                if(!prepared&&data.first!=null){preview.Cover(data.first);prepared=true;}
            }
            int n0=photoCount.Value;
            if(n0==0){estimate.Text=T("ex.empty");return;}
            int frames=s.Seconds==0?(n0-1)/s.Step+1:s.Seconds*s.Rate;
            var cam=Hub.Cameras.FirstOrDefault(c=>range.Camera==""||c.Key==range.Camera);
            var wh=(cam?.Actual is {Length:>0} res?res:cam?.Resolution??"").Split('x');
            if(wh.Length!=2||!int.TryParse(wh[0],out int w)||!int.TryParse(wh[1],out int h)){w=1920;h=1080;}
            var dims=new VideoEffects(s.Effects).Dimensions(w,h,s.Size);
            estimate.Text=s.VariableSpeed||s.SmartExport?string.Format(T("ex.before"),n0):
                string.Format(T("ex.estimate"),n0,frames,(double)frames/s.Rate)+Estimate(s,dims.W,dims.H,frames);
        }catch(OperationCanceledException){}catch(Exception e){if(id==revision)estimate.Text=e.Message;}
        finally{if(reading==operation)reading=null;}
    }
    void ShowResult(StudioResult result,ExportSettings s){
        estimate.Text=string.Format(T("ex.summary"),result.Source,result.Kept,result.Source-result.Kept,
            1d-(double)result.Kept/result.Source,result.Frames,(double)result.Frames/s.Rate)
            +Estimate(s,result.Width,result.Height,result.Frames);
    }
    void Status(string text){status.Text=text;status.ToolTip=text;}
    void Report(Exception e){Status(T("ex.fail")+"  "+e.Message);Hub.Log("MP4 • "+e.Message);}
}
