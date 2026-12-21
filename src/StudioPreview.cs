using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Line = System.Windows.Shapes.Line;
using System.Windows.Threading;
using static Viktor.UI;

namespace Viktor;

internal sealed class StudioPreview : Grid
{
    enum View { Wipe, Original, Result }
    readonly Action<int, double> request;
    readonly ComboBox view;
    readonly Grid stage = new() { ClipToBounds = true, Focusable = true };
    readonly Grid originalLayer = new(), resultLayer = new();
    readonly Image original = new() { Stretch = Stretch.Uniform }, output = new() { Stretch = Stretch.Uniform };
    readonly Canvas divider = new() { ClipToBounds = true };
    readonly Border rule, grip, originalTag, resultTag, notice;
    readonly TextBlock noticeText = Text("", 12, true);
    readonly TextBlock placeholder = Text("", 14), time = Text("", 13, true), offsetLabel = Text("", 12, true, "Accent");
    readonly Button play, previous, next, quick, quality;
    readonly Slider seek = new() { Minimum = 0, Maximum = 1, IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true };
    readonly Slider offset = new() { Minimum = 0, Maximum = 1, SmallChange = .01, LargeChange = .1, IsMoveToPointEnabled = true };
    readonly LumaGraph graph = new();
    readonly RowDefinition graphRow;
    readonly TextBlock graphTitle = Text(T("sp.light"), 13, true);
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
    readonly Stopwatch position = new();
    readonly object cacheReadGate = new();
    CancellationTokenSource source = new();
    Window? host;
    string? folder, cover;
    int frames, index, firstIndex, revision;
    double rate = 1, startTime, duration, split = .5;
    bool busy, stale, syncing, loading, dirty, everLoaded, failed;
    View Selected => (View)Math.Clamp(view.SelectedIndex, 0, 2);

    internal StudioPreview(Action<int, double> request)
    {
        this.request = request;
        ClipToBounds = true;
        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new());
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        graphRow = new RowDefinition { Height = new GridLength(60) };
        content.RowDefinitions.Add(graphRow);
        Children.Add(Card(content, 12));

