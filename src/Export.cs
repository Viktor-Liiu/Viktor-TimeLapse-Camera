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
}

internal static class Movie
{
    // Filter before frame stepping or retiming. Input order is the archive's
    // chronological order, even when several cameras alternate in one movie.
    public static List<Shot> Filter(List<Shot> photos, ExportSettings settings,
        IReadOnlyList<CameraConfig> cameras, IProgress<int>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!settings.SmartExport || photos.Count == 0) return photos;
        var detectors = new Dictionary<string,SmartDetector>(StringComparer.Ordinal);
        var kept = new List<Shot>();
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < photos.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var shot = photos[i];
            bool first = !detectors.TryGetValue(shot.CameraKey, out var detector);
            if (first)
            {
                // Reuse only the region geometry. Capture thresholds, calibration
                // and forced saves are independent of video selection.
                var options = new SmartOptions {
                    Enabled = true, Sensitivity = Math.Clamp(settings.SmartSensitivity, 0, 5),
                    Denoise = settings.ReduceNoise, IgnoreLighting = settings.IgnoreLighting,
                    Local = true, ForceMinutes = 0
                };
                if (settings.UseCameraRegions &&
                    cameras.FirstOrDefault(c => c.Key == shot.CameraKey)?.Smart?.Regions is { Count: > 0 } areas)
                {
                    options.Regions = areas.ToList();
                    if (!SmartDetector.HasArea(options.Regions))
                        throw new InvalidOperationException(T("ex.noArea"));
                }
                detector = new SmartDetector(options);
                detectors.Add(shot.CameraKey,detector);
            }
            using (var file = File.OpenRead(shot.Path))
            {
                var sample = new BitmapImage();
                sample.BeginInit();
                sample.CacheOption = BitmapCacheOption.OnLoad;
                sample.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                sample.DecodePixelWidth = 384;
                sample.StreamSource = file;
                sample.EndInit();
                sample.Freeze();
                token.ThrowIfCancellationRequested();
                var result = detector!.Compare(sample);
                if (result.ActiveTiles == 0) throw new InvalidOperationException(T("ex.noArea"));
                if (first || result.Changed)
                {
                    kept.Add(shot);
                    detector.Accept();
                }
            }
            if (i == 0 || i == photos.Count-1 || timer.ElapsedMilliseconds >= 140)
            {
                progress?.Report(i+1);
                timer.Restart();
            }
        }
        token.ThrowIfCancellationRequested();
        return kept;
    }

    public static int Count(ExportSettings s, int available)
        => available == 0 ? 0 : s.Seconds == 0 ? (available - 1) / s.Step + 1 : checked(s.Seconds * s.Rate);

    // Keep both endpoints when fitting a duration. Sampling is uniform in photo order,
    // so an overnight gap doesn't turn into a long hold on the last daylight photo.
    static int Index(ExportSettings s, int available, int count, int frame)
        => s.Seconds == 0 ? frame * s.Step : count < 2 ? 0 :
           (int)Math.Round((double)frame * (available - 1) / (count - 1));

    static (int w, int h) Dimensions(int size, string first)
    {
        using var file = File.OpenRead(first);
        var bitmap = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var (w,h) = (bitmap.PixelWidth, bitmap.PixelHeight);
        if (size == 0) return ((w + 1) & ~1, (h + 1) & ~1);
        var (wide,tall) = size switch { 1 => (3840,2160), 2 => (1920,1080), _ => (1280,720) };
        return w >= h ? (wide,tall) : (tall,wide);
    }

    // Each ASS cue changes halfway between two frame timestamps. This keeps the
    // correct source clock even at 60 fps, despite ASS's 10 ms time granularity.
    static void WriteClock(string file, ExportSettings s, IList<Shot> shots, int count, int w, int h, CancellationToken token)
    {
        using var writer = new StreamWriter(file, false, new UTF8Encoding(false));
        int font = Math.Max(10, Math.Min(w / 14, h / 22));
        writer.WriteLine($"[Script Info]\nScriptType: v4.00+\nPlayResX: {w}\nPlayResY: {h}\nScaledBorderAndShadow: yes\n");
        writer.WriteLine("[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        writer.WriteLine($"Style: Clock,Segoe UI,{font},&H00FFFFFF,&H00FFFFFF,&H59000000,&H80000000,0,0,0,0,100,100,0,0,3,{Math.Max(1,font/7)},0,3,{font},{font},{font},1\n");
        writer.WriteLine("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        string Cue(int i)
        {
            long cs = i == 0 ? 0 : ((2L * i - 1) * 50 + s.Rate / 2) / s.Rate;
            return FormattableString.Invariant($"{cs/360000}:{cs/6000%60:00}:{cs/100%60:00}.{cs%100:00}");
        }
        int start = 0;
        while (start < count)
        {
            token.ThrowIfCancellationRequested();
            int index = Index(s, shots.Count, count, start);
            int end = start + 1;
            while (end < count && Index(s,shots.Count,count,end) == index) end++;
            string stamp = shots[index].Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            writer.WriteLine($"Dialogue: 0,{Cue(start)},{Cue(end)},Clock,,0,0,0,,{stamp}");
            start = end;
        }
    }

    public static async Task EncodeAsync(IList<Shot> shots, ExportSettings s, string destination, bool overwrite,
                                         IProgress<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = Count(s, shots.Count);
        if (count == 0) throw new InvalidOperationException(T("ex.empty"));
        var (w,h) = Dimensions(s.Size, shots[0].Path);
        string encoder = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (!File.Exists(encoder)) throw new FileNotFoundException(encoder);
        string target = Path.GetFullPath(destination);
        string folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        string tmp = Path.Combine(folder, $".{Guid.NewGuid():N}.part.mp4");
        var scratch = Directory.CreateTempSubdirectory("Viktor-");
        try
        {
            if (s.Timestamp) WriteClock(Path.Combine(scratch.FullName, "clock.ass"), s, shots, count, w, h, token);
            string vf = $"scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p";
            if (s.Timestamp) vf += ",ass=clock.ass";
            var info = new ProcessStartInfo(encoder)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true,
                CreateNoWindow = true, WorkingDirectory = scratch.FullName, StandardErrorEncoding = Encoding.UTF8
            };
            int crf = (s.Quality switch { 0 => 24, 1 => 19, _ => 15 }) + (s.Codec == 1 ? 3 : 0);
            string fps = s.Rate.ToString(CultureInfo.InvariantCulture);
            foreach (string part in new[]{ "-hide_banner","-loglevel","error","-xerror","-n",
                "-f","image2pipe","-framerate",fps,"-c:v","mjpeg","-threads","2","-i","pipe:0",
                "-an","-vf",vf,"-c:v",s.Codec == 1 ? "libx265" : "libx264",
                "-threads","4","-preset","veryfast","-crf",crf.ToString(CultureInfo.InvariantCulture),
                "-pix_fmt","yuv420p","-movflags","+faststart" }) info.ArgumentList.Add(part);
            if (s.Codec == 1)
                foreach (var part in new[]{"-tag:v","hvc1","-x265-params","log-level=error:pools=4"}) info.ArgumentList.Add(part);
            info.ArgumentList.Add(tmp);
            using var process = Process.Start(info) ?? throw new IOException(encoder);
            void Kill() { try { if (!process.HasExited) process.Kill(true); } catch { } }
            using var registration = token.Register(Kill);
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                var clock = Stopwatch.StartNew();
                int prior = -1;
                // Reuse the JPEG buffer across frames to avoid allocating a new
                // multi-megabyte array for every photo in a long recording.
                byte[] buffer = Array.Empty<byte>();
                int used = 0;
                try
                {
                    await using var input = process.StandardInput.BaseStream;
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        int index = Index(s, shots.Count, count, i);
                        if (prior != index)
                        {
                            using var photo = File.OpenRead(shots[index].Path);
                            used = checked((int)photo.Length);
                            if (buffer.Length < used) buffer = new byte[checked(used + used / 4)];
                            photo.ReadExactly(buffer.AsSpan(0, used));
                            if (used < 4 || buffer[0] != 0xff || buffer[1] != 0xd8)
                                throw new InvalidDataException(shots[index].Path);
                            prior = index;
                        }
                        await input.WriteAsync(buffer.AsMemory(0,used), token);
                        if (clock.ElapsedMilliseconds > 180)
                        {
                            progress.Report((i+1) * 0.99 / count);
                            clock.Restart();
                        }
                    }
                }
                catch (IOException) when (process.HasExited && !token.IsCancellationRequested)
                { throw new InvalidOperationException((await errors).Trim()); }
                await process.WaitForExitAsync(token);
                string error = (await errors).Trim();
                if (process.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length < 128)
                    throw new InvalidOperationException(string.IsNullOrEmpty(error) ? $"FFmpeg ({process.ExitCode})" : error);
                token.ThrowIfCancellationRequested();
                File.Move(tmp, target, overwrite);
                progress.Report(1);
            }
            catch
            {
                Kill();
                await process.WaitForExitAsync();
                token.ThrowIfCancellationRequested();
                throw;
            }
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
            try { scratch.Delete(true); } catch { }
        }
    }
}
public sealed class ExportPage : Grid
{
    static CancellationTokenSource? running;
    static TaskCompletionSource? idle;
    public static void CancelAll() => running?.Cancel();
    public static Task WaitForIdleAsync() => idle?.Task ?? Task.CompletedTask;

