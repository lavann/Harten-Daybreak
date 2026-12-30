using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ResourceView : UserControl
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
    private readonly Func<bool> _canFocus;
    private readonly WorkPriorities _focus = new();
    private ResourceProbe? _probe;
    private ResourceProbe? _readingFrom;
    private ResourceAdvice _history = new();
    private readonly RefreshSchedule _refresh = new();
    private ResourceReport? _report;
    private Button _filter, _sort;
    private bool _acting, _undo, _closed, _ascending;
    internal bool HasReading => _report != null;
    internal bool ShowingCpu => CpuPane.Visibility == Visibility.Visible;
    internal bool ShowingMemory => ProfilePane.Visibility == Visibility.Visible;
    internal MemoryPanel? Profiler => ProfileHost.Content as MemoryPanel;

    internal ResourceView(Func<bool> canFocus)
    {
        InitializeComponent();
        _canFocus = canFocus;
        _filter = MemoryTab;
        _sort = ByMemory;
        Query.TextChanged += (_, _) =>
        {
            Prompt.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Display(true);
        };
        Rows.SelectionChanged += (_, _) => Describe();
        _timer.Tick += (_, _) => SampleIfDue();
        SizeChanged += (_, _) =>
        {
            bool compact = ActualHeight < 490;
            ResourceTitle.Text = ActualWidth < 700 ? "Resources" : "Resource Intelligence";
            ResourceTitle.Visibility = ActualWidth < 550 ? Visibility.Collapsed : Visibility.Visible;
            Overview.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Advice.Visibility = ActualHeight < 350 ? Visibility.Collapsed : Visibility.Visible;
            Footer.Visibility = ActualHeight < 350 ? Visibility.Collapsed : Visibility.Visible;
            Heading.Margin = new Thickness(0,0,0,compact ? 0 : 12);
        };
        Headers();
    }

    private void SwitchPage(object sender, RoutedEventArgs e)
    {
        if (_closed || _acting) return;
        SetLive(false);
        bool cpu = sender == CpuPage;
        bool profile = sender == ProfilePage;
        if (profile) ProfileHost.Content ??= new MemoryPanel();
        ProfilePane.Visibility = profile ? Visibility.Visible : Visibility.Collapsed;
        CpuPane.Visibility = cpu ? Visibility.Visible : Visibility.Collapsed;
        MemoryPane.Visibility = cpu || profile ? Visibility.Collapsed : Visibility.Visible;
        SetLive(true);
        if (cpu) Back.Focus();
        else if (profile) ProfileBack.Focus();
        else if (sender == ProfileBack) ProfilePage.Focus();
        else CpuPage.Focus();
    }

    internal void SetLive(bool live)
    {
        if (!live || _closed)
        {
            _timer.Stop();
            _refresh.Reset();
            // A PDH array may still be in use. Its last reader closes the
            // retired query without blocking the dispatcher or a new tab.
            if (_probe != _readingFrom) _probe?.Dispose();
            _probe = null;
            _history = new();
            _report = null;
            Rows.ItemsSource = null;
            Empty.Text = "Reading memory and Windows services…";
            Empty.Visibility = Visibility.Visible;
            Available.Text = Possible.Text = Pressure.Text = "—";
            Installed.Text = Limit.Text = OptionalCount.Text = "";
            Headroom.Text = "";
            FocusButton.IsEnabled = _undo;
            Status.Text = "Checking…";
            Describe();
            return;
        }
        if (ShowingCpu || ShowingMemory)
        {
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Start();
            SampleIfDue();
            return;
        }
        if (_probe != null) return;
        _timer.Interval = TimeSpan.FromSeconds(10);
        _probe = new();
        _timer.Start();
        SampleIfDue();
    }

    internal void Wake()
    {
        if (_timer.IsEnabled && _refresh.Activity != ViewActivity.Live) SampleIfDue();
    }

    private void SampleIfDue()
    {
        bool details = ShowingCpu || ShowingMemory;
        if (_closed || _acting || (!details && (_readingFrom != null || _probe == null))) return;
        bool due = _refresh.Due(Environment.TickCount64, details ? 2 : 10, VisualRefresh.Activity(this));
        if (ShowingMemory) ProfileStatus.Text = _refresh.Label;
        if (ShowingCpu) CpuStatus.Text = _refresh.Label;
        else if (_report != null) Status.Text = $"{_report.At.LocalDateTime:HH:mm:ss}  ·  {_refresh.Label}";
        if (due) Read();
    }

    internal void Shutdown()
    {
        _closed = true;
        SetLive(false);
        _focus.Shutdown();
    }

    private async void Read()
    {
        if (ShowingCpu) { CpuDetail.Refresh(); return; }
        if (ShowingMemory) { Profiler?.Refresh(); return; }
        if (_readingFrom != null || _acting || _probe is not { } source) return;
        _readingFrom = source;
        var history = _history;
        int seconds = _refresh.SampleSpacing;
        try
        {
            var report = await Task.Run(() =>
            {
                using var cpuScope = DaybreakCpu.Measure(CpuArea.Diagnostics);
                return history.Read(source.Read(), seconds);
            });
            if (_probe == source && !_acting) Present(report);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_probe != source) return;
            _report = null;
            _history = new();
            Rows.ItemsSource = null;
            Available.Text = Possible.Text = Pressure.Text = "—";
            Installed.Text = Limit.Text = OptionalCount.Text = "";
            Empty.Text = "Couldn’t read resource counters. Retrying…";
            Headroom.Text = "";
            Empty.Visibility = Visibility.Visible;
            Status.Text = "Retrying";
            FocusButton.IsEnabled = _undo;
            Describe();
        }
        finally
        {
            _readingFrom = null;
            if (_probe != source) source.Dispose();
            if (_probe != null && _probe != source) Read();
        }
    }

    internal void Present(ResourceReport report)
    {
        _report = report;
        var memory = report.Memory;
        Headroom.Text = memory == null ? "Memory limits unavailable" :
            $"{memory.Status}  ·  {ResourceLine.Size(memory.Remaining)} to the current commit limit" +
            (memory.HighCommit ? "  ·  Sort by Commit to review." : "");
        Headroom.SetResourceReference(ForegroundProperty, memory?.Critical == true ? "DbDanger" :
            memory is { LowRam: true } or { HighCommit: true } ? "DbWarning" : "DbMuted");
        Available.Text = ResourceLine.Size(memory?.Available);
        Available.SetResourceReference(ForegroundProperty, memory?.LowRam == true ? "DbWarning" : "DbPositive");
        Installed.Text = memory == null ? "System total unavailable" : $"of {ResourceLine.Size(memory.Physical)} installed";
        double? pressure = memory is { Limit: > 0 } ? 100d * memory.Committed / memory.Limit : null;
        Pressure.Text = pressure.HasValue ? $"{pressure:F0}%" : "—";
        Pressure.SetResourceReference(ForegroundProperty, pressure >= 90 ? "DbWarning" : "DbInk");
        Limit.Text = memory == null ? "Limit unavailable" :
            $"{ResourceLine.Size(memory.Committed)} / {ResourceLine.Size(memory.Limit)}";
        Limit.ToolTip = Limit.Text;
        Possible.Text = ResourceLine.Size(report.OptionalRam);
        int optional = report.Lines.Count(l => l.Kind == ResourceKind.Optional);
        OptionalCount.Text = optional == 0 ? "No optional apps found" : $"Private RAM in {optional} {(optional == 1 ? "app" : "apps")}";
        Status.Text = $"{report.At.LocalDateTime:HH:mm:ss}  ·  {(_refresh.Seconds == 0 ? "Live · 10 s" : _refresh.Label)}";
        Services.IsEnabled = report.ServicesAvailable;
        FocusButton.Visibility = _canFocus() || _undo ? Visibility.Visible : Visibility.Collapsed;
        Legend.Text = !report.ServicesAvailable ? "Service list unavailable · priority changes disabled" :
            !_canFocus() && !_undo ? "Read-only on this desktop  ·  — unavailable" :
            "Change in commit over up to 5 min  ·  — unavailable  ·  Services read-only";
        FocusButton.IsEnabled = !_acting && (_undo || _canFocus() && report.Lines.Any(l => l.Eligible.Length > 0));
        FocusButton.ToolTip = _undo ? "Restore the priorities changed by this session" :
            "Choose optional background apps to lower to Below normal. This does not free memory.";
        Display(false);
    }

    private void Headers()
    {
        foreach (var tab in new[] { MemoryTab, Review, Apps, Services, Growth })
        {
            tab.SetResourceReference(BackgroundProperty, tab == _filter ? "DbAccent" : "DbSoft");
            tab.SetResourceReference(ForegroundProperty, tab == _filter ? "DbAccentInk" : "DbInk");
            AutomationProperties.SetItemStatus(tab, tab == _filter ? "Selected" : "");
        }
        foreach (var (button, text) in new[] { (ByName,"Name"), (ByCpu,"CPU"), (ByMemory,"Private RAM"),
            (ByCommit,"Commit"), (ByChange,"Δ commit") })
        {
            button.Content = text + (button != _sort ? "" : _ascending ? " ↑" : " ↓");
            button.SetResourceReference(ForegroundProperty, button == _sort ? "DbAccent" : "DbMuted");
        }
    }

    private void SortClick(object sender, RoutedEventArgs e)
    {
        _ascending = _sort == sender ? !_ascending : sender == ByName;
        _sort = (Button)sender;
        Headers();
        Display(true);
    }

    private void FilterClick(object sender, RoutedEventArgs e)
    {
        _filter = (Button)sender;
        _sort = _filter == Growth ? ByChange : ByMemory;
        _ascending = false;
        Headers();
        Display(true);
    }

    private void Display(bool reset)
    {
        if (_report == null) return;
        string text = Query.Text.Trim();
        bool Match(ResourceLine row) => row.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            row.Names.Contains(text, StringComparison.OrdinalIgnoreCase);
        var matches = _report.Lines.Where(r => Match(r) && (_filter == MemoryTab || (_filter == Growth ? r.Rising :
            _filter == Services ? r.Kind == ResourceKind.Service :
            _filter == Apps ? r.Kind != ResourceKind.Service :
            r.Kind is ResourceKind.Optional or ResourceKind.Review or ResourceKind.Keep)));
        double? Number(ResourceLine row) => _sort == ByCpu ? row.Cpu : _sort == ByCommit ? row.Commit :
            _sort == ByChange ? row.Change : row.Ram;
        var lines = matches.OrderBy(r => _filter == Review ? (int)r.Kind : 0)
            .ThenBy(r => _sort == ByName ? 0 : Number(r) * (_ascending ? 1 : -1) ?? double.PositiveInfinity)
            .ThenBy(r => _sort == ByName && _ascending ? r.Title : "")
            .ThenByDescending(r => _sort == ByName && !_ascending ? r.Title : "")
            .ThenBy(r => r.Title).ToArray();
        var key = reset ? null : (Rows.SelectedItem as ResourceLine)?.Key;
        var scroll = Rows.Template?.FindName("PART_ScrollViewer", Rows) as ScrollViewer;
        double offset = reset ? 0 : scroll?.VerticalOffset ?? 0;
        bool focused = Rows.IsKeyboardFocusWithin;
        Rows.ItemsSource = lines;
        Rows.SelectedItem = lines.FirstOrDefault(l => l.Key == key) ?? lines.FirstOrDefault();
        scroll?.ScrollToVerticalOffset(offset);
        if (focused && Rows.SelectedIndex >= 0)
            (Rows.ItemContainerGenerator.ContainerFromIndex(Rows.SelectedIndex) as ListBoxItem)?.Focus();
        Empty.Visibility = lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = text.Length > 0 ? "No matches in this view." : _filter == Growth ?
            "No sustained growth detected. Leave this view open for at least one minute." :
            _filter == Services && !_report.ServicesAvailable ? "Windows service details unavailable." : "No matching resources.";
        Describe();
    }

    private void Describe()
    {
        if (Rows.SelectedItem is ResourceLine row)
        {
            Selected.Text = $"{row.Title}   ·   {row.Memory} private RAM   ·   {row.Committed} commit";
            Selected.ToolTip = row.Title + Environment.NewLine + row.Names + Environment.NewLine + row.Reason;
            History.Text = !row.CanTrack ? "Windows did not provide a stable process identity or commit reading for the history." :
                row.Seconds == 0 ? "Waiting for comparable readings for the same processes." :
                $"{row.Seconds}s   ·   RAM {ResourceLine.Delta(row.RamChange)}  (peak {ResourceLine.Size(row.PeakRam)})" +
                $"   ·   Commit {row.Trend}  (peak {ResourceLine.Size(row.PeakCommit)})";
            Advice.Text = row.Reason + (row.Kind == ResourceKind.Optional && row.Ram.HasValue ?
                $" Exiting could free up to {row.Memory}." : "") +
                (row.Rising ? " Memory is rising. Check the workload before assuming a leak." : "");
        }
        else
        {
            Selected.Text = _filter == Growth ? "Watching memory growth" : "Review memory use";
            Selected.ToolTip = null;
            History.Text = "";
            Advice.Text = _filter == Growth ? "Flags RAM or commit growth of at least 64 MiB over 60 seconds or more with three increases. Restarted processes start a new baseline." :
                "Review optional apps first. Keep development tools, security software and services running.";
        }
    }

    private async void FocusClick(object sender, RoutedEventArgs e)
    {
        if (_acting || _closed || (!_undo && (_report == null || !_canFocus()))) return;
        _acting = true;
        FocusButton.IsEnabled = false;
        try
        {
            var chosen = _undo ? [] : Choose(_report!.Lines);
            if (_closed || (!_undo && (chosen.Length == 0 || !_canFocus() || _probe == null))) return;
            bool restore = _undo;
            var outcome = await Task.Run(() => restore ? _focus.Clear() : _focus.Focus(chosen));
            if (_closed) return;
            _undo = outcome.Lowered > 0 || outcome.Pending > 0;
            Result.Text = $"{outcome.Lowered} lowered  ·  {outcome.Restored} restored  ·  {outcome.Skipped} skipped" +
                (outcome.Pending > 0 ? $"  ·  {outcome.Pending} pending. Retry Undo." :
                _undo ? "  ·  Undo or close Task Manager to restore." : "");
            Result.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _undo = true;
            Result.Text = "Couldn’t verify priority changes. Use Undo to retry restoration.";
            Result.Visibility = Visibility.Visible;
        }
        finally
        {
            _acting = false;
            FocusButton.Content = _undo ? "Undo focus" : "Coding focus…";
            FocusButton.IsEnabled = _undo || (_canFocus() && _report?.Lines.Any(l => l.Eligible.Length > 0) == true);
            Read();
        }
    }

    private ProcessRow[] Choose(ResourceLine[] lines)
    {
        var owner = Window.GetWindow(this);
        var dialog = new Window
        {
            Title = "Coding focus", Owner = owner, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(490, owner.ActualWidth), Height = Math.Min(470, owner.ActualHeight),
            Background = Theme.Surface, Foreground = Theme.Ink, FontSize = 14, FontFamily = FontFamily
        };
        var body = new DockPanel { Margin = new Thickness(20) };
        dialog.Content = body;
        void AddToDock(UIElement child, Dock side) { DockPanel.SetDock(child, side); body.Children.Add(child); }
        AddToDock(new TextBlock { Text = "Choose background apps", FontSize = 21, FontWeight = FontWeights.SemiBold }, Dock.Top);
        AddToDock(new TextBlock { Text = "Use Below normal CPU priority for the checked processes until Undo or Task Manager closes. This won’t close apps or free RAM. Codex and services stay unchanged.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,14) }, Dock.Top);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Style = (Style)FindResource("Pill") };
        var apply = new Button { Content = "Apply focus", IsEnabled = false, Style = (Style)FindResource("Pill"),
            Background = Theme.Accent, Foreground = Theme.AccentInk, Margin = new Thickness(8,0,0,0) };
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        AddToDock(actions, Dock.Bottom);
        var choices = new StackPanel();
        body.Children.Add(new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var selected = new Dictionary<CheckBox, ProcessRow[]>();
        foreach (var line in lines.Where(l => l.Eligible.Length > 0))
        {
            var box = new CheckBox { Content = new TextBlock { Text = line.Title + "   ·   " +
                string.Join(", ", line.Eligible.GroupBy(p => p.Name).Select(g => g.Key + " (PID " +
                    string.Join(", ",g.Select(p => p.Id)) + ")")), TextWrapping = TextWrapping.Wrap, Foreground = Theme.Ink },
                Margin = new Thickness(0,6,12,10), VerticalContentAlignment = VerticalAlignment.Center };
            selected.Add(box,line.Eligible);
            box.Click += (_,_) => apply.IsEnabled = selected.Where(p => p.Key.IsChecked == true).Sum(p => p.Value.Length) is > 0 and <= 128;
            choices.Children.Add(box);
        }
        apply.Click += (_,_) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true ? selected.Where(p => p.Key.IsChecked == true).SelectMany(p => p.Value).ToArray() : [];
    }
}
