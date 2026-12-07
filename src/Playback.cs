using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using static Viktor.UI;

namespace Viktor;

public sealed class PlaybackPage : Grid
{
    readonly Action<DateTime, DateTime, string> export;
    readonly ComboBox cameras = new(), speed = new();
    readonly List<string> keys = new();
    readonly UniformGrid dates = new() { Columns = 7, Rows = 7 };
    readonly TextBlock monthLabel = Text("", 14, true), dayLabel = Text("", 15, true),
        countLabel = Text("", 12, false, "Muted"),
        message = Text("", 14), info = Text("", 12, true), zoomLabel = Text("", 12, true);
    readonly TextBox clockLabel = new() { Width = 100, MaxLength = 8, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Image picture = new() { Stretch = Stretch.Uniform };
    readonly Grid body = new(), player = new(), stage = new(), viewport = new();
    readonly Canvas coverage = new() { Height = 16, ClipToBounds = true };
    readonly Slider scrubber = new() { Minimum = 0, Maximum = 86400, IsMoveToPointEnabled = true };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly ScaleTransform scale = new();
    readonly TranslateTransform pan = new();
    readonly Button play, previous, next, save, makeMovie, markIn, markOut, clearMarks, earlierDay, laterDay;
    readonly int[] rates = { 1, 2, 5, 10, 15, 24, 30 };
    readonly List<TimeSpan> marks = new() { TimeSpan.Zero, TimeSpan.FromDays(1) - TimeSpan.FromTicks(1) };
    readonly FontFamily glyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    readonly CultureInfo culture = CultureInfo.CurrentCulture;
    DateTime day = DateTime.Today, month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    HashSet<DateTime> days = new();
    List<Shot> shots = new();
    int index, requestId, frameId, refreshId;
    bool syncing, decoding, setStart, setEnd, stopped, scrubbing;
    string? root;
    Window? fullScreen;
    Point? drag;

    public PlaybackPage(Action<DateTime, DateTime, string> export)
    {
        this.export = export;
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Icon("\uE72C", "pb.refresh", Refresh));
        save = Btn(T("pb.copy"), SaveCopy);
        save.Margin = new Thickness(8, 0, 8, 0);
        actions.Children.Add(save);
        makeMovie = Btn(T("pb.movie"), ExportRange, true);
        actions.Children.Add(makeMovie);
        DockPanel.SetDock(actions, Dock.Right);
        heading.Children.Add(actions);
        heading.Children.Add(Text(T("pb.title"), 28, true));
        Children.Add(heading);
        body.ColumnDefinitions.Add(new() { Width = new GridLength(252) });
        body.ColumnDefinitions.Add(new() { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new());
        body.MinHeight = 446;
        Add(this, body, 1);
        var nav = new StackPanel();
        nav.Children.Add(Text(T("pb.camera"), 13, true));
        cameras.Margin = new Thickness(0, 7, 0, 11);
        cameras.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        cameras.SelectionChanged += (_, _) => { if (!syncing) LoadDay(); };
        nav.Children.Add(cameras);
        var months = new DockPanel();
        var back = Icon("\uE76B", "pb.lastmonth", () => { month = month.AddMonths(-1); DrawMonth(); });
        var forward = Icon("\uE76C", "pb.nextmonth", () => { month = month.AddMonths(1); DrawMonth(); });
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(forward, Dock.Right);
        months.Children.Add(back);
        months.Children.Add(forward);
        monthLabel.VerticalAlignment = VerticalAlignment.Center;
        monthLabel.TextAlignment = TextAlignment.Center;
        months.Children.Add(monthLabel);
        nav.Children.Add(months);
        dates.Margin = new Thickness(0, 4, 0, 6);
        dates.Height = 189;
        nav.Children.Add(dates);
        var legend = new DockPanel();
        var dot = new Ellipse { Width = 6, Height = 6, Fill = BrushOf("Accent"), Margin = new Thickness(7, 0, 7, 0) };
        legend.Children.Add(dot);
        legend.Children.Add(Text(T("pb.available"), 12, false, "Muted"));
        nav.Children.Add(legend);
        var side = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(nav, Dock.Top);
        side.Children.Add(nav);
        var selectedDay = new StackPanel();
        selectedDay.Children.Add(new Border { Background = BrushOf("Line"), Height = 1, Margin = new Thickness(0, 10, 0, 10) });
        selectedDay.Children.Add(dayLabel);
        countLabel.Margin = new Thickness(0, 4, 0, 0);
        selectedDay.Children.Add(countLabel);
        var dayNavigation = new DockPanel { Margin = new Thickness(0, 11, 0, 0) };
        earlierDay = Icon("\uE76B", "pb.earlier", () => PickDay(days.Where(d => d < day).DefaultIfEmpty(day).Max()));
        laterDay = Icon("\uE76C", "pb.later", () => PickDay(days.Where(d => d > day).DefaultIfEmpty(day).Min()));
        DockPanel.SetDock(laterDay, Dock.Right);
        dayNavigation.Children.Add(earlierDay);
        dayNavigation.Children.Add(laterDay);
        var today = Btn(T("pb.today"), () => PickDay(DateTime.Today));
        today.Margin = new Thickness(6, 0, 6, 0);
        dayNavigation.Children.Add(today);
        selectedDay.Children.Add(dayNavigation);
        DockPanel.SetDock(selectedDay, Dock.Bottom);
        side.Children.Add(selectedDay);
        var navCard = Card(side, 14);
        navCard.Margin = new Thickness(0);
        body.Children.Add(navCard);
        player.RowDefinitions.Add(new());
        for (int i = 0; i < 3; i++) player.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var playerCard = Card(player, 14);
        playerCard.Margin = new Thickness(0);
        Add(body, playerCard, 0, 2);
        playerHost = playerCard;
        SetupStage();

        var track = new StackPanel { Margin = new Thickness(0, 14, 0, 10) };
        var rail = new Grid();
        coverage.Margin = new Thickness(6, 0, 6, 0);
        coverage.SizeChanged += (_, _) => DrawTrack();
        rail.Children.Add(new Border { Background = BrushOf("Line"), VerticalAlignment = VerticalAlignment.Center, Height = 4,
            Margin = new Thickness(6, 0, 6, 0), CornerRadius = new CornerRadius(2) });
        rail.Children.Add(coverage);
        scrubber.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
              <Grid Height="22" Background="Transparent">
                <Track x:Name="PART_Track" Focusable="False">
                  <Track.Thumb>
                    <Thumb Width="12" Cursor="Hand">
                      <Thumb.Template>
                        <ControlTemplate TargetType="Thumb">
                          <Border CornerRadius="5" Background="{DynamicResource Fill}" BorderBrush="{DynamicResource Surface}" BorderThickness="1.5"/>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                </Track>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="PART_Track" Property="Opacity" Value=".45"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        scrubber.Background = Brushes.Transparent;
        scrubber.Foreground = BrushOf("Accent");
        scrubber.ValueChanged += (_, _) => { if (!syncing) Seek(scrubber.Value); };
        scrubber.PreviewMouseLeftButtonDown += (_, e) =>
        {
            Pause();
            scrubbing = true;
            scrubber.CaptureMouse();
            MoveTo(e.GetPosition(scrubber).X);
            e.Handled = true;
        };
        scrubber.PreviewMouseMove += (_, e) => { if (scrubbing) MoveTo(e.GetPosition(scrubber).X); };
        scrubber.PreviewMouseLeftButtonUp += (_, e) => { scrubber.ReleaseMouseCapture(); e.Handled = true; };
        scrubber.LostMouseCapture += (_, _) => EndScrubbing();
        AutomationProperties.SetName(scrubber, T("pb.title"));
        rail.Children.Add(scrubber);
        track.Children.Add(rail);
        var ticks = new Grid();
        for (int i = 0; i < 8; i++) ticks.ColumnDefinitions.Add(new());
        for (int i = 0; i <= 4; i++)
        {
            var tick = Text($"{6 * i:00}:00", 11, false, "Muted");
            tick.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            SetColumnSpan(tick, i == 0 || i == 4 ? 1 : 2);
            Add(ticks, tick, 0, Math.Max(0, i * 2 - 1));
        }
        track.Children.Add(ticks);
        Add(player, track, 1);

        var controls = new DockPanel();
        var transport = new StackPanel { Orientation = Orientation.Horizontal };
        previous = Icon("\uE892", "pb.prev", () => Step(-1));
        next = Icon("\uE893", "pb.next", () => Step(1));
        play = Icon("\uE768", "pb.play", TogglePlay, true);
        play.Margin = new Thickness(6, 0, 6, 0);
        play.Width = 44;
        transport.Children.Add(previous);
        transport.Children.Add(play);
        transport.Children.Add(next);
        controls.Children.Add(transport);
        speed.Width = 90;
        speed.ItemsSource = rates.Select(r => r + " fps").ToList();
        speed.SelectedIndex = 2;
        speed.ToolTip = T("pb.speed");
        speed.SelectionChanged += (_, _) => timer.Interval = TimeSpan.FromSeconds(1.0 / rates[Math.Max(0, speed.SelectedIndex)]);
        DockPanel.SetDock(speed, Dock.Right);
        controls.Children.Add(speed);
        clockLabel.VerticalAlignment = VerticalAlignment.Center;
        clockLabel.HorizontalAlignment = HorizontalAlignment.Center;
        clockLabel.ToolTip = T("pb.jump");
        clockLabel.GotKeyboardFocus += (_, _) => { Pause(); clockLabel.SelectAll(); };
        clockLabel.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (DateTime.TryParseExact(clockLabel.Text.Trim(), new[] { "H:mm", "H:mm:ss" }, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time)) Seek(time.TimeOfDay.TotalSeconds);
            stage.Focus();
            e.Handled = true;
        };
        clockLabel.LostKeyboardFocus += (_, _) => { if (shots.Count > 0) clockLabel.Text = shots[index].Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture); };
        controls.Children.Add(clockLabel);
        Add(player, controls, 2);
        var range = new Grid { Margin = new Thickness(0, 13, 0, 0) };
        range.ColumnDefinitions.Add(new());
        range.ColumnDefinitions.Add(new());
        range.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        markIn = Btn("", () => Mark(0));
        markOut = Btn("", () => Mark(1));
        clearMarks = Icon("\uE777", "pb.reset", ResetMarks);
        markIn.ToolTip = T("pb.intip");
        markOut.ToolTip = T("pb.outtip");
        markIn.Margin = markOut.Margin = new Thickness(0, 0, 6, 0);
        range.Children.Add(markIn);
        Add(range, markOut, 0, 1);
        Add(range, clearMarks, 0, 2);
        Add(player, range, 3);
        timer.Tick += (_, _) =>
        {
            if (decoding) return;
            if (index + 1 >= shots.Count) Pause();
            else Display(index + 1);
        };
        PreviewKeyDown += OnKey;
        DrawMonth();
        ResetMarks();
        SetAvailable(false);
        message.Text = T("pb.empty");
    }

    readonly Border playerHost;
    static void Add(Grid panel, UIElement child, int row, int column = 0)
    {
        SetRow(child, row);
        SetColumn(child, column);
        panel.Children.Add(child);
    }
    Button Icon(string glyph, string key, Action action, bool primary = false)
    {
        var b = Btn(glyph, action, primary);
        b.FontFamily = glyphFont;
        b.FontSize = 14;
        b.Width = 32;
        b.Height = 32;
        b.MinWidth = 0;
        b.MinHeight = 0;
        b.Margin = b.Padding = new Thickness(0);
        b.ToolTip = T(key);
        AutomationProperties.SetName(b, T(key));
        return b;
    }

    void SetupStage()
    {
        stage.Background = BrushOf("Preview");
        stage.ClipToBounds = true;
        stage.MinHeight = 165;
        stage.Focusable = true;
        stage.SizeChanged += (_, _) => ClampPan();
        player.Children.Add(stage);
        viewport.Background = Brushes.Transparent;
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(pan);
        picture.RenderTransform = transform;
        picture.RenderTransformOrigin = new Point(.5, .5);
        viewport.Children.Add(picture);
        stage.Children.Add(viewport);
        viewport.MouseWheel += (_, e) => { Zoom(e.Delta > 0 ? 1.4 : 1 / 1.4); e.Handled = true; };
        viewport.MouseLeftButtonDown += (_, e) =>
        {
            stage.Focus();
            if (e.ClickCount == 2) ToggleFullScreen();
            else if (scale.ScaleX > 1) { drag = e.GetPosition(stage); viewport.CaptureMouse(); }
        };
        viewport.MouseMove += (_, e) =>
        {
            if (drag is not Point start || !viewport.IsMouseCaptured) return;
            var pos = e.GetPosition(stage);
            pan.X += pos.X - start.X;
            pan.Y += pos.Y - start.Y;
            drag = pos;
            ClampPan();
        };
        viewport.MouseLeftButtonUp += (_, _) => viewport.ReleaseMouseCapture();
        viewport.LostMouseCapture += (_, _) => drag = null;
        message.HorizontalAlignment = HorizontalAlignment.Center;
        message.VerticalAlignment = VerticalAlignment.Center;
        message.TextAlignment = TextAlignment.Center;
        message.Foreground = Brushes.WhiteSmoke;
        message.Margin = new Thickness(20, 42, 20, 25);
        message.IsHitTestVisible = false;
        stage.Children.Add(message);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(Icon("\uE71F", "pb.less", () => Zoom(1 / 1.4)));
        zoomLabel.Foreground = Brushes.White;
        zoomLabel.Text = "100%";
        zoomLabel.VerticalAlignment = VerticalAlignment.Center;
        zoomLabel.TextAlignment = TextAlignment.Center;
        zoomLabel.Width = 46;
        zoomLabel.Cursor = Cursors.Hand;
        zoomLabel.ToolTip = T("pb.fit");
        zoomLabel.MouseLeftButtonDown += (_, _) => Zoom(0);
        tools.Children.Add(zoomLabel);
        tools.Children.Add(Icon("\uE8A3", "pb.more", () => Zoom(1.4)));
        var full = Icon("\uE740", "pb.full", ToggleFullScreen);
        full.Margin = new Thickness(5, 0, 0, 0);
        tools.Children.Add(full);
        var shade = new SolidColorBrush(Color.FromArgb(166, 12, 16, 22));
        stage.Children.Add(new Border { Child = tools, Background = shade, CornerRadius = new CornerRadius(5), Padding = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) });
        info.Foreground = Brushes.White;
        info.TextTrimming = TextTrimming.CharacterEllipsis;
        info.TextWrapping = TextWrapping.NoWrap;
        stage.Children.Add(new Border { Child = info, Background = shade, CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            Margin = new Thickness(10), Padding = new Thickness(8, 4, 8, 4) });
    }

    void Zoom(double factor)
    {
        if (picture.Source == null && factor != 0) return;
        scale.ScaleX = scale.ScaleY = Math.Clamp(scale.ScaleX * factor, 1, 8);
        zoomLabel.Text = $"{scale.ScaleX * 100:0}%";
        viewport.Cursor = scale.ScaleX > 1 ? Cursors.Hand : Cursors.Arrow;
        ClampPan();
        if (shots.Count > 0 && factor > 1) RequestFrame();
    }
    void ClampPan()
    {
        double dx = Math.Max(0, (picture.ActualWidth * scale.ScaleX - stage.ActualWidth) / 2);
        double dy = Math.Max(0, (picture.ActualHeight * scale.ScaleY - stage.ActualHeight) / 2);
        pan.X = Math.Clamp(pan.X, -dx, dx);
        pan.Y = Math.Clamp(pan.Y, -dy, dy);
    }
    void ToggleFullScreen()
    {
        if (fullScreen != null) { fullScreen.Close(); return; }
        var owner = Window.GetWindow(this);
        if (owner == null) return;
        playerHost.Child = null;
        fullScreen = new Window { Owner = owner, Background = BrushOf("Surface"), Content = player, WindowStyle = WindowStyle.None,
            WindowState = WindowState.Maximized, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Title = T("pb.title") };
        fullScreen.PreviewKeyDown += OnKey;
        fullScreen.Closed += (_, _) =>
        {
            fullScreen!.Content = null;
            fullScreen = null;
            playerHost.Child = player;
            stage.Focus();
        };
        fullScreen.Show();
        stage.Focus();
        if (shots.Count > 0) RequestFrame();
    }
    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && fullScreen != null) { ToggleFullScreen(); e.Handled = true; return; }
        if (e.OriginalSource is ComboBox or TextBox || cameras.IsKeyboardFocusWithin || speed.IsKeyboardFocusWithin) return;
        if (e.Key == Key.Space && e.OriginalSource is not Button) TogglePlay();
        else if (e.Key == Key.Right) Step(1);
        else if (e.Key == Key.Left) Step(-1);
        else if (e.Key == Key.F11) ToggleFullScreen();
        else return;
        e.Handled = true;
    }

    string KeyFilter => cameras.SelectedIndex >= 0 && cameras.SelectedIndex < keys.Count ? keys[cameras.SelectedIndex] : "";
    public async void Refresh()
    {
        int ticket = ++refreshId;
        stopped = false;
        Pause();
        string lastKey = KeyFilter;
        syncing = true;
        keys.Clear();
        cameras.Items.Clear();
        keys.Add("");
        cameras.Items.Add(T("pb.all"));
        foreach (var c in Hub.Cameras)
        {
            keys.Add(c.Key);
            cameras.Items.Add(new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = c.Name, MaxWidth = 179 });
        }
        cameras.SelectedIndex = Math.Max(0, keys.IndexOf(lastKey));
        syncing = false;
        var previousRequest = requestId;
        try
        {
            var found = await Task.Run(() => Hub.Days());
            if (ticket != refreshId) return;
            days = found.Select(d => d.Date).ToHashSet();
            if (previousRequest != requestId) { DrawMonth(); return; }
            if (root != Hub.Root)
            {
                root = Hub.Root;
                day = days.Count != 0 ? days.Max() : DateTime.Today;
            }
            PickDay(day);
        }
        catch (Exception ex) { if (ticket == refreshId) Failure(ex); }
    }
    public void Stop()
    {
        stopped = true;
        refreshId++;
        requestId++;
        frameId++;
        Pause();
        fullScreen?.Close();
        picture.Source = null;
    }
    void PickDay(DateTime value)
    {
        day = value.Date;
        month = new(day.Year, day.Month, 1);
        DrawMonth();
        LoadDay();
    }
    void DrawMonth()
    {
        earlierDay.IsEnabled = days.Any(d => d < day);
        laterDay.IsEnabled = days.Any(d => d > day);
        dates.Children.Clear();
        monthLabel.Text = month.ToString("Y", culture);
        int start = (int)culture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            var wd = Text(culture.DateTimeFormat.ShortestDayNames[(start + i) % 7], 11, true, "Muted");
            wd.TextAlignment = TextAlignment.Center;
            wd.VerticalAlignment = VerticalAlignment.Center;
            dates.Children.Add(wd);
        }
        int gap = ((int)month.DayOfWeek - start + 7) % 7;
        for (int i = 0; i < gap; i++) dates.Children.Add(new Border());
        for (int i = 0; i < DateTime.DaysInMonth(month.Year, month.Month); i++)
        {
            var d = month.AddDays(i);
            bool selected = d == day, available = days.Contains(d);
            var grid = new Grid();
            var number = Text(d.Day.ToString(culture), 12, selected || available, available ? "Ink" : "Muted");
            number.VerticalAlignment = VerticalAlignment.Center;
            number.HorizontalAlignment = HorizontalAlignment.Center;
            if (selected) number.Foreground = Brushes.White;
            grid.Children.Add(number);
            if (available) grid.Children.Add(new Ellipse { Fill = selected ? Brushes.White : BrushOf("Accent"), Height = 3, Width = 3,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) });
            var cell = new Border { Background = selected ? BrushOf("Fill") : Brushes.Transparent, Child = grid,
                Margin = new Thickness(1), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, ToolTip = d.ToString("D", culture),
                BorderBrush = d == DateTime.Today ? BrushOf("Accent") : Brushes.Transparent, BorderThickness = new Thickness(1), Focusable = true };
            AutomationProperties.SetName(cell, d.ToString("D", culture));
            cell.MouseLeftButtonDown += (_, _) => PickDay(d);
            cell.KeyDown += (_, e) => { if (e.Key == Key.Enter) PickDay(d); };
            if (!selected)
            {
                cell.MouseEnter += (_, _) => cell.Background = BrushOf("Soft");
                cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
            }
            dates.Children.Add(cell);
        }
    }
    async void LoadDay()
    {
        int ticket = ++requestId;
        frameId++;
        Pause();
        SetAvailable(false);
        shots = new();
        index = 0;
        picture.Source = null;
        Zoom(0);
        dayLabel.Text = day.ToString("D", culture);
        countLabel.Text = info.Text = "";
        clockLabel.Text = "--:--:--";
        message.Text = T("pb.loading");
        SyncPosition(0);
        ResetMarks();
        var start = day;
        var key = KeyFilter;
        try
        {
            var found = await Task.Run(() => Hub.Photos(start, start.AddDays(1).AddTicks(-1), key));
            if (ticket != requestId || stopped) return;
            shots = found;
            countLabel.Text = T("pb.total") + "  " + shots.Count.ToString("N0", culture);
            SetAvailable(shots.Count > 0);
            DrawTrack();
            if (shots.Count > 0) Display(0);
            else message.Text = T("pb.empty");
        }
        catch (Exception ex) { if (ticket == requestId) Failure(ex); }
    }
    void Failure(Exception ex)
    {
        Pause();
        SetAvailable(false);
        message.Text = T("pb.error") + "\n" + ex.Message;
        picture.Source = null;
    }
    void SetAvailable(bool enabled)
    {
        ((Border)info.Parent).Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        play.IsEnabled = previous.IsEnabled = next.IsEnabled = speed.IsEnabled = scrubber.IsEnabled = clockLabel.IsEnabled =
            save.IsEnabled = makeMovie.IsEnabled = markIn.IsEnabled = markOut.IsEnabled = enabled;
    }

    void Pause()
    {
        timer.Stop();
        play.Content = "\uE768";
        play.ToolTip = T("pb.play");
        AutomationProperties.SetName(play, T("pb.play"));
    }
    void TogglePlay()
    {
        if (timer.IsEnabled || shots.Count == 0) { Pause(); return; }
        if (index == shots.Count - 1) Display(0);
        play.Content = "\uE769";
        play.ToolTip = T("pb.pause");
        AutomationProperties.SetName(play, T("pb.pause"));
        timer.Start();
    }
    void Step(int direction)
    {
        Pause();
        if (shots.Count > 0) Display(Math.Clamp(index + direction, 0, shots.Count - 1));
    }
    void Seek(double seconds)
    {
        if (shots.Count == 0) return;
        Pause();
        var target = day.AddSeconds(seconds);
        int lo = 0, hi = shots.Count - 1;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (shots[mid].Time < target) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && target - shots[lo - 1].Time < shots[lo].Time - target) lo--;
        if (lo != index) Display(lo);
        else SyncPosition(shots[index].Time.TimeOfDay.TotalSeconds);
    }
    void MoveTo(double x) => scrubber.Value = 86400 * Math.Clamp((x - 6) / Math.Max(1, scrubber.ActualWidth - 12), 0, 1);
    void EndScrubbing()
    {
        scrubbing = false;
        if (shots.Count > 0) SyncPosition(shots[index].Time.TimeOfDay.TotalSeconds);
    }
    void SyncPosition(double seconds)
    {
        if (scrubbing) return;
        syncing = true;
        scrubber.Value = seconds;
        syncing = false;
    }
    void Display(int i)
    {
        index = i;
        previous.IsEnabled = index != 0;
        next.IsEnabled = index + 1 < shots.Count;
        var shot = shots[index];
        SyncPosition(shot.Time.TimeOfDay.TotalSeconds);
        clockLabel.Text = shot.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        info.Text = shot.Time.ToString("yyyy-MM-dd  HH:mm:ss", CultureInfo.InvariantCulture) + "   ·   " +
            (Hub.Cameras.FirstOrDefault(c => c.Key == shot.CameraKey)?.Name ?? shot.CameraKey);
        countLabel.Text = T("pb.total") + $"  {index + 1:N0} / {shots.Count:N0}";
        RequestFrame();
    }
    // Only one decode may run at a time. Rapid scrubbing replaces the next requested frame.
    async void RequestFrame()
    {
        frameId++;
        if (decoding || stopped) return;
        decoding = true;
        try
        {
            while (!stopped && shots.Count > 0)
            {
                var path = shots[index].Path;
                int current = frameId;
                int width = (int)Math.Clamp(stage.ActualWidth * VisualTreeHelper.GetDpi(stage).DpiScaleX * scale.ScaleX, 960, 5120);
                try
                {
                    var frame = await Task.Run(() => Decode(path, width));
                    if (current != frameId) continue;
                    picture.Source = frame;
                    message.Text = "";
                }
                catch (Exception)
                {
                    if (current != frameId) continue;
                    picture.Source = null;
                    message.Text = T("pb.missing");
                }
                break;
            }
        }
        finally { decoding = false; }
    }
    static BitmapSource Decode(string path, int width)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = file;
        image.DecodePixelWidth = width;
        image.EndInit();
        image.Freeze();
        return image;
    }

    void DrawTrack()
    {
        coverage.Children.Clear();
        int w = (int)coverage.ActualWidth;
        if (w < 1 || shots.Count == 0) return;
        void Strip(double x, double length, double opacity, double top, double h)
        {
            var strip = new Rectangle { Width = Math.Max(1, length), Height = h, Fill = BrushOf("Accent"), Opacity = opacity };
            Canvas.SetLeft(strip, x);
            Canvas.SetTop(strip, top);
            coverage.Children.Add(strip);
        }
        if (setStart || setEnd) Strip(w * marks[0].TotalDays, w * (marks[1] - marks[0]).TotalDays, .2, 0, 16);
        // Bound visual complexity to the width of the track, even for a full day of captures.
        int start = -1, end = -1;
        foreach (var shot in shots)
        {
            int x = (int)(shot.Time.TimeOfDay.TotalDays * w);
            if (start < 0) start = x;
            else if (x > end + 2) { Strip(start, end - start + 2, .62, 3, 10); start = x; }
            end = x;
        }
        if (start >= 0) Strip(start, end - start + 2, .62, 3, 10);
    }
    void Mark(int which)
    {
        if (shots.Count == 0) return;
        Pause();
        var t = shots[index].Time.TimeOfDay;
        t -= TimeSpan.FromTicks(t.Ticks % TimeSpan.TicksPerSecond);
        if (which == 0)
        {
            marks[0] = t;
            setStart = true;
            if (marks[1] < t) { setEnd = false; marks[1] = TimeSpan.FromDays(1) - TimeSpan.FromTicks(1); }
        }
        else
        {
            marks[1] = t.Add(TimeSpan.FromSeconds(1)) - TimeSpan.FromTicks(1);
            setEnd = true;
            if (marks[0] > marks[1]) { setStart = false; marks[0] = TimeSpan.Zero; }
        }
        UpdateMarks();
    }
    void ResetMarks()
    {
        marks[0] = TimeSpan.Zero;
        marks[1] = TimeSpan.FromDays(1) - TimeSpan.FromTicks(1);
        setStart = setEnd = false;
        UpdateMarks();
    }
    void UpdateMarks()
    {
        markIn.Content = T("pb.from") + "   " + day.Add(marks[0]).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        markOut.Content = T("pb.to") + "   " + day.Add(marks[1]).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        clearMarks.IsEnabled = setStart || setEnd;
        DrawTrack();
    }
    void ExportRange()
    {
        Pause();
        export(day.Add(marks[0]), day.Add(marks[1]), KeyFilter);
    }
    void SaveCopy()
    {
        Pause();
        if (shots.Count == 0) return;
        string file = shots[index].Path;
        var dialog = new SaveFileDialog { FileName = System.IO.Path.GetFileName(file), DefaultExt = ".jpg",
            Filter = "JPEG (*.jpg)|*.jpg", OverwritePrompt = true, Title = T("pb.copy") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (!string.Equals(System.IO.Path.GetFullPath(file), System.IO.Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase))
                File.Copy(file, dialog.FileName, true);
        }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, T("pb.copy"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