        view = Combo(new[] { T("sp.wipe"), T("sp.original"), T("sp.result") }, 0);
        view.MinHeight = 30;
        view.Width = 118;
        NameControl(view, "sp.view");
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(view, Dock.Right); header.Children.Add(view);
        header.Children.Add(Text(T("sp.title"), 18, true));
        Add(content, header, 0);
        var dark = BrushOf("Preview");
        stage.Background = originalLayer.Background = resultLayer.Background = dark;
        stage.MinHeight = 65;
        RenderOptions.SetBitmapScalingMode(original, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(output, BitmapScalingMode.HighQuality);
        originalLayer.Children.Add(original); resultLayer.Children.Add(output);
        stage.Children.Add(originalLayer); stage.Children.Add(resultLayer);
        originalTag = FrameTag("sp.original", HorizontalAlignment.Left);
        resultTag = FrameTag("sp.result", HorizontalAlignment.Right);
        stage.Children.Add(originalTag); stage.Children.Add(resultTag);
        rule = new Border { Width = 2, Background = Brushes.White, IsHitTestVisible = false };
        var glyph = Text("‹  ›", 13, true);
        glyph.TextAlignment = TextAlignment.Center; glyph.Foreground = Brushes.White;
        grip = new Border { Width = 32, Height = 22, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
            BorderBrush = Brushes.White, Background = BrushOf("Fill"), Child = glyph, IsHitTestVisible = false };
        divider.Children.Add(rule); divider.Children.Add(grip);
        divider.Cursor = Cursors.SizeWE; divider.Background = Brushes.Transparent;
        NameControl(divider, "sp.drag");
        divider.MouseLeftButtonDown += (_, e) =>
        {
            stage.Focus(); divider.CaptureMouse(); SetSplitAt(e.GetPosition(stage)); e.Handled = true;
        };
        divider.MouseMove += (_, e) => { if (divider.IsMouseCaptured) SetSplitAt(e.GetPosition(stage)); };
        divider.MouseLeftButtonUp += (_, _) => divider.ReleaseMouseCapture();
        stage.Children.Add(divider);
        placeholder.Foreground = Brushes.WhiteSmoke;
        placeholder.HorizontalAlignment = HorizontalAlignment.Center; placeholder.TextAlignment = TextAlignment.Center;
        placeholder.Margin = new Thickness(15); placeholder.IsHitTestVisible = false;
        stage.Children.Add(placeholder);
        noticeText.Foreground = Brushes.White; noticeText.TextAlignment = TextAlignment.Center;
        notice = new Border { Child = noticeText, Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(205, 24, 46, 67)), Margin = new Thickness(7), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        stage.Children.Add(notice);
        stage.SizeChanged += (_, _) => LayoutWipe();
        Add(content, stage, 1);
        view.SelectionChanged += (_, _) => { ApplyView(); QueueImage(); };
        stage.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) TogglePlay();
            else if (Selected == View.Wipe && e.Key is Key.Left or Key.Right)
            {
                split = Math.Clamp(split + (e.Key == Key.Left ? -.02 : .02), 0, 1); LayoutWipe();
            }
            else return;
            e.Handled = true;
        };

        previous = GlyphButton("\uE892", "sp.prev", () => Step(-1));
        play = GlyphButton("\uE768", "sp.play", TogglePlay, true);
        next = GlyphButton("\uE893", "sp.next", () => Step(1));
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { previous, play, next }) { b.Margin = new Thickness(0, 0, 4, 0); controls.Children.Add(b); }
        time.TextWrapping = TextWrapping.NoWrap;
        var transport = new DockPanel();
        transport.Children.Add(controls); time.HorizontalAlignment = HorizontalAlignment.Right; transport.Children.Add(time);
        NameControl(seek, "sp.scrub");
        seek.ValueChanged += (_, _) => { if (!syncing && frames > 0) { Pause(); SelectFrame((int)Math.Round(seek.Value)); } };
        seek.PreviewMouseLeftButtonDown += (_, _) => Pause();
        var sliderTemplate = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
              <Grid x:Name="root" Height="19" Background="Transparent">
                <Track x:Name="PART_Track" Focusable="False">
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Command="Slider.DecreaseLarge" Focusable="False"><RepeatButton.Template>
                      <ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"><Border Height="4" CornerRadius="2" VerticalAlignment="Center" Background="{DynamicResource Fill}"/></Border></ControlTemplate>
                    </RepeatButton.Template></RepeatButton>
                  </Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Width="14" Cursor="Hand"><Thumb.Template>
                    <ControlTemplate TargetType="Thumb"><Grid Background="Transparent"><Ellipse Width="13" Height="13" Stroke="{DynamicResource Surface}" StrokeThickness="1.5" Fill="{DynamicResource Fill}"/></Grid></ControlTemplate>
                  </Thumb.Template></Thumb></Track.Thumb>
                  <Track.IncreaseRepeatButton>
                    <RepeatButton Command="Slider.IncreaseLarge" Focusable="False"><RepeatButton.Template>
                      <ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"><Border Height="4" CornerRadius="2" VerticalAlignment="Center" Background="{DynamicResource Line}"/></Border></ControlTemplate>
                    </RepeatButton.Template></RepeatButton>
                  </Track.IncreaseRepeatButton>
                </Track>
              </Grid>
              <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter TargetName="root" Property="Opacity" Value=".48"/></Trigger></ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        seek.Template = offset.Template = sliderTemplate;
        var timeline = new StackPanel { Margin = new Thickness(0, 3, 0, 6) };
        timeline.Children.Add(seek); timeline.Children.Add(transport); Add(content, timeline, 2);

        var region = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var part = Text(T("sp.start"), 12, true); part.Margin = new Thickness(0, 0, 5, 0);
        DockPanel.SetDock(part, Dock.Left); region.Children.Add(part);
        DockPanel.SetDock(offsetLabel, Dock.Right); offsetLabel.Margin = new Thickness(6, 0, 0, 0); region.Children.Add(offsetLabel);
        NameControl(offset, "sp.start"); region.Children.Add(offset);
        offset.ValueChanged += (_, _) => { UpdateTime(); graph.SetTarget(offset.Value); };
        quick = Btn(T("sp.quick"), () => Request(0), true);
        quality = Btn(T("sp.quality"), () => Request(1));
        foreach (var b in new[] { quick, quality }) { b.Padding = new Thickness(4, 4, 4, 4); b.MinHeight = 30; }
        Add(content, Stack(0, region, Row((quick, 1), (quality, 1))), 3);
        var legend = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        legend.Children.Add(Legend("sp.original", LumaGraph.BeforeColor, true)); legend.Children.Add(Legend("sp.result", LumaGraph.AfterColor, false));
        var plotHeader = new DockPanel { Margin = new Thickness(0, 9, 0, 2) };
        DockPanel.SetDock(legend, Dock.Right); plotHeader.Children.Add(legend); plotHeader.Children.Add(graphTitle);
        Add(content, plotHeader, 4);
        graph.ToolTip = T("sp.graphTip");
        Add(content, graph, 5);
        SizeChanged += (_, _) =>
        {
            if (!everLoaded && MayRead && dirty && !loading) QueueImage();
            graphRow.Height = new GridLength(Math.Clamp(ActualHeight * .095, 34, 85));
            graphTitle.FontSize = ActualWidth < 425 ? 12 : 13;
        };
        timer.Tick += (_, _) => Advance();
        IsVisibleChanged += (_, _) => VisibilityChanged();
        Loaded += (_, _) =>
        {
            everLoaded = true; AttachHost(Window.GetWindow(this)); VisibilityChanged();
        };
        Unloaded += (_, _) => { AttachHost(null); Suspend(); };
        ApplyView(); UpdateTime(); UpdateButtons(); UpdateNotice();
    }

    static void Add(Grid target, UIElement child, int row) { SetRow(child, row); target.Children.Add(child); }
    static void NameControl(FrameworkElement control, string key) { control.ToolTip = T(key); AutomationProperties.SetName(control, T(key)); }
    static Button GlyphButton(string glyph, string key, Action run, bool primary = false)
    {
        var b = Btn(glyph, run, primary); b.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"); b.FontSize = 14;
        b.Padding = new Thickness(0); b.Width = primary ? 38 : 30; b.Height = 28; b.MinHeight = 0;
        NameControl(b, key); return b;
    }
    static Border FrameTag(string key, HorizontalAlignment side)
    {
        var text = Text(T(key), 11, true); text.Foreground = Brushes.White;
        return new Border { Child = text, Margin = new Thickness(7), Padding = new Thickness(7, 3, 7, 3),
            CornerRadius = new CornerRadius(4), IsHitTestVisible = false, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Color.FromArgb(180, 7, 21, 37)) };
    }
    static StackPanel Legend(string key, SolidColorBrush color, bool dashed)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 0, 0) };
        var line = new Line { X1 = 0, X2 = 12, Y1 = 1, Y2 = 1, Stroke = color, StrokeThickness = 2,
            StrokeDashArray = dashed ? new DoubleCollection { 2, 1 } : null, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(line);
        var text = Text(T(key), 11, false, "Muted"); text.Margin = new Thickness(3, 0, 0, 0); panel.Children.Add(text);
        return panel;
    }

    internal void Present(string folder, int count, double fps, double startSeconds, double totalSeconds, double[] before, double[] after)
    {
        ClearPreview();
        if (string.IsNullOrWhiteSpace(folder) || count <= 0 || !double.IsFinite(fps) || fps <= 0) return;
        this.folder = folder; frames = count; rate = fps;
        startTime = double.IsFinite(startSeconds) ? Math.Max(0, startSeconds) : 0;
        duration = totalSeconds > 0 && double.IsFinite(totalSeconds) ? totalSeconds : startTime + count / rate;
        startTime = Math.Min(startTime, duration);
        syncing = true; seek.Maximum = Math.Max(1, count - 1); seek.Value = 0; syncing = false;
        offset.Value = Math.Clamp(startTime / duration, 0, 1);
        graph.SetCurves(before, after, startTime / duration, Math.Min(1, (startTime + count / rate) / duration));
        graph.SetTarget(offset.Value);
        ApplyView(); UpdateTime(); UpdateButtons(); UpdateNotice(); QueueImage();
    }

    internal void ClearPreview()
    {
        Pause();
        InvalidateReads();
        // Releasing the temporary folder is synchronous. Only a local JPEG read can
        // hold this gate. Source covers, image decoding and network I/O never hold it.
        lock (cacheReadGate) { }
        folder = cover = null;
        index = frames = 0; rate = 1; startTime = duration = 0;
        original.Source = output.Source = null;
        stale = failed = false; dirty = false;
        syncing = true; seek.Value = 0; seek.Maximum = 1; syncing = false;
        graph.Clear(); ApplyView(); UpdateTime(); UpdateButtons(); UpdateNotice();
    }

    internal void Cover(string path)
    {
        if (frames > 0 || (cover == path && !failed)) return;
        InvalidateReads();
        cover = string.IsNullOrWhiteSpace(path) ? null : path;
        original.Source = output.Source = null; failed = false;
        ApplyView(); UpdateNotice(); QueueImage();
    }

    internal void SetBusy(bool busy)
    {
        this.busy = busy;
        if (busy) Pause();
        UpdateButtons(); UpdateNotice();
    }
    internal void PausePreview() => Pause();
    internal void MarkStale() { if (frames > 0) { stale = true; UpdateNotice(); } }

    void Request(int mode)
    {
        if (busy) return;
        Pause(); request(mode, Math.Clamp(offset.Value, 0, 1));
    }
    void SetSplitAt(Point at) { split = Math.Clamp(at.X / Math.Max(1, stage.ActualWidth), 0, 1); LayoutWipe(); }
    void LayoutWipe()
    {
        bool compare = frames > 0 && Selected == View.Wipe;
        double w = stage.ActualWidth, h = stage.ActualHeight, x = w * split;
        resultLayer.Clip = compare ? new RectangleGeometry(new Rect(x, 0, Math.Max(0, w - x), h)) : null;
        rule.Height = h; Canvas.SetLeft(rule, Math.Clamp(x - 1, 0, Math.Max(0, w - 2))); Canvas.SetTop(rule, 0);
        Canvas.SetLeft(grip, Math.Clamp(x - 16, 0, Math.Max(0, w - 32))); Canvas.SetTop(grip, Math.Max(0, (h - 22) / 2));
    }
    void ApplyView()
    {
        bool clip = frames > 0;
        originalLayer.Visibility = !clip || Selected != View.Result ? Visibility.Visible : Visibility.Collapsed;
        resultLayer.Visibility = clip && Selected != View.Original ? Visibility.Visible : Visibility.Collapsed;
        divider.Visibility = clip && Selected == View.Wipe ? Visibility.Visible : Visibility.Collapsed;
        originalTag.Visibility = (clip || cover != null) && originalLayer.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        resultTag.Visibility = resultLayer.Visibility;
        LayoutWipe();
    }
    void UpdateButtons()
    {
        quick.IsEnabled = quality.IsEnabled = !busy;
        view.IsEnabled = frames > 0;
        seek.IsEnabled = play.IsEnabled = frames > 1 && !busy;
        previous.IsEnabled = frames > 1 && index > 0 && !busy;
        next.IsEnabled = frames > 1 && index + 1 < frames && !busy;
        offset.IsEnabled = !busy;
    }
    void UpdateNotice()
    {
        string text = busy ? T("sp.building") : stale ? T("sp.stale") : "";
        noticeText.Text = text; notice.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        placeholder.Text = failed ? T("sp.error") : cover == null && frames == 0 ? T("sp.empty") : "";
        placeholder.Visibility = placeholder.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    static string Clock(double value, bool precise = false)
    {
        if (!double.IsFinite(value) || value < 0) value = 0;
        value = Math.Min(value, int.MaxValue);
        int h = (int)(value / 3600), m = (int)(value / 60) % 60, s = (int)value % 60;
        string whole = h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
        return precise ? whole + "." + ((int)((value - Math.Floor(value)) * 100 + .000001)).ToString("00", CultureInfo.InvariantCulture) : whole;
    }
    void UpdateTime()
    {
        var now = Math.Min(duration, startTime + index / rate);
        time.Text = frames == 0 ? "—  /  —" : Clock(now, true) + "  /  " + Clock(duration, true);
        time.ToolTip = string.Format(T("sp.duration"), Clock(duration, true));
        offsetLabel.Text = duration > 0 ? Clock(offset.Value * duration, true) : offset.Value.ToString("P0");
        graph.SetHead(duration > 0 && frames > 0 ? now / duration : null);
    }
    void Step(int delta) { Pause(); SelectFrame(index + delta); }
    void SelectFrame(int frame)
    {
        if (frames == 0) return;
        frame = Math.Clamp(frame, 0, frames - 1);
        if (frame == index) return;
        index = frame; syncing = true; seek.Value = index; syncing = false;
        UpdateTime(); UpdateButtons(); QueueImage();
    }
    void TogglePlay()
    {
        if (timer.IsEnabled) { Pause(); return; }
        if (frames < 2 || busy || !MayRead) return;
        if (index >= frames - 1) SelectFrame(0);
        firstIndex = index; position.Restart();
        timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(1000 / rate, 12, 250));
        play.Content = "\uE769"; NameControl(play, "sp.pause"); timer.Start();
    }
    void Advance()
    {
        if (!MayRead) { Suspend(); return; }
        if (loading) return;
        var nextIndex = (long)firstIndex + (long)Math.Floor(position.Elapsed.TotalSeconds * rate);
        if (nextIndex >= frames) { SelectFrame(frames - 1); Pause(); }
        else SelectFrame((int)nextIndex);
    }
    void Pause()
    {
        timer.Stop(); position.Stop(); play.Content = "\uE768"; NameControl(play, "sp.play");
    }
    void AttachHost(Window? window)
    {
        if (host != null) host.StateChanged -= HostStateChanged;
        host = window;
        if (host != null) host.StateChanged += HostStateChanged;
    }
    void HostStateChanged(object? sender, EventArgs e) => VisibilityChanged();
    // A detached, measured control can render a still for an offscreen UI test.
    bool MayRead => (IsVisible && host?.WindowState != WindowState.Minimized)
        || (!everLoaded && ActualWidth > 0 && Window.GetWindow(this) == null);
    void VisibilityChanged()
    {
        if (MayRead) QueueImage();
        else Suspend();
    }
    void Suspend()
    {
        Pause(); InvalidateReads(); dirty = false;
        original.Source = output.Source = null;
    }
    void InvalidateReads()
    {
        revision++; source.Cancel(); source.Dispose(); source = new();
    }
    // At most one frame pair is decoding. Seeking replaces the pending request.
    async void QueueImage()
    {
        revision++; dirty = true;
        if (loading || !MayRead || (folder == null && cover == null)) return;
        loading = true;
        try
        {
            while (dirty && MayRead && (folder != null || cover != null))
            {
                dirty = false;
                int ticket = revision;
                var token = source.Token;
                bool clip = frames > 0;
                string? active = folder, sourceCover = cover;
                int n = index;
                View selected = Selected;
                var dpi = VisualTreeHelper.GetDpi(this);
                int w = (int)Math.Clamp(stage.ActualWidth * dpi.DpiScaleX, 380, 1600);
                int h = (int)Math.Clamp(stage.ActualHeight * dpi.DpiScaleY, 220, 1080);
                try
                {
                    BitmapSource? a = null, b = null;
                    if (!clip || selected != View.Result)
                        a = await ReadImage(clip ? Path.Combine(active!, n.ToString(CultureInfo.InvariantCulture) + "-raw.jpg") : sourceCover!, w, h, clip, token);
                    if (ticket != revision || token.IsCancellationRequested) continue;
                    if (clip && selected != View.Original)
                        b = await ReadImage(Path.Combine(active!, n.ToString(CultureInfo.InvariantCulture) + ".jpg"), w, h, true, token);
                    if (ticket != revision || token.IsCancellationRequested) continue;
                    original.Source = a; output.Source = b;
                    failed = false; UpdateNotice();
                }
                catch (OperationCanceledException) { }
                catch (Exception)
                {
                    if (ticket != revision) continue;
                    failed = true; Pause(); original.Source = output.Source = null; UpdateNotice();
                }
            }
        }
        finally { loading = false; }
    }

    static readonly Lazy<Task<Dispatcher>> codecs = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { ready.SetResult(Dispatcher.CurrentDispatcher); }
            catch (Exception ex) { ready.TrySetException(ex); return; }
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Export preview images" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return ready.Task;
    });

    async Task<BitmapSource> ReadImage(string path, int width, int height, bool cached, CancellationToken token)
    {
        byte[] bytes = await Task.Run(() =>
        {
            byte[] Read()
            {
                token.ThrowIfCancellationRequested();
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                if (file.Length > 128 * 1024 * 1024) throw new InvalidDataException();
                var buffer = GC.AllocateUninitializedArray<byte>((int)file.Length);
                int used = 0;
                while (used < buffer.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int got = file.Read(buffer.AsSpan(used, Math.Min(buffer.Length - used, 65536)));
                    if (got == 0) throw new EndOfStreamException();
                    used += got;
                }
                return buffer;
            }
            if (!cached) return Read();
            lock (cacheReadGate) return Read();
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var codec = await codecs.Value.ConfigureAwait(false);
        return await codec.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            using var memory = new MemoryStream(bytes, false);
            var source = BitmapDecoder.Create(memory, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var meta = source.Frames[0];
            int pixelsWide = meta.PixelWidth;
            double scale = Math.Min(1, Math.Min((double)width / pixelsWide, (double)height / meta.PixelHeight));
            memory.Position = 0;
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = memory; image.DecodePixelWidth = Math.Max(1, (int)Math.Floor(pixelsWide * scale)); image.EndInit(); image.Freeze();
            return (BitmapSource)image;
        }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
    }
}

// A bounded extrema envelope keeps short exposure spikes visible even in long timelines.
internal sealed class LumaGraph : FrameworkElement
{
    internal static readonly SolidColorBrush BeforeColor = Frozen("#D38445");
    internal static readonly SolidColorBrush AfterColor = Frozen("#279DED");
    Point[] raw = Array.Empty<Point>(), processed = Array.Empty<Point>();
    double start, end, target;
    double? head;
    static SolidColorBrush Frozen(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)); brush.Freeze(); return brush;
    }
    internal void SetCurves(double[] before, double[] after, double clipStart, double clipEnd)
    {
        raw = Envelope(before); processed = Envelope(after);
        start = clipStart; end = clipEnd; InvalidateVisual();
    }
    internal void Clear()
    {
        raw = Array.Empty<Point>(); processed = Array.Empty<Point>(); start = end = 0; head = null; InvalidateVisual();
    }
    internal void SetHead(double? fraction) { head = fraction; InvalidateVisual(); }
    internal void SetTarget(double fraction) { target = Math.Clamp(fraction, 0, 1); InvalidateVisual(); }

    internal static Point[] Envelope(double[]? source)
    {
        if (source == null || source.Length == 0) return Array.Empty<Point>();
        const int buckets = 420;
        int step = Math.Max(1, (int)Math.Ceiling(source.Length / (double)buckets));
        var pts = new List<Point>(2 * Math.Min(source.Length, buckets) + 2);
        double divisor = Math.Max(1, source.Length - 1);
        void Append(int i)
        {
            if (i < 0 || !double.IsFinite(source[i])) return;
            var point = new Point(i / divisor, Math.Clamp(source[i], 0, 255) / 255);
            if (pts.Count == 0 || pts[^1].X < point.X) pts.Add(point);
        }
        Append(0);
        for (int a = 0; a < source.Length;)
        {
            int b = a + Math.Min(step, source.Length - a), low = -1, high = -1;
            for (int i = a; i < b; i++)
            {
                if (!double.IsFinite(source[i])) continue;
                if (low < 0 || source[i] < source[low]) low = i;
                if (high < 0 || source[i] > source[high]) high = i;
            }
            Append(Math.Min(low, high)); Append(Math.Max(low, high)); a = b;
        }
        Append(source.Length - 1); return pts.ToArray();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight; if (w < 38 || h < 15) return;
        var box = new Rect(26, 4, Math.Max(1, w - 29), Math.Max(1, h - 9));
        dc.DrawRoundedRectangle(BrushOf("Bg"), null, box, 4, 4);
        var grid = new Pen(BrushOf("Line"), 1);
        for (int i = 0; i <= 2; i++)
        {
            var y = box.Top + box.Height * i / 2; dc.DrawLine(grid, new Point(box.Left, y), new Point(box.Right, y));
        }
        Label("255", 0, 0); Label("0", 12, h - 14);
        if (end > start)
        {
            var area = new SolidColorBrush(Color.FromArgb(34, 37, 147, 230));
            dc.DrawRectangle(area, null, new Rect(box.Left + start * box.Width, box.Top, (end - start) * box.Width, box.Height));
        }
        Brush muted = BrushOf("Muted");
        if (raw.Length == 0 && processed.Length == 0) { Label("—", box.Left + box.Width / 2, box.Top + box.Height / 2 - 7); return; }
        Stroke(raw, BeforeColor, true); Stroke(processed, AfterColor, false);
        if (head is double playhead) Needle(playhead, BrushOf("Ink"), false);
        if (Math.Abs(target - (head ?? -1)) > .01) Needle(target, muted, true);

        void Label(string value, double x, double y)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
                10, BrushOf("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(x, y));
        }
        void Needle(double where, Brush brush, bool dashed)
        {
            var pen = new Pen(brush, 1); if (dashed) pen.DashStyle = DashStyles.Dot;
            double x = box.Left + Math.Clamp(where, 0, 1) * box.Width;
            dc.DrawLine(pen, new Point(x, box.Top), new Point(x, box.Bottom));
        }
        void Stroke(Point[] points, Brush color, bool dashed)
        {
            if (points.Length == 0) return;
            Point Map(Point p) => new(box.Left + p.X * box.Width, box.Bottom - p.Y * box.Height);
            if (points.Length == 1) { dc.DrawEllipse(color, null, Map(points[0]), 2, 2); return; }
            var path = new StreamGeometry();
            using (var context = path.Open())
            {
                context.BeginFigure(Map(points[0]), false, false);
                for (int i = 1; i < points.Length; i++) context.LineTo(Map(points[i]), true, false);
            }
            path.Freeze();
            var pen = new Pen(color, dashed ? 1.6 : 2); if (dashed) pen.DashStyle = DashStyles.Dash;
            dc.DrawGeometry(null, pen, path);
        }
    }
}
