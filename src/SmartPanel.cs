using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using static Viktor.UI;

namespace Viktor;

public sealed class SmartPanel : Grid
{
    static readonly int[] periods = { 0, 5, 15, 30, 60, -1 };
    readonly CameraConfig camera;
    readonly Func<Worker?> worker;
    SmartOptions draft;
    readonly ComboBox sensitivity, period;
    readonly CheckBox enabled, denoise, lighting, local;
    readonly TextBox minutes, threshold;
    readonly TextBlock areaStatus = Text("", 13, false, "Muted");
    readonly Button forget;
    readonly FrameworkElement extra;
    readonly Button expand;

    public SmartPanel(CameraConfig camera, Func<Worker?> worker)
    {
        this.camera = camera;
        this.worker = worker;
        draft = camera.Smart.Copy();
        enabled = Check("sm.enable", draft.Enabled);
        sensitivity = Combo(new[] { "sm.auto", "sm.min", "sm.low", "sm.medium", "sm.high", "sm.max" }.Select(T), Math.Clamp(draft.Sensitivity, 0, 5));
        denoise = Check("sm.denoise", draft.Denoise);
        lighting = Check("sm.lighting", draft.IgnoreLighting);
        local = Check("sm.local", draft.Local);
        period = Combo(periods.Select(p => p == 0 ? T("sm.off") : p == -1 ? T("custom") : p + " " + T("mins")),
            Array.IndexOf(periods, draft.ForceMinutes) is int n && n >= 0 ? n : periods.Length - 1);
        minutes = new TextBox { Text = Math.Max(1, draft.ForceMinutes).ToString(), Width = 80, MaxLength = 5, ToolTip = T("sm.minutes") };
        threshold = new TextBox { Text = draft.CustomThreshold > 0 ? draft.CustomThreshold.ToString("0.##") : "", MaxLength = 8 };
        var buttons = new DockPanel();
        DockPanel.SetDock(minutes, Dock.Right);
        buttons.Children.Add(minutes);
        minutes.Margin = new Thickness(7, 0, 0, 0);
        buttons.Children.Add(period);
        void Sync() => minutes.Visibility = period.SelectedIndex == periods.Length - 1 ? Visibility.Visible : Visibility.Collapsed;
        period.SelectionChanged += (_, _) => Sync();
        Sync();
        var preview = Btn(T("sm.preview"), Preview, true);
        forget = Btn(T("sm.forget"), ClearCalibration);
        denoise.Click += (_, _) => ClearCalibration();
        lighting.Click += (_, _) => ClearCalibration();
        local.Click += (_, _) => ClearCalibration();
        threshold.TextChanged += (_, _) => sensitivity.IsEnabled = string.IsNullOrWhiteSpace(threshold.Text);
        sensitivity.IsEnabled = string.IsNullOrWhiteSpace(threshold.Text);
        extra = Stack(10, Row((denoise, 1), (lighting, 1.2), (local, 1.1)),
            Row((Field("sm.threshold", threshold), 1), (Text(T("sm.thresholdNote"), 13, false, "Muted"), 1.65)), forget);
        forget.HorizontalAlignment = HorizontalAlignment.Left;
        extra.Visibility = Visibility.Collapsed;
        expand = Btn("⌄   " + T("sm.advanced"), ToggleAdvanced);
        expand.Background = expand.BorderBrush = Brushes.Transparent;
        expand.Foreground = BrushOf("Accent");
        expand.Padding = new Thickness(3, 3, 6, 3);
        expand.HorizontalAlignment = HorizontalAlignment.Left;
        var content = Stack(10,
            Row((Text(T("sm.title"), 18, true), 1), (enabled, 0)),
            Text(T("sm.about"), 13, false, "Muted"),
            Row((Field("sm.sensitivity", sensitivity), 1), (Field("sm.force", buttons), 1)),
            Text(T("sm.schedule"), 12, false, "Muted"),
            Row((areaStatus, 1), (preview, 0)), expand, extra);
        Children.Add(Card(content));
        UpdateSummary();
    }
    void ToggleAdvanced()
    {
        bool show = extra.Visibility != Visibility.Visible;
        extra.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        expand.Content = (show ? "⌃   " : "⌄   ") + T("sm.advanced");
    }
    internal void SetOptions(SmartOptions value)
    {
        draft=value.Copy();
        enabled.IsChecked=draft.Enabled;
        sensitivity.SelectedIndex=Math.Clamp(draft.Sensitivity,0,5);
        denoise.IsChecked=draft.Denoise;
        lighting.IsChecked=draft.IgnoreLighting;
        local.IsChecked=draft.Local;
        int idx=Array.IndexOf(periods,draft.ForceMinutes);
        period.SelectedIndex=idx>=0 ? idx : periods.Length-1;
        minutes.Text=Math.Max(1,draft.ForceMinutes).ToString();
        threshold.Text=draft.CustomThreshold>0 ? draft.CustomThreshold.ToString("0.##") : "";
        UpdateSummary();
    }
    void ClearCalibration()
    {
        draft.Calibration = Array.Empty<double>();
        UpdateSummary();
    }
    void UpdateSummary()
    {
        areaStatus.Text = (draft.Regions.Count == 0 ? T("sm.all") : string.Format(T("sm.count"),
            draft.Regions.Count(r => !r.Exclude), draft.Regions.Count(r => r.Exclude))) + "   ·   " +
            T(draft.Calibration.Length > 0 ? "sm.calibrated" : "sm.default");
        forget.IsEnabled = draft.Calibration.Length > 0;
    }
    bool Error(string key, Control? field = null)
    {
        MessageBox.Show(Window.GetWindow(this), T(key), T("sm.title"), MessageBoxButton.OK, MessageBoxImage.Information);
        if (field != null) { field.BringIntoView(); field.Focus(); }
        return false;
    }
    public bool TryRead(out SmartOptions options)
    {
        options = draft.Copy();
        int gap = periods[Math.Max(0, period.SelectedIndex)];
        if (gap < 0 && (!int.TryParse(minutes.Text, out gap) || gap < 1 || gap > 10080)) return Error("sm.minutes", minutes);
        double limit = 0;
        if (!string.IsNullOrWhiteSpace(threshold.Text) &&
            (!double.TryParse(threshold.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out limit) ||
             !double.IsFinite(limit) || limit < .01 || limit > 100))
        {
            if (extra.Visibility != Visibility.Visible) ToggleAdvanced();
            return Error("sm.thresholdNote", threshold);
        }
        if (!SmartDetector.HasArea(options.Regions)) return Error("sm.areaError");
        options.Enabled = enabled.IsChecked == true;
        options.Sensitivity = Math.Max(0, sensitivity.SelectedIndex);
        options.Denoise = denoise.IsChecked == true;
        options.IgnoreLighting = lighting.IsChecked == true;
        options.Local = local.IsChecked == true;
        options.ForceMinutes = gap;
        options.CustomThreshold = limit;
        return true;
    }
    void Preview()
    {
        if (!TryRead(out var options)) return;
        if (worker() is not { } source) { Error("sm.unavailable"); return; }
        var editor = new SmartStudio(options, source, camera.Name) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() == true)
        {
            draft = options;
            sensitivity.SelectedIndex = draft.Sensitivity;
            UpdateSummary();
        }
    }
}