    static readonly int[] Rates = { 15, 24, 25, 30, 60 };
    readonly ComboBox source = new(), size = new(), fps = new(), codec = new(), quality = new(), frequency = new();
    readonly DatePicker dayA = new() { SelectedDate = DateTime.Today }, dayB = new() { SelectedDate = DateTime.Today };
    readonly TextBox timeA = new() { Text = "00:00:00" }, timeB = new() { Text = "23:59:59" }, step = new(), duration = new();
    readonly CheckBox stamp = new(), daily = new(), smart = new(), denoise = new(), lighting = new(), regions = new();
    readonly ComboBox sensitivity = new();
    readonly TextBlock estimate = Text("",14,true), status = Text("",13,false,"Muted");
    readonly StackPanel editor = new();
    readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, Height = 4, Visibility = Visibility.Collapsed };
    readonly Button make, cancel, analyze;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(330) };
    readonly List<string> keys = new();
    private int revision;
    private int phase;
    private (int Source, int Kept)? analysis;
    private DateTime holdUntil;
    private string? lastFolder;
    private string VideoFolder => Path.Combine(Hub.Root, "Videos");
    private string CameraKey => source.SelectedIndex >= 0 && source.SelectedIndex < keys.Count ? keys[source.SelectedIndex] : "";

    static StackPanel Field(string key, Control c)
    {
        var stack = new StackPanel { Margin = new Thickness(0,0,12,12) };
        var caption = Text(T(key),13,false,"Muted");
        caption.Margin = new Thickness(0,0,0,5);
        stack.Children.Add(caption);
        c.MinHeight = 34;
        c.HorizontalAlignment = HorizontalAlignment.Stretch;
        c.VerticalContentAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(c,T(key));
        stack.Children.Add(c);
        return stack;
    }

    static Grid Row(params (double weight,UIElement item)[] items)
    {
        var row = new Grid { Margin = new Thickness(0,0,-12,0) };
        foreach (var (weight,item) in items)
        {
            SetColumn(item,row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            row.Children.Add(item);
        }
        return row;
    }
    static DockPanel Line(UIElement left,UIElement right)
    {
        var line = new DockPanel();
        DockPanel.SetDock(right,Dock.Right);
        line.Children.Add(right);
        line.Children.Add(left);
        return line;
    }
    static StackPanel Section(string title,params UIElement[] elements)
    {
        var stack = new StackPanel();
        var t = Text(T(title),17,true);
        t.Margin = new Thickness(0,0,0,14);
        stack.Children.Add(t);
        foreach (var e in elements) stack.Children.Add(e);
        return stack;
    }

    public ExportPage()
    {
        var s = Hub.Load<ExportSettings>("export");
        void Setup(ComboBox c, int idx, params string[] labels)
        {
            foreach (var label in labels) c.Items.Add(label);
            c.SelectedIndex = Math.Clamp(idx,0,labels.Length-1);
        }
        Setup(size,s.Size,T("ex.original"),"4K UHD","1080p","720p");
        Setup(fps,Array.IndexOf(Rates,s.Rate),Rates.Select(x=>x+" fps").ToArray());
        Setup(codec,s.Codec,"H.264 / AVC","H.265 / HEVC");
        Setup(quality,s.Quality,T("ex.normal"),T("ex.high"),T("ex.ultra"));
        Setup(frequency,s.Frequency,T("ex.off"),T("ex.day"),T("ex.week"),T("ex.month"));
        Setup(sensitivity,s.SmartSensitivity,T("ex.adaptive"),T("ex.s1"),T("ex.s2"),T("ex.s3"),T("ex.s4"),T("ex.s5"));
        smart.Content = Text(T("ex.skip"),14,true);
        smart.IsChecked = s.SmartExport;
        denoise.Content = Text(T("ex.noise"),13);
        denoise.IsChecked = s.ReduceNoise;
        lighting.Content = Text(T("ex.light"),13);
        lighting.IsChecked = s.IgnoreLighting;
        regions.Content = Text(T("ex.regions"),13);
        regions.IsChecked = s.UseCameraRegions;
        step.Text = s.Step.ToString();
        duration.Text = s.Seconds.ToString();
        stamp.Content = Text(T("ex.stamp"),13);
        stamp.IsChecked = s.Timestamp;
        daily.Content = Text(T("ex.repeat"),13);
        daily.VerticalAlignment = stamp.VerticalAlignment = VerticalAlignment.Center;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = Line(Text(T("ex.title"),28,true),Btn(T("ex.open"),OpenFolder));
        header.Margin = new Thickness(0,0,0,18);
        Children.Add(header);

        var range = Section("ex.range",
            Row((1.5,Field("ex.start",dayA)),(1,Field("ex.timeA",timeA)),(1.5,Field("ex.end",dayB)),(1,Field("ex.timeB",timeB))),
            Row((1.5,Field("ex.camera",source)),(2,daily)));
        analyze = Btn(T("ex.analyze"),async ()=>await AnalyzeAsync());
        analyze.Margin = new Thickness(12,0,0,0);
        var smartHead = Line(Line(Text(T("ex.smart"),17,true),smart),analyze);
        var toggles = UI.Row((denoise,1),(lighting,1.2),(regions,1.35));
        var choices = UI.Row((UI.Field("ex.sensitivity",sensitivity),1),(toggles,3.3));
        var details = Stack(9, choices, Text(T("ex.smartHint"),12,false,"Muted"));
        var selection = Stack(10, smartHead,details);
        void OptionsChanged()
        {
            details.Visibility = analyze.Visibility = smart.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            QueueEstimate();
        }
        smart.Checked += (_,_)=>OptionsChanged();
        smart.Unchecked += (_,_)=>OptionsChanged();
        OptionsChanged();
        var movie = Section("ex.movie",
            Row((1,Field("ex.size",size)),(1,Field("ex.rate",fps)),(1,Field("ex.codec",codec)),(1,Field("ex.quality",quality))),
            Row((1,Field("ex.step",step)),(1.35,Field("ex.seconds",duration)),(1.6,stamp)));
        var hint = Text(T("ex.hint"),12,false,"Muted");
        movie.Children.Add(hint);
        var save = Btn(T("ex.apply"),SaveSchedule);
        save.VerticalAlignment = VerticalAlignment.Center;
        save.Margin = new Thickness(14,0,0,0);
        var intro = Text(T("ex.autoInfo"),13,false,"Muted");
        intro.VerticalAlignment = VerticalAlignment.Center;
        var auto = Section("ex.auto",Line(Row((1,Field("ex.frequency",frequency)),(2,intro)),save));
        foreach (var section in new[]{range,selection,movie,auto})
        {
            var card = Card(section,16);
            card.Margin = new Thickness(0,0,0,12);
            editor.Children.Add(card);
        }
        var scroll = new ScrollViewer { Content=editor, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        SetRow(scroll,1);
        Children.Add(scroll);
        make = Btn(T("ex.make"),async ()=>await ManualAsync(),true);
        cancel = Btn(T("ex.cancel"),CancelAll);
        cancel.Visibility = Visibility.Collapsed;
        var actions = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(make);
        actions.Children.Add(cancel);
        var reports = new StackPanel { Margin = new Thickness(0,0,14,0), VerticalAlignment = VerticalAlignment.Center };
        reports.Children.Add(estimate);
        status.Margin = new Thickness(0,4,0,0);
        reports.Children.Add(status);
        progress.Margin = new Thickness(0,6,0,0);
        reports.Children.Add(progress);
        var footer = Card(Line(reports,actions),15);
        SetRow(footer,2);
        Children.Add(footer);
        foreach (var c in new[]{source,sensitivity}) c.SelectionChanged += (_,_)=>QueueEstimate();
        fps.SelectionChanged += (_,_)=>QueueEstimate(false);
        foreach (var d in new[]{dayA,dayB}) d.SelectedDateChanged += (_,_)=>QueueEstimate();
        foreach (var t in new[]{timeA,timeB}) t.TextChanged += (_,_)=>QueueEstimate();
        foreach (var t in new[]{step,duration}) t.TextChanged += (_,_)=>QueueEstimate(false);
        foreach (var box in new[]{daily,denoise,lighting,regions})
        {
            box.Checked += (_,_)=>QueueEstimate();
            box.Unchecked += (_,_)=>QueueEstimate();
        }
        timer.Tick += async (_,_)=> { timer.Stop(); await EstimateAsync(); };
        Loaded += (_,_)=>Refresh();
        Unloaded += (_,_)=> { timer.Stop(); revision++; };
        Refresh();
    }
    public void Refresh()
    {
        string prior = CameraKey;
        keys.Clear();
        keys.Add("");
        source.Items.Clear();
        source.Items.Add(T("ex.all"));
        foreach (var cam in Hub.Cameras)
        {
            keys.Add(cam.Key);
            source.Items.Add(cam.Name + (Hub.Cameras.Count(x=>x.Name==cam.Name)>1 ? " · "+cam.Key[..Math.Min(6,cam.Key.Length)] : ""));
        }
        SelectCamera(prior);
        SetBusy(Hub.VideoBusy);
        if (Hub.VideoBusy) _ = RestoreControlsAsync();
        QueueEstimate();
    }
    async Task RestoreControlsAsync()
    {
        await WaitForIdleAsync();
        SetBusy(Hub.VideoBusy);
        QueueEstimate(false);
    }
    void SelectCamera(string key)
    {
        if (!keys.Contains(key)) { keys.Add(key); source.Items.Add(key); }
        source.SelectedIndex = keys.IndexOf(key);
    }
    public void Choose(DateTime from,DateTime to,string cameraKey)
    {
        dayA.SelectedDate = from.Date;
        dayB.SelectedDate = to.Date;
        timeA.Text = from.ToString("HH:mm:ss",CultureInfo.InvariantCulture);
        timeB.Text = to.ToString("HH:mm:ss",CultureInfo.InvariantCulture);
        daily.IsChecked = false;
        SelectCamera(cameraKey);
        status.Text = "";
        QueueEstimate();
    }
    void OpenFolder()
    {
        try { Hub.Explore(lastFolder ?? VideoFolder); }
        catch (Exception e) { Report(e); }
    }

    readonly record struct Range(DateTime From, DateTime To, string Camera, bool Daily)
    {
        public List<Shot> Read()
        {
            var items = Hub.Photos(From,To,Camera);
            if (Daily)
            {
                var a=From.TimeOfDay; var b=To.TimeOfDay;
                items.RemoveAll(x=>x.Time.TimeOfDay < a || x.Time.TimeOfDay > b);
            }
            return items;
        }
    }
    Range GetRange()
    {
        static TimeSpan Parse(string txt,bool end)
        {
            var input=txt.Trim();
            if (!TimeSpan.TryParseExact(input,new[]{@"h\:mm",@"hh\:mm",@"h\:mm\:ss",@"hh\:mm\:ss"},CultureInfo.InvariantCulture,out var result) || result.TotalHours>=24)
                throw new FormatException(T("ex.badDate"));
            if (end) result += TimeSpan.FromSeconds(input.Count(c=>c==':')==1?60:1)-TimeSpan.FromTicks(1);
            return result;
        }
        if (dayA.SelectedDate is not DateTime a || dayB.SelectedDate is not DateTime b) throw new FormatException(T("ex.badDate"));
        var from = a.Date + Parse(timeA.Text,false);
        var to = b.Date + Parse(timeB.Text,true);
        bool each = daily.IsChecked == true;
        if (from>to || each && from.TimeOfDay>to.TimeOfDay) throw new FormatException(T("ex.badDate"));
        return new Range(from,to,CameraKey,each);
    }
    ExportSettings ReadOptions()
    {
        int nth = 1;
        if (!int.TryParse(duration.Text,out int sec) || sec<0 || sec>86400 ||
            sec==0 && (!int.TryParse(step.Text,out nth) || nth<1 || nth>1000000))
            throw new FormatException(T("ex.badNumber"));
        return new ExportSettings
        {
            Rate=Rates[fps.SelectedIndex], Size=size.SelectedIndex, Codec=codec.SelectedIndex,
            Quality=quality.SelectedIndex, Step=nth, Seconds=sec, Timestamp=stamp.IsChecked==true,
            SmartExport=smart.IsChecked==true, SmartSensitivity=sensitivity.SelectedIndex,
            ReduceNoise=denoise.IsChecked==true, IgnoreLighting=lighting.IsChecked==true, UseCameraRegions=regions.IsChecked==true
        };
    }
    void QueueEstimate(bool invalidate=true)
    {
        if (invalidate)
        {
            analysis = null;
            if (status.Text==T("ex.inspected")) status.Text="";
        }
        revision++;
        timer.Stop();
        step.IsEnabled = !int.TryParse(duration.Text,out int seconds) || seconds == 0;
        if (IsLoaded && !Hub.VideoBusy) timer.Start();
    }
    async Task EstimateAsync()
    {
        int id = revision;
        try
        {
            var r = GetRange();
            var s = ReadOptions();
            if (s.SmartExport && analysis is { } summary)
            {
                ShowSummary(summary.Source,summary.Kept,s);
                return;
            }
            int n = await Task.Run(()=>r.Read().Count);
            if (id != revision) return;
            int count = Movie.Count(s,n);
            estimate.Text = n==0 ? T("ex.empty") : s.SmartExport ? string.Format(T("ex.before"),n) :
                string.Format(T("ex.estimate"),n,count,(double)count/s.Rate);
        }
        catch(Exception e) { if (id==revision) estimate.Text=e.Message; }
    }

    void Report(Exception e)
    {
        string message = e.Message.Length>380 ? e.Message[..380]+"…" : e.Message;
        status.Text = T("ex.fail")+"  "+message;
        Hub.Log("MP4 • "+e.Message);
    }
    static string Summary(int sourceCount,int keptCount,ExportSettings s)
    {
        int frames = Movie.Count(s,keptCount);
        return string.Format(T("ex.summary"),sourceCount,keptCount,sourceCount-keptCount,
            1.0-(double)keptCount/sourceCount,frames,(double)frames/s.Rate);
    }
    void ShowSummary(int sourceCount,int keptCount,ExportSettings s)
    {
        analysis = (sourceCount,keptCount);
        estimate.Text = Summary(sourceCount,keptCount,s);
    }
    async Task<List<Shot>> SelectAsync(List<Shot> photos,ExportSettings s,CancellationToken token,bool preview,bool scheduled)
    {
        if (!s.SmartExport || photos.Count==0) return photos;
        int current = ++phase;
        // Snapshot only the per-camera regions on the dispatcher. Capture can
        // continue in the background and may update other camera information.
        var cameras = s.UseCameraRegions ?
            Hub.Cameras.Select(c=>new CameraConfig { Key=c.Key, Smart=c.Smart?.Copy() ?? new SmartOptions() }).ToArray()
            : Array.Empty<CameraConfig>();
        progress.Value=0;
        status.Text=string.Format(T("ex.scanning"),0,photos.Count);
        var p = new Progress<int>(n=>
        {
            if (phase != current || running?.Token != token) return;
            progress.Value=(preview ? 1.0 : 0.5)*n/photos.Count;
            status.Text=string.Format(T("ex.scanning"),n,photos.Count);
        });
        var selected = await Task.Run(()=>Movie.Filter(photos,s,cameras,p,token),token);
        token.ThrowIfCancellationRequested();
        phase++;
        if (scheduled) estimate.Text=Summary(photos.Count,selected.Count,s);
        else ShowSummary(photos.Count,selected.Count,s);
        return selected;
    }
    async Task AnalyzeAsync()
    {
        try
        {
            var r=GetRange();
            var s=ReadOptions();
            if (!s.SmartExport) return;
            await RunAsync(async token=>
            {
                analysis=null;
                var photos=await Task.Run(r.Read,token);
                token.ThrowIfCancellationRequested();
                if (photos.Count==0) { estimate.Text=T("ex.empty"); status.Text=""; return; }
                await SelectAsync(photos,s,token,true,false);
                status.Text=T("ex.inspected");
            },true);
        }
        catch(Exception e) { Report(e); }
    }
    void SetBusy(bool busy)
    {
        editor.IsEnabled = !busy;
        progress.Visibility = cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        make.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
    }
    async Task RunAsync(Func<CancellationToken,Task> job,bool analyzing=false,bool scheduled=false)
    {
        if (Hub.VideoBusy) return;
        Hub.VideoBusy = true;
        using var token = running = new CancellationTokenSource();
        var current = idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            SetBusy(true);
            cancel.Content=T(analyzing?"ex.stopAnalysis":"ex.cancel");
            revision++;
            timer.Stop();
            progress.Value = 0;
            status.Text = T("ex.preparing");
            await job(token.Token);
        }
        catch (OperationCanceledException) { status.Text=T(analyzing?"ex.stopped":"ex.canceled"); if (scheduled) holdUntil=DateTime.Now.AddHours(1); }
        catch (Exception e) { Report(e); if (scheduled) holdUntil=DateTime.Now.AddMinutes(15); }
        finally
        {
            Hub.VideoBusy = false;
            running = null;
            current.TrySetResult();
            SetBusy(false);
            QueueEstimate(false);
        }
    }
    async Task RenderAsync(List<Shot> photos, ExportSettings s, string path, bool replace, CancellationToken token, bool scheduled=false)
    {
        var selected = await SelectAsync(photos,s,token,false,scheduled);
        int current = ++phase;
        progress.Value=s.SmartExport ? 0.5 : 0;
        status.Text=T("ex.working");
        var p = new Progress<double>(v=>
        {
            if (current!=phase || running?.Token != token) return;
            progress.Value=s.SmartExport ? 0.5+0.5*v : v;
            status.Text=T("ex.working")+$"  {v:P0}";
        });
        await Task.Run(()=>Movie.EncodeAsync(selected,s,path,replace,p,token),token);
        phase++;
        lastFolder = Path.GetDirectoryName(path);
        string details=s.SmartExport ? "  ·  "+Summary(photos.Count,selected.Count,s) : "";
        Hub.Log("MP4 • "+path+details);
        status.Text = T("ex.saved")+"  "+Path.GetFileName(path)+(scheduled?details:"");
    }
    async Task ManualAsync()
    {
        try
        {
            var r = GetRange();
            var s = ReadOptions();
            Directory.CreateDirectory(VideoFolder);
            var save = new SaveFileDialog
            {
                InitialDirectory = VideoFolder, Filter="MP4 (*.mp4)|*.mp4", DefaultExt=".mp4",
                FileName=$"TimeLapse_{r.From:yyyy-MM-dd}_{r.To:yyyy-MM-dd}_{DateTime.Now:HHmmss}.mp4",
                AddExtension=true, OverwritePrompt=true
            };
            if (save.ShowDialog(Window.GetWindow(this))!=true) return;
            if (!string.Equals(Path.GetExtension(save.FileName),".mp4",StringComparison.OrdinalIgnoreCase))
                throw new FormatException(T("ex.extension"));
            bool replace = File.Exists(save.FileName);
            await RunAsync(async token=>
            {
                analysis=null;
                var items = await Task.Run(r.Read,token);
                token.ThrowIfCancellationRequested();
                if (items.Count==0) { status.Text=T("ex.empty"); return; }
                await RenderAsync(items,s,save.FileName,replace,token);
            });
        }
        catch(Exception e) { Report(e); }
    }
    static DateTime Current(int frequency, DateTime day) => frequency switch
    {
        2=>day.Date.AddDays(-((6+(int)day.DayOfWeek)%7)),
        3=>new DateTime(day.Year,day.Month,1),
        _=>day.Date
    };
    static DateTime Shift(int frequency,DateTime day,int delta) => frequency switch
    {
        2=>day.AddDays(7*delta), 3=>day.AddMonths(delta), _=>day.AddDays(delta)
    };
    void SaveSchedule()
    {
        try
        {
            var previous=Hub.Load<ExportSettings>("export");
            var s=ReadOptions();
            s.Frequency=frequency.SelectedIndex;
            s.ScheduleRoot=Hub.Root;
            s.NextPeriod=previous.Frequency==s.Frequency && previous.ScheduleRoot==Hub.Root && previous.NextPeriod!=default ?
                previous.NextPeriod : Current(s.Frequency,DateTime.Today);
            Hub.Save("export",s);
            holdUntil=DateTime.MinValue;
            status.Text=T("ex.applied");
        }
        catch(Exception e) { Report(e); }
    }
    public async Task AutoAsync()
    {
        if (Hub.VideoBusy || DateTime.Now<holdUntil) return;
        var s=Hub.Load<ExportSettings>("export");
        if (s.Frequency<1 || s.Frequency>3) return;
        var current=Current(s.Frequency,DateTime.Today);
        string root=Hub.Root;
        if (s.ScheduleRoot!=root || s.NextPeriod==default)
        {
            s.ScheduleRoot=root;
            s.NextPeriod=current;
            try { Hub.Save("export",s); }
            catch(Exception e) { Report(e); holdUntil=DateTime.Now.AddMinutes(15); }
            return;
        }
        if (s.NextPeriod>=current) return;
        await RunAsync(async token=>
        {
            var begin=s.NextPeriod;
            var end=Shift(s.Frequency,begin,1).AddTicks(-1);
            var shots=await Task.Run(()=>{
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
                return Hub.Photos(begin,end);
            },token);
            foreach (var group in shots.GroupBy(x=>x.CameraKey))
            {
                token.ThrowIfCancellationRequested();
                if (Hub.Root!=root) throw new OperationCanceledException();
                string path=Path.Combine(root,"Videos",$"Auto_{begin:yyyy-MM-dd}_{end:yyyy-MM-dd}_{group.Key}.mp4");
                if (!await Task.Run(()=>File.Exists(path),token)) await RenderAsync(group.ToList(),s,path,false,token,true);
            }
            if (shots.Count==0) status.Text=T("ex.empty");
            s.NextPeriod=end.AddTicks(1);
            Hub.Save("export",s);
        },scheduled:true);
    }
}
