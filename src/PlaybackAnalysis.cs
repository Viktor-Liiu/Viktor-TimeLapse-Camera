using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using static Viktor.UI;

namespace Viktor;

public sealed partial class PlaybackPage
{
    readonly ComboBox metric = new(), playMode = new();
    readonly List<TextBlock> tickLabels = new();
    readonly TextBlock analysisStatus = Text("", 12, false, "Muted");
    readonly Brush[] dayRamp = new Brush[5];
    readonly Brush[] levels = new Brush[5];
    Dictionary<DateTime, DayStats> calendarStats = new();
    List<PhotoPoint> analysis = new();
    double[] coveredUntil = Array.Empty<double>();
    double longestInterval;
    int[] changes = Array.Empty<int>();
    double axisStart, axisLength = 86400;
    CancellationTokenSource? dayWork, calendarWork;
    Button fitAxis = null!, prevChange = null!, nextChange = null!, pinButton = null!;
    readonly Image referenceImage = new() { Stretch = Stretch.Uniform, ClipToBounds = true }, hoverImage = new() { Height = 80, Stretch = Stretch.Uniform };
    readonly TextBlock referenceTitle = Text("", 12, true), hoverTime = Text("", 12, true), hoverScore = Text("", 12);
    Border referencePane = null!, hoverPanel = null!;
    Shot? pinned;
    int pinTicket, hoverTicket, hoverIndex = -1;
    readonly DispatcherTimer hoverDelay = new() { Interval = TimeSpan.FromMilliseconds(110) };
    bool hoverDecoding;
    double calendarMax;