internal sealed class SmartStudio : Window
{
    enum Exercise { Preview, Calibration, Test }
    readonly SmartOptions options;
    readonly Worker worker;
    readonly Grid stage = new() { Height = 348, Background = BrushOf("Preview"), ClipToBounds = true };
    readonly Image image = new() { Stretch = Stretch.Fill };
    readonly Canvas overlay = new() { Background = Brushes.Transparent, ClipToBounds = true, Cursor = Cursors.Cross };
    readonly TextBlock waiting = Text(T("sm.connect"), 14), state = Text("", 14, true, "Accent"),
        reading = Text("—", 20, true), limit = Text("—", 20, true), decision = Text("—", 15, true, "Accent"),
        result = Text("", 13, false, "Muted"), stats = Text("", 13, true), areas = Text("", 13, false, "Muted");
    readonly Button include, exclude, remove, clear, calibrate, test, stop, use;
    readonly ComboBox liveSensitivity;
    readonly ProgressBar progress = new() { Height = 6, Maximum = 1, Background = BrushOf("Line"), Foreground = BrushOf("Fill"), BorderThickness = new Thickness(0) };
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(190) };
    readonly Stopwatch run = new(), stale = new();
    readonly SolidColorBrush blue = new(Color.FromRgb(64, 205, 255)), orange = new(Color.FromRgb(255, 145, 89)),
        changed = new(Color.FromRgb(255, 216, 76));
    SmartDetector detector;
    SmartResult? lastResult;
    BitmapSource? previous;
    Exercise mode;
    bool drawExclude;
    Point? start, cursor;
    int selected = -1, samples, saved;
    double nextSample;
    bool active;

    internal SmartStudio(SmartOptions options, Worker worker, string name)
    {
        this.options = options;
        this.worker = worker;
        detector = new SmartDetector(options);
        Title = T("sm.preview") + "  ·  " + name;
        Width = Math.Min(1110, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 24);
        MinWidth = Math.Min(875, Width);
        MinHeight = Math.Min(520, Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = BrushOf("Bg");
        Foreground = BrushOf("Ink");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Yu Gothic UI");
        FontSize = 14;
        ShowInTaskbar = false;
        waiting.Foreground = Brushes.White;
        waiting.Margin = new Thickness(24);
        waiting.TextAlignment = TextAlignment.Center;
        waiting.IsHitTestVisible = false;
        image.HorizontalAlignment = overlay.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = overlay.VerticalAlignment = VerticalAlignment.Center;
        image.IsHitTestVisible = false;
        stage.Children.Add(image);
        stage.Children.Add(overlay);
        stage.Children.Add(waiting);
        stage.SizeChanged += (_, _) => Resize();
        overlay.MouseLeftButtonDown += Begin;
        overlay.MouseMove += Move;
        overlay.MouseLeftButtonUp += End;
        overlay.LostMouseCapture += (_, _) => { start = cursor = null; Draw(); };
        overlay.MouseRightButtonDown += (_, e) =>
        {
            if (mode != Exercise.Preview) return;
            var p = Normal(e);
            selected = options.Regions.FindLastIndex(r => new Rect(r.X, r.Y, r.Width, r.Height).Contains(p));
            UpdateTools(); Draw(); e.Handled = true;
        };
        include = Btn(T("sm.include"), () => ChooseTool(false));
        exclude = Btn(T("sm.exclude"), () => ChooseTool(true));
        remove = Btn(T("sm.delete"), () => Edit(() => options.Regions.RemoveAt(selected)));
        clear = Btn(T("sm.reset"), () => Edit(options.Regions.Clear));
        calibrate = Btn(T("sm.calibrate"), () => Start(Exercise.Calibration));
        test = Btn(T("sm.test"), () => Start(Exercise.Test), true);
        stop = Btn(T("sm.stop"), () => Stop("sm.cancelled"));
        use = Btn(T("sm.use"), () =>
        {
            if (!SmartDetector.HasArea(options.Regions)) { ShowResult("sm.areaError", true); return; }
            DialogResult = true;
        }, true);
        var cancel = Btn(T("sm.cancel"), () => DialogResult = false);
        var nameLabel = Text(name, 13, false, "Muted");
        nameLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        nameLabel.TextWrapping = TextWrapping.NoWrap;
        cancel.VerticalAlignment = use.VerticalAlignment = VerticalAlignment.Center;
        var title = Row((Stack(3, Text(T("sm.preview"), 23, true), nameLabel), 1), (cancel, 0), (use, 0));
        title.Margin = new Thickness(0, 0, 0, 15);
        DockPanel.SetDock(title, Dock.Top);
        var body = new DockPanel { Margin = new Thickness(21, 17, 15, 12) };
        body.Children.Add(title);
        var tools = new WrapPanel();
        foreach (var b in new[] { include, exclude, remove, clear })
        {
            b.Padding = new Thickness(11, 6, 11, 6);
            b.Margin = new Thickness(0, 0, 6, 4);
            tools.Children.Add(b);
        }
        var stagePanel = Card(Stack(10, tools, stage, areas, Text(T("sm.draw"), 13, false, "Muted"), Text(T("sm.applied"), 12, false, "Muted")), 14);
        var meters = Row((Field("sm.score", reading), 1), (Field("sm.limit", limit), 1));
        var decisionBox = new Border { Child = decision, Background = BrushOf("Soft"), CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 9, 11, 9) };
        liveSensitivity = Combo(new[] { "sm.auto", "sm.min", "sm.low", "sm.medium", "sm.high", "sm.max" }.Select(T), options.Sensitivity);
        liveSensitivity.SelectionChanged += (_, _) =>
        {
            if (mode == Exercise.Preview && liveSensitivity.SelectedIndex >= 0)
            {
                options.Sensitivity = liveSensitivity.SelectedIndex;
                Stop(options.Calibration.Length > 0 ? "sm.calibrated" : "sm.default");
            }
        };
        var tuning = options.CustomThreshold > 0
            ? (FrameworkElement)Text(T("sm.threshold") + "   " + options.CustomThreshold.ToString("0.##"), 13, true, "Muted")
            : Field("sm.sensitivity", liveSensitivity);
        var analysis = Card(Stack(10, state, meters, decisionBox, Text(T("sm.yellow"), 12, false, "Muted"), tuning), 15);
        var experiment = Card(Stack(9, Text(T("sm.tools"), 16, true), Text(T("sm.how"), 13, false, "Muted"),
            calibrate, test, stop, progress, stats, result), 15);
        var right = Stack(12, analysis, experiment);
        var columns = Row((stagePanel, 1.85), (right, 1));
        stagePanel.VerticalAlignment = VerticalAlignment.Top;
        body.Children.Add(Scroll(columns));
        Content = new Border { Background = BrushOf("Bg"), Child = body };
        ChooseTool(false);
        ShowResult(options.Calibration.Length > 0 ? "sm.calibrated" : "sm.default");
        Loaded += (_, _) =>
        {
            active = true;
            previous = worker.Last;
            worker.Live = true;
            stale.Restart();
            clock.Start();
        };
        Closed += (_, _) =>
        {
            active = false;
            clock.Stop();
            worker.Live = false;
            image.Source = previous = null;
        };
        clock.Tick += (_, _) => TickPreview();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && remove.IsEnabled) { Edit(() => options.Regions.RemoveAt(selected)); e.Handled = true; }
            if (e.Key == Key.Escape)
            {
                if (start != null) overlay.ReleaseMouseCapture();
                else if (mode != Exercise.Preview) Stop("sm.cancelled");
                else Close();
                e.Handled = true;
            }
        };
    }

    void TickPreview()
    {
        if (!active) return;
        if (!worker.Live || worker.Cancel.IsCancellationRequested)
        {
            Stop("sm.unavailable", true);
            waiting.Text = T("sm.unavailable");
            waiting.Visibility = Visibility.Visible;
            image.Source = null;
            overlay.Children.Clear();
            clock.Stop();
            UpdateTools();
            return;
        }
        var frame = worker.Last;
        if (worker.Streaming && frame != null && !ReferenceEquals(frame, previous))
        {
            previous = frame;
            stale.Restart();
            try { Present(frame); }
            catch (Exception) { Stop("sm.failed", true); }
        }
        else if (stale.Elapsed.TotalSeconds > 4 || worker.State is "busy" or "fault")
        {
            if (mode != Exercise.Preview) Stop("sm.interrupt", true);
            waiting.Text = T(worker.State == "busy" ? "sm.busy" : "sm.retry") + (worker.Error == "" ? "" : "\n" + worker.Error);
            waiting.Visibility = Visibility.Visible;
            image.Source = null;
            overlay.Children.Clear();
            UpdateTools();
        }
    }
    internal void Present(BitmapSource frame)
    {
        bool resize = image.Source is not BitmapSource old || old.PixelWidth != frame.PixelWidth || old.PixelHeight != frame.PixelHeight;
        image.Source = frame;
        waiting.Visibility = Visibility.Collapsed;
        if (resize) Resize();
        double elapsed = run.Elapsed.TotalSeconds;
        bool due = mode != Exercise.Test || elapsed >= nextSample && elapsed < 60;
        if (due)
        {
            var value = detector.Compare(frame);
            lastResult = samples == 0 ? null : value;
            bool keep = samples == 0 || value.Changed;
            if (mode == Exercise.Calibration || keep) detector.Accept();
            if (keep) saved++;
            samples++;
            if (mode == Exercise.Test) nextSample = Math.Floor(elapsed) + 1;
            reading.Text = lastResult == null ? "—" : $"{value.Score:0.##}%";
            limit.Text = $"{value.Threshold:0.##}%";
            decision.Text = T(samples == 1 ? "sm.baseline" : keep ? "sm.wouldSave" : "sm.wouldSkip");
            Draw();
        }
        if (mode != Exercise.Preview)
        {
            double duration = mode == Exercise.Calibration ? 10 : 60;
            progress.Value = Math.Min(1, elapsed / duration);
            stats.Text = $"{Math.Min(duration, Math.Floor(elapsed)):0} / {duration:0} " + T("secs") + "   ·   " +
                (mode == Exercise.Calibration ? string.Format(T("sm.frames"), samples) : string.Format(T("sm.measure"), saved, samples - saved));
            if (elapsed >= duration) Complete();
        }
        UpdateTools();
    }
    void Start(Exercise next)
    {
        if (!SmartDetector.HasArea(options.Regions)) { ShowResult("sm.areaError", true); return; }
        if (image.Source == null) return;
        mode = next;
        ResetDetector();
        progress.Value = 0;
        stats.Text = "";
        ShowResult(mode == Exercise.Calibration ? "sm.keepStill" : "sm.rate");
        run.Restart();
        UpdateTools();
    }
    void Complete()
    {
        if (mode == Exercise.Calibration)
        {
            if (samples < 20) { Stop("sm.interrupt", true); return; }
            var noise = detector.Calibrate();
            if (noise.Length == 0 || noise.Any(n => !double.IsFinite(n))) { Stop("sm.interrupt", true); return; }
            options.Calibration = noise;
            ShowResult("sm.done");
        }
        else
        {
            if (samples < 45) { Stop("sm.interrupt", true); return; }
            result.Text = string.Format(T("sm.savings"), 100d * (samples - saved) / samples);
            result.Foreground = BrushOf("Accent");
        }
        mode = Exercise.Preview;
        run.Stop();
        ResetDetector();
        UpdateTools();
    }
    void Stop(string key, bool error = false)
    {
        mode = Exercise.Preview;
        run.Stop();
        ResetDetector();
        stats.Text = "";
        progress.Value = 0;
        ShowResult(key, error);
        UpdateTools();
    }
    void ShowResult(string key, bool warn = false)
    {
        result.Text = T(key);
        result.Foreground = BrushOf(warn ? "Warn" : "Muted");
    }
    void ResetDetector()
    {
        detector = new SmartDetector(options);
        lastResult = null;
        samples = saved = 0;
        nextSample = 0;
        Draw();
    }
    void UpdateTools()
    {
        bool idle = mode == Exercise.Preview;
        state.Text = T(!idle ? mode == Exercise.Calibration ? "sm.calibrating" : "sm.testing" :
            image.Source == null ? "sm.connect" : "sm.live");
        bool ready = idle && image.Source != null;
        liveSensitivity.IsEnabled = idle;
        include.IsEnabled = exclude.IsEnabled = ready;
        use.IsEnabled = idle;
        test.IsEnabled = calibrate.IsEnabled = ready;
        remove.IsEnabled = idle && selected >= 0 && selected < options.Regions.Count;
        clear.IsEnabled = idle && options.Regions.Count > 0;
        stop.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        test.Visibility = calibrate.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        progress.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        stats.Visibility = stats.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        areas.Text = (options.Regions.Count == 0 ? T("sm.all") : string.Format(T("sm.count"),
            options.Regions.Count(r => !r.Exclude), options.Regions.Count(r => r.Exclude))) +
            (selected < 0 ? "" : "    ·    " + T("sm.selected") + " " + (selected + 1));
        overlay.Cursor = idle ? Cursors.Cross : Cursors.Arrow;
    }
    void ChooseTool(bool ignore)
    {
        drawExclude = ignore;
        foreach (var button in new[] { include, exclude })
        {
            bool chosen = (button == exclude) == ignore;
            button.Background = BrushOf(chosen ? "Soft" : "Surface");
            button.Foreground = BrushOf(chosen ? "Accent" : "Ink");
            button.BorderBrush = BrushOf(chosen ? "Accent" : "Line");
        }
        UpdateTools();
    }
    void Resize()
    {
        if (image.Source is not BitmapSource frame || stage.ActualWidth <= 0 || stage.ActualHeight <= 0) return;
        double scale = Math.Min(stage.ActualWidth / frame.PixelWidth, stage.ActualHeight / frame.PixelHeight);
        image.Width = overlay.Width = frame.PixelWidth * scale;
        image.Height = overlay.Height = frame.PixelHeight * scale;
        Draw();
    }
    Point Normal(MouseEventArgs e)
    {
        var p = e.GetPosition(overlay);
        return new Point(Math.Clamp(p.X / Math.Max(1, overlay.ActualWidth), 0, 1), Math.Clamp(p.Y / Math.Max(1, overlay.ActualHeight), 0, 1));
    }
    void Begin(object sender, MouseButtonEventArgs e)
    {
        if (mode != Exercise.Preview || image.Source == null) return;
        start = cursor = Normal(e);
        overlay.CaptureMouse();
        e.Handled = true;
    }
    void Move(object sender, MouseEventArgs e)
    {
        if (start == null) return;
        cursor = Normal(e);
        Draw();
    }
    void End(object sender, MouseButtonEventArgs e)
    {
        if (start is not Point p) return;
        var q = Normal(e);
        var rect = new Rect(p, q);
        overlay.ReleaseMouseCapture();
        if (rect.Width < .012 || rect.Height < .012)
        {
            selected = options.Regions.FindLastIndex(r => new Rect(r.X, r.Y, r.Width, r.Height).Contains(q));
            UpdateTools(); Draw(); return;
        }
        if (options.Regions.Count >= 32) { ShowResult("sm.tooMany", true); return; }
        Edit(() => options.Regions.Add(new SmartRegion(rect.X, rect.Y, rect.Width, rect.Height, drawExclude)));
    }
    void Edit(Action action)
    {
        action();
        selected = options.Regions.Count - 1;
        options.Calibration = Array.Empty<double>();
        Stop("sm.newArea");
        if (!SmartDetector.HasArea(options.Regions)) ShowResult("sm.areaError", true);
    }
    void Draw()
    {
        overlay.Children.Clear();
        double w = overlay.Width, h = overlay.Height;
        if (!double.IsFinite(w) || !double.IsFinite(h) || image.Source == null) return;
        void Box(Rect r, SolidColorBrush color, bool highlight, int number)
        {
            var fill = color.Color;
            fill.A = (byte)(number < 0 ? 88 : 35);
            var shape = new Rectangle { Width = r.Width * w, Height = r.Height * h, Stroke = color, Fill = new SolidColorBrush(fill),
                StrokeThickness = number < 0 ? 1 : highlight ? 3 : 1.7, IsHitTestVisible = false };
            Canvas.SetLeft(shape, r.X * w); Canvas.SetTop(shape, r.Y * h); overlay.Children.Add(shape);
            if (number < 1) return;
            var label = Text(number.ToString(), 12, true);
            label.Foreground = BrushOf("Preview");
            var badge = new Border { Background = color, Child = label, CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 1, 4, 1), IsHitTestVisible = false };
            Canvas.SetLeft(badge, Math.Max(0, Math.Min(w - 23, r.X * w)));
            Canvas.SetTop(badge, Math.Max(0, Math.Min(h - 19, r.Y * h)));
            overlay.Children.Add(badge);
        }
        if (lastResult != null)
            foreach (int cell in lastResult.Tiles) Box(new Rect(cell % 8 / 8d, cell / 8 / 6d, 1d / 8, 1d / 6), changed, false, -1);
        for (int i = 0; i < options.Regions.Count; i++)
        {
            var r = options.Regions[i];
            Box(new Rect(r.X, r.Y, r.Width, r.Height), r.Exclude ? orange : blue, selected == i, i + 1);
        }
        if (start is Point a && cursor is Point b) Box(new Rect(a, b), drawExclude ? orange : blue, true, 0);
    }
}