    static SolidColorBrush ColorBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }
    FrameworkElement CalendarTools()
    {
        string[] colors = UI.Dark
            ? new[] { "#172C46", "#214261", "#26587B", "#276A98", "#1479B6" }
            : new[] { "#F2F6FA", "#E0EFFB", "#BCDEF5", "#377CA9", "#145980" };
        for (int i = 0; i < colors.Length; i++) dayRamp[i] = ColorBrush(colors[i]);
        string[] timelineColors = UI.Dark
            ? new[] { "#36485D", "#6985A1", "#98C9E9", "#388ACB", "#FFA866" }
            : new[] { "#DCE2E9", "#8EA1B4", "#A3D8F8", "#267BBD", "#D46A24" };
        for (int i = 0; i < timelineColors.Length; i++) levels[i] = ColorBrush(timelineColors[i]);
        metric.ItemsSource = new[] { "pb.countHeat", "pb.activityHeat", "pb.hoursHeat", "pb.spaceHeat" }.Select(T).ToArray();
        metric.SelectedIndex = 0;
        metric.SelectionChanged += (_, _) => ReloadMonth();
        var key = new StackPanel { Orientation = Orientation.Horizontal };
        key.Children.Add(Text(T("pb.low"), 11, false, "Muted"));
        foreach (var brush in dayRamp)
            key.Children.Add(new Border { Width = 15, Height = 8, Margin = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(2), Background = brush });
        var high = Text(T("pb.high"), 11, false, "Muted");
        high.Margin = new Thickness(4, 0, 0, 0); key.Children.Add(high);
        return Stack(5, Field("pb.calendarHeat", metric), key);
    }

    void ReloadMonth()
    {
        calendarMax = calendarStats.Where(entry => entry.Key.Year == month.Year && entry.Key.Month == month.Month)
            .Select(entry => MetricValue(entry.Value)).DefaultIfEmpty(0).Max();
        DrawMonth();
    }
    double MetricValue(DayStats stats) => metric.SelectedIndex switch
    {
        1 => stats.Activity, 2 => stats.Hours, 3 => stats.Bytes, _ => stats.Photos
    };
    int CalendarLevel(DateTime date)
    {
        if (!calendarStats.TryGetValue(date, out var s) || calendarMax <= 0) return 0;
        double value = MetricValue(s);
        return value <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(4 * Math.Sqrt(value / calendarMax)), 1, 4);
    }
    Brush CalendarFill(DateTime date, bool selected) =>
        selected ? BrushOf("Fill") : calendarStats.ContainsKey(date) ? dayRamp[CalendarLevel(date)] : Brushes.Transparent;
    string CalendarTip(DateTime date)
    {
        var caption = date.ToString("D", culture);
        if (!calendarStats.TryGetValue(date, out var s)) return caption;
        return caption + "\n" + T("pb.countHeat") + $"  {s.Photos:N0}\n" + T("pb.activityHeat") + $"  {s.Activity:0.#}%\n" +
            T("pb.hoursHeat") + $"  {s.Hours:0.##} h\n" + T("pb.spaceHeat") + "  " + Hub.Size(s.Bytes);
    }
    static void Cancel(ref CancellationTokenSource? cts)
    {
        cts?.Cancel(); cts?.Dispose(); cts = null;
    }
    void EndAnalysis()
    {
        Cancel(ref dayWork); Cancel(ref calendarWork); HideHover();
    }
    void ResetDayAnalysis()
    {
        Cancel(ref dayWork); dayWork = new();
        analysis.Clear(); changes = Array.Empty<int>(); coveredUntil = Array.Empty<double>(); longestInterval = 0;
        Status("");
        HideHover(); SetAxis(0, 86400);
    }
    async Task<List<DateTime>> CalendarDaysAsync(string archive, string key, bool rescan=false)
    {
        Cancel(ref calendarWork); calendarWork = new();
        var token = calendarWork.Token;
        var stats = await ArchiveIndex.SummaryAsync(archive, key, token);
        token.ThrowIfCancellationRequested();
        calendarStats = stats.GroupBy(s => s.Day.Date).ToDictionary(g => g.Key, g => g.First());
        var found = calendarStats.Where(s => s.Value.Photos > 0).Select(s => s.Key).ToHashSet();
        if (rescan || found.Count == 0)
        {
            var extraDays = await Task.Run(() => Hub.CalendarDays(archive,key,token), token);
            token.ThrowIfCancellationRequested();
            found.UnionWith(extraDays);
        }
        return found.ToList();
    }
    internal async Task UpdateCalendarAsync()
    {
        if(stopped)return;
        var ticket=refreshId;
        var stats=await ArchiveIndex.SummaryAsync(Hub.Root,KeyFilter);
        if(stopped||ticket!=refreshId||ArchiveIndex.LastError!="")return;
        calendarStats=stats.ToDictionary(s=>s.Day.Date);
        days=stats.Where(s=>s.Photos>0).Select(s=>s.Day.Date).ToHashSet();
        ReloadMonth();
    }
    async void ChangeCamera()
    {
        int ticket = ++refreshId;
        calendarStats.Clear(); days.Clear(); ReloadMonth(); LoadDay();
        try
        {
            var found = await CalendarDaysAsync(Hub.Root, KeyFilter);
            if (ticket != refreshId || stopped) return;
            days = found.ToHashSet(); ReloadMonth();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ticket == refreshId) Status(T("pb.analysisError") + "  " + ex.Message); }
    }
    static Task<List<PhotoPoint>> DayPointsAsync(string archive, DateTime date, string key, CancellationToken token) =>
        ArchiveIndex.DayAsync(archive, date, key, token);
    async void AnalyzeDayAsync(int ticket, DateTime date, string key, CancellationToken token)
    {
        string archive = Hub.Root;
        Status(T("pb.indexing"));
        try
        {
            var progress = new Progress<int>(percent =>
            {
                if (ticket == requestId && !token.IsCancellationRequested) Status(T("pb.indexing") + $"  {percent}%");
            });
            await ArchiveIndex.AnalyzeAsync(archive, date, key, progress, token);
            var updated = await DayPointsAsync(archive, date, key, token);
            if (ticket != requestId || stopped || token.IsCancellationRequested) return;
            // The archive may have grown during analysis. Keep the current playback sequence stable.
            var matches = updated.ToDictionary(p => p.Shot.Path, StringComparer.OrdinalIgnoreCase);
            ApplyPoints(shots.Select(s => matches.TryGetValue(s.Path, out var p) ? p : new PhotoPoint(s, null, false)).ToList());
            Status(analysis.Any(p => p.Score == null) ? T("pb.unscored") : "");
            SyncActions(shots.Count > 0); SetPlayInterval(); DrawTrack();
            var summary = await ArchiveIndex.SummaryAsync(archive, key, token);
            if (ticket != requestId || stopped) return;
            calendarStats = summary.ToDictionary(s => s.Day.Date); days.UnionWith(calendarStats.Where(x => x.Value.Photos > 0).Select(x => x.Key)); ReloadMonth();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ticket == requestId && !stopped) Status(T("pb.analysisError") + "  " + ex.Message); }
    }
    void ApplyPoints(List<PhotoPoint> points)
    {
        analysis = points;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jumps = new List<int>();
        for (int i = 0; i < points.Count; i++)
        {
            bool first = seen.Add(points[i].Shot.CameraKey);
            if (!first && points[i].Changed && points[i].Score.HasValue) jumps.Add(i);
        }
        changes = jumps.ToArray();
        coveredUntil = points.Select(p => p.Shot.Time.TimeOfDay.TotalSeconds).ToArray();
        longestInterval = 0;
        foreach (var group in Enumerable.Range(0, points.Count).GroupBy(i => points[i].Shot.CameraKey))
        {
            int[] sequence = group.ToArray();
            if (sequence.Length < 2) continue;
            var intervals = sequence.Zip(sequence.Skip(1), (a, b) => (points[b].Shot.Time - points[a].Shot.Time).TotalSeconds)
                .Where(seconds => seconds > 0).Order().ToArray();
            if (intervals.Length == 0) continue;
            double typical = intervals.Length < 3
                ? Hub.Cameras.FirstOrDefault(c => c.Key == group.Key)?.Seconds ?? 60
                : intervals[(intervals.Length - 1) / 2];
            double tolerance = Math.Clamp(typical * 1.8, 1, 7200);
            for (int j = 1; j < sequence.Length; j++)
            {
                int a = sequence[j - 1], b = sequence[j];
                double gap = (points[b].Shot.Time - points[a].Shot.Time).TotalSeconds;
                if (gap <= tolerance)
                {
                    coveredUntil[a] = points[b].Shot.Time.TimeOfDay.TotalSeconds;
                    longestInterval = Math.Max(longestInterval, gap);
                }
            }
        }
    }
    void Status(string text)
    {
        analysisStatus.Text = text;
        analysisStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    int ChangeIndex(int direction)
    {
        int cut = Array.BinarySearch(changes, index);
        int slot = cut >= 0 ? cut + direction : direction > 0 ? ~cut : ~cut - 1;
        return slot >= 0 && slot < changes.Length ? changes[slot] : -1;
    }
    void JumpChange(int direction)
    {
        Pause();
        int i = ChangeIndex(direction);
        if (i >= 0) Display(i);
    }
    void AdvancePlayback()
    {
        int position = index + 1;
        if (playMode.SelectedIndex == 1)
            while (position < shots.Count && position < analysis.Count && analysis[position].Score.HasValue && !analysis[position].Changed) position++;
        if (position >= shots.Count) { Pause(); return; }
        Display(position);
    }
    void SetPlayInterval()
    {
        double fps = rates[Math.Max(0, speed.SelectedIndex)];
        double interval = 1 / fps;
        if (playMode.SelectedIndex == 2 && index >= 0 && index < analysis.Count && analysis[index].Score.HasValue)
            interval *= analysis[index].Changed ? 2.5 : .4;
        timer.Interval = TimeSpan.FromSeconds(Math.Clamp(interval, .025, 3));
    }
    FrameworkElement AnalysisTools()
    {
        var panel = new Grid { Margin = new Thickness(0, 9, 0, 0) };
        panel.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new());
        panel.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var jump = new StackPanel { Orientation = Orientation.Horizontal };
        prevChange = Icon("\uE892", "pb.prevChange", () => JumpChange(-1));
        nextChange = Icon("\uE893", "pb.nextChange", () => JumpChange(1));
        var label = Text(T("pb.changes"), 12, true);
        label.Margin = new Thickness(5, 0, 5, 0);
        jump.Children.Add(prevChange); jump.Children.Add(label); jump.Children.Add(nextChange);
        Add(panel, jump, 0);
        playMode.ItemsSource = new[] { "pb.allFrames", "pb.skipSimilar", "pb.adaptive" }.Select(T).ToArray();
        playMode.SelectedIndex = 0;
        playMode.ToolTip = T("pb.modeHint");
        playMode.SelectionChanged += (_, _) => SetPlayInterval();
        playMode.Margin = new Thickness(8, 0, 8, 0);
        Add(panel, playMode, 0, 1);
        pinButton = Btn(T("pb.compare"), ToggleComparison);
        pinButton.ToolTip = T("pb.compareTip");
        Add(panel, pinButton, 0, 2);
        return panel;
    }
    void SyncActions(bool available)
    {
        prevChange.IsEnabled = available && ChangeIndex(-1) != -1;
        nextChange.IsEnabled = available && ChangeIndex(1) != -1;
        playMode.IsEnabled = available;
        pinButton.IsEnabled = available || pinned != null;
    }

    void ConfigureComparison()
    {
        stage.ColumnDefinitions.Add(new() { Width = new GridLength(0) });
        stage.ColumnDefinitions.Add(new());
        foreach (UIElement child in stage.Children) SetColumn(child, 1);
        viewport.ClipToBounds = true;
        referenceTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        referenceTitle.TextWrapping = TextWrapping.NoWrap;
        referenceTitle.Foreground = Brushes.White;
        var tag = new Border { Child = referenceTitle, Background = ColorBrush("#B0091829"), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        var panel = new Grid { ClipToBounds = true };
        panel.Children.Add(referenceImage); panel.Children.Add(tag);
        referencePane = new Border { Child = panel, BorderBrush = BrushOf("Line"), BorderThickness = new Thickness(0, 0, 2, 0),
            Visibility = Visibility.Collapsed, Background = BrushOf("Preview") };
        Add(stage, referencePane, 0);
        hoverDelay.Tick += (_, _) => { hoverDelay.Stop(); LoadHover(); };
        hoverTime.Foreground = hoverScore.Foreground = Brushes.White;
        hoverTime.TextWrapping = TextWrapping.NoWrap;
        hoverScore.TextWrapping = TextWrapping.NoWrap;
        hoverPanel = new Border { Child = Stack(3, hoverImage, hoverTime, hoverScore), Background = ColorBrush("#F212263B"),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(7), VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        SetColumnSpan(hoverPanel, 2); stage.Children.Add(hoverPanel);
    }
    async void ToggleComparison()
    {
        Pause();
        if (pinned != null) { ClearComparison(); return; }
        if (shots.Count == 0) return;
        var shot = shots[index]; int ticket = ++pinTicket;
        pinned = shot;
        pinButton.Content = T("pb.endCompare");
        stage.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        referencePane.Visibility = Visibility.Visible;
        referenceTitle.Text = "A  " + shot.Time.ToString("yyyy-MM-dd HH:mm:ss") + "  ·  " +
            (Hub.Cameras.FirstOrDefault(c => c.Key == shot.CameraKey)?.Name ?? shot.CameraKey);
        info.Text = "B  " + info.Text;
        try
        {
            var bitmap = await DecodeAsync(shot.Path, 1440, default);
            if (pinTicket == ticket) referenceImage.Source = bitmap;
        }
        catch { if (pinTicket == ticket) referenceTitle.Text = "A  " + T("pb.missing"); }
    }
    void ClearComparison()
    {
        pinTicket++; pinned = null;
        referenceImage.Source = null; referencePane.Visibility = Visibility.Collapsed;
        stage.ColumnDefinitions[0].Width = new GridLength(0);
        pinButton.Content = T("pb.compare");
        if (info.Text.StartsWith("B  ", StringComparison.Ordinal)) info.Text = info.Text[3..];
    }

    FrameworkElement TimelineTools()
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Button Small(string symbol, string tip, Action click)
        {
            var b = Btn(symbol, click); b.Padding = new Thickness(4, 1, 4, 1);
            b.MinHeight = 22; b.MinWidth = 24; b.Margin = new Thickness(2, 0, 0, 0); b.ToolTip = T(tip); return b;
        }
        buttons.Children.Add(Small("‹", "pb.panLeft", () => SetAxis(axisStart - axisLength / 2, axisLength)));
        buttons.Children.Add(Small("−", "pb.axisLess", () => ZoomAxis(.5, .5)));
        fitAxis = Small("24 h", "pb.axisReset", () => SetAxis(0, 86400));
        buttons.Children.Add(fitAxis);
        buttons.Children.Add(Small("+", "pb.axisMore", () => ZoomAxis(2, .5)));
        buttons.Children.Add(Small("›", "pb.panRight", () => SetAxis(axisStart + axisLength / 2, axisLength)));
        DockPanel.SetDock(buttons, Dock.Right); row.Children.Add(buttons);
        var legend = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (level, text) in new[] { (0,"pb.gap"), (2,"pb.quiet"), (3,"pb.changed"), (4,"pb.peak") })
        {
            legend.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = levels[level], Margin = new Thickness(0, 0, 3, 0) });
            var t = Text(T(text), 11, false, "Muted"); t.Margin = new Thickness(0, 0, 7, 0); legend.Children.Add(t);
        }
        row.Children.Add(legend);
        Status("");
        var wrap = Stack(2, row, analysisStatus);

        return wrap;
    }
    double AxisAt(double x) => axisStart + axisLength * Math.Clamp((x - 6) / Math.Max(1, scrubber.ActualWidth - 12), 0, 1);
    void ZoomAxis(double factor, double anchor)
    {
        double length = Math.Clamp(axisLength / factor, 4, 86400);
        SetAxis(axisStart + anchor * (axisLength - length), length);
    }
    void TimelineWheel(MouseWheelEventArgs e)
    {
        double fraction = Math.Clamp((e.GetPosition(scrubber).X - 6) / Math.Max(1, scrubber.ActualWidth - 12), 0, 1);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SetAxis(axisStart - Math.Sign(e.Delta) * axisLength / 4, axisLength);
        else ZoomAxis(e.Delta > 0 ? 2 : .5, fraction);
        HideHover(); e.Handled = true;
    }
    void SetAxis(double start, double length)
    {
        axisLength = Math.Clamp(length, 4, 86400); axisStart = Math.Clamp(start, 0, 86400 - axisLength);
        bool old = syncing; syncing = true;
        scrubber.Minimum = 0; scrubber.Maximum = 86400;
        scrubber.Minimum = axisStart; scrubber.Maximum = axisStart + axisLength;
        if (index >= 0 && index < shots.Count) scrubber.Value = Math.Clamp(shots[index].Time.TimeOfDay.TotalSeconds, scrubber.Minimum, scrubber.Maximum);
        syncing = old;
        for (int i = 0; i < tickLabels.Count; i++) tickLabels[i].Text = AxisLabel(axisStart + axisLength * i / 4);
        fitAxis.Content = axisLength >= 3600 ? $"{axisLength / 3600:0.#} h" : axisLength >= 60 ? $"{axisLength / 60:0.#} min" : $"{axisLength:0} s";
        DrawTrack();
    }
    string AxisLabel(double seconds) => seconds >= 86400 ? axisLength < 600 ? "24:00:00" : "24:00" :
        TimeSpan.FromSeconds(seconds).ToString(axisLength < 600 ? @"hh\:mm\:ss" : @"hh\:mm", CultureInfo.InvariantCulture);
    void FollowTime(double seconds)
    {
        if (seconds < axisStart || seconds > axisStart + axisLength) SetAxis(seconds - axisLength / 2, axisLength);
    }
    int LowerBound(double seconds)
    {
        int low = 0, high = shots.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (shots[mid].Time.TimeOfDay.TotalSeconds < seconds) low = mid + 1; else high = mid;
        }
        return low;
    }
    int Heat(int i)
    {
        if (i >= analysis.Count || analysis[i].Score is not double score) return 1;
        if (!analysis[i].Changed || score <= 0) return 2;
        return score >= 12 ? 4 : 3;
    }
    void PaintTimeline()
    {
        coverage.Children.Clear();
        int width = (int)coverage.ActualWidth;
        if (width <= 0) return;
        var bins = new byte[width];
        for (int i = LowerBound(axisStart - longestInterval); i < shots.Count; i++)
        {
            double offset = shots[i].Time.TimeOfDay.TotalSeconds - axisStart;
            if (offset > axisLength) break;
            double end = i < coveredUntil.Length ? coveredUntil[i] - axisStart : offset;
            if (end < 0) continue;
            int x = Math.Clamp((int)(offset * width / axisLength), 0, width - 1);
            int until = Math.Clamp((int)Math.Ceiling(end * width / axisLength), x + 1, width);
            int heat = Heat(i);
            for (; x < until; x++) bins[x] = (byte)Math.Max(bins[x], heat);
        }
        // One DrawingVisual-backed shape for the whole rail. Empty bins remain gray.
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            for (int x = 0; x < width;)
            {
                int start = x; byte category = bins[x++];
                while (x < width && bins[x] == category) x++;
                dc.DrawRectangle(levels[category], null, new Rect(start, 3, x - start, 9));
            }
            if (setStart || setEnd)
            {
                double x0 = Math.Clamp((marks[0].TotalSeconds - axisStart) / axisLength, 0, 1) * width;
                double x1 = Math.Clamp((marks[1].TotalSeconds - axisStart) / axisLength, 0, 1) * width;
                if (x1 > x0) dc.DrawRectangle(BrushOf("Accent"), null, new Rect(x0, 14, x1 - x0, 2));
            }
        }
        drawing.Freeze();
        var brush = new DrawingBrush(drawing) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, 16), Stretch = Stretch.Fill };
        brush.Freeze();
        coverage.Children.Add(new Rectangle { Width = width, Height = 16, Fill = brush, IsHitTestVisible = false });
    }
    void HoverAt(double x)
    {
        if (shots.Count == 0 || scrubber.ActualWidth <= 12) return;
        double time = AxisAt(x);
        int near = LowerBound(time);
        if (near == shots.Count || near > 0 && time - shots[near - 1].Time.TimeOfDay.TotalSeconds <= shots[near].Time.TimeOfDay.TotalSeconds - time) near--;
        double delta = Math.Abs(shots[near].Time.TimeOfDay.TotalSeconds - time);
        bool gap = delta > Math.Max(.5, axisLength / Math.Max(1, scrubber.ActualWidth - 12));
        if (gap)
        {
            for (int i = LowerBound(time) - 1; i >= 0 && i < coveredUntil.Length; i--)
            {
                if (time - shots[i].Time.TimeOfDay.TotalSeconds > longestInterval) break;
                if (coveredUntil[i] >= time) { gap = false; break; }
            }
        }
        hoverPanel.Visibility = Visibility.Visible;
        hoverPanel.Margin = new Thickness(Math.Clamp(x - 70, 0, Math.Max(0, stage.ActualWidth - 180)), 0, 0, 7);
        hoverTime.Text = gap ? AxisLabel(time) + "  ·  " + T("pb.gap") : shots[near].Time.ToString("HH:mm:ss");
        hoverScore.Text = (gap ? shots[near].Time.ToString("HH:mm:ss") + "  ·  " : "") +
            (near < analysis.Count && analysis[near].Score is double score ? T("pb.score") + $" {score:0.##}%" : T("pb.unscored"));
        if (hoverIndex == near) return;
        hoverIndex = near; hoverTicket++; hoverImage.Source = null;
        hoverDelay.Stop(); hoverDelay.Start();
    }
    async void LoadHover()
    {
        if (hoverDecoding || hoverIndex < 0 || hoverIndex >= shots.Count) return;
        hoverDecoding = true;
        int ticket = hoverTicket;
        string path = shots[hoverIndex].Path;
        try
        {
            var src = await DecodeAsync(path, 184, dayWork?.Token ?? default);
            if (ticket == hoverTicket) hoverImage.Source = src;
        }
        catch { if (ticket == hoverTicket) hoverImage.Source = null; }
        finally
        {
            hoverDecoding = false;
            if (ticket != hoverTicket && hoverIndex >= 0 && !stopped) { hoverDelay.Stop(); hoverDelay.Start(); }
        }
    }
    void HideHover()
    {
        hoverDelay.Stop(); hoverTicket++; hoverIndex = -1;
        if (hoverPanel == null) return;
        hoverImage.Source = null; hoverPanel.Visibility = Visibility.Collapsed;
    }
}
