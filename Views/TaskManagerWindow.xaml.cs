using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Daybreak;

internal partial class TaskManagerWindow : Window
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly (Button Button, ProcessSort Key, string Name)[] _columns;
    private ProcessMonitor? _monitor;
    private ProcessSnapshot? _snapshot;
    private readonly Func<(PulseSnapshot? Pulse, bool Private)>? _readPulse;
    private readonly Action? _openPulse;
    private CodexActivity? _codex;
    private enum Scope { All, Codex, Background, Startup, Resources }
    private ResourceView? _resources;
    private readonly RefreshSchedule _refresh = new();
    private readonly Func<bool> _canFocus;
    private Scope _scope;
    private bool _acting, _refreshingRows;
    private bool _reading, _closed, _paused, _group = true, _descending = true;
    private ProcessSort _sort = ProcessSort.Memory;
    private WindowState _restore = WindowState.Normal;
    private readonly bool _shell;

    internal TaskManagerWindow(Func<(PulseSnapshot? Pulse, bool Private)>? readPulse = null, Action? openPulse = null,
        bool shell = false, Action? performance = null, Action? switcher = null, Func<bool>? canFocus = null)
    {
        InitializeComponent();
        _shell = shell;
        _canFocus = canFocus ?? (() => !shell);
        if (shell)
        {
            Title = "Daybreak Task Manager · Shell";
            BackgroundTab.Visibility = StartupTab.Visibility = Codex.Visibility =
                EndTask.Visibility = CloseApp.Visibility = SystemTaskManager.Visibility = Visibility.Collapsed;
            Selection.Text = "Read-only process list on the trial desktop.";
            if (switcher != null)
            {
                ShellWindows.Visibility = Visibility.Visible;
                ShellWindows.Click += (_,_) => switcher();
                Selection.Text = "Use Shell windows to manage tools and approved apps. System processes are read-only.";
            }
        }
        Dashboard.Click += (_, _) => performance?.Invoke();
        void FitDashboard()
        {
            ManageButton.Visibility=_canFocus() && ActualWidth>=710?Visibility.Visible:Visibility.Collapsed;
            WindowsLabel.Visibility = ActualWidth > 865 ? Visibility.Visible : Visibility.Collapsed;
            Dashboard.Visibility = performance != null && (_shell || ActualWidth >= 700)
                ? Visibility.Visible : Visibility.Collapsed;
        }
        SizeChanged += (_,_) => FitDashboard();
        FitDashboard();
        _readPulse = readPulse;
        _openPulse = openPulse;
        PulseButton.Visibility = openPulse == null ? Visibility.Collapsed : Visibility.Visible;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        _columns = [(ByName, ProcessSort.Name, "Name"), (ByPid, ProcessSort.Pid, "PID"),
            (ByCpu, ProcessSort.Cpu, "CPU"), (ByMemory, ProcessSort.Memory, "Memory"), (ByGpu, ProcessSort.Gpu, "GPU"),
            (ByThreads, ProcessSort.Threads, "Threads")];
        SizeChanged += (_, _) => UpdateLiveStatus();
        Headers();
        Rows.SelectionChanged += (_, _) => { if (!_refreshingRows) SelectionChanged(); };
        Query.TextChanged += (_, _) =>
        {
            Prompt.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Clear.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Display(reset: true);
        };
        Rows.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject target &&
                ItemsControl.ContainerFromElement(Rows, target) is ListBoxItem { Content: ProcessLine line } &&
                ReferenceEquals(line, Rows.SelectedItem)) Expand(line);
        };
        Rows.PreviewKeyDown += (_, e) =>
        {
            if (Rows.SelectedItem is not ProcessLine { Group: true } line || e.IsRepeat) return;
            if (e.Key is Key.Enter or Key.Space || (e.Key == Key.Right && !line.Expanded) ||
                (e.Key == Key.Left && line.Expanded)) { e.Handled = true; Expand(line); }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (_scope == Scope.Resources && _resources != null)
            {
                if (_resources.ShowingCpu || _resources.ShowingMemory)
                {
                    if (e.Key == Key.Escape)
                    {
                        (_resources.ShowingMemory?_resources.ProfileBack:_resources.Back).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        e.Handled = true;
                    }
                    return;
                }
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                { _resources.Query.Focus(); _resources.Query.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Escape)
                {
                    if (_resources.Query.Text.Length > 0) _resources.Query.Clear();
                    else Close();
                    e.Handled = true;
                }
                return;
            }
            if (_scope == Scope.Startup)
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                { StartupPanel.FocusSearch(); e.Handled = true; }
                else if (e.Key == Key.Escape)
                {
                    if (!StartupPanel.ClearSearch()) Close();
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            { Query.Focus(); Query.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                if (Query.Text.Length > 0) Query.Clear();
                else Close();
                e.Handled = true;
            }
        };
        _timer.Tick += (_, _) => SampleIfDue();
        Activated += (_,_) =>
        {
            if (_scope == Scope.Resources) _resources?.Wake();
            else if (_refresh.Activity != ViewActivity.Live) SampleIfDue();
        };
        IsVisibleChanged += (_, _) => RefreshMode();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _restore = WindowState;
            RefreshMode();
        };
        Closed += (_, _) => { _closed = true; RefreshMode(); _resources?.Shutdown(); };
    }

    internal void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = _restore;
        Activate();
    }

    private void RefreshMode()
    {
        bool visible = !_closed && IsVisible && WindowState != WindowState.Minimized;
        _resources?.SetLive(visible && _scope == Scope.Resources);
        if (!visible || _scope != Scope.Startup) StartupPanel.Clear();
        if (!visible || _scope is Scope.Startup or Scope.Resources || _paused)
        {
            StopSampling();
            if (visible && _scope == Scope.Startup) StartupPanel.Refresh();
            return;
        }
        if (_monitor != null) return;
        _monitor = new ProcessMonitor(_scope == Scope.Background);
        _refresh.Reset();
        _timer.Start();
        // Standalone startup can make the window visible before the dispatcher loop starts.
        Dispatcher.InvokeAsync(SampleIfDue, DispatcherPriority.Background);
    }

    private void SampleIfDue()
    {
        if (_reading || _acting || _monitor == null) return;
        bool due = _refresh.Due(Environment.TickCount64, 2, VisualRefresh.Activity(this));
        Mode.Text = _refresh.Label;
        if (due) Read();
    }

    private void StopSampling()
    {
        _timer.Stop();
        _monitor?.Dispose();
        _monitor = null;
    }

    private async void Read()
    {
        if (_reading || _acting || _monitor is not { } source) return;
        _reading = true;
        try
        {
            var sample = await Task.Run(source.Sample);
            if (_monitor != source || _acting) return;
            Present(sample);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_monitor != source) return;
            Mode.Text = "Retrying";
            Indicator.SetResourceReference(Shape.FillProperty, "DbWarning");
            Report.Text = "Couldn’t refresh processes. Retrying…";
        }
        finally
        {
            _reading = false;
            if (_monitor != null && _monitor != source) _ = Dispatcher.InvokeAsync(Read, DispatcherPriority.Background);
        }
    }

    internal void Present(ProcessSnapshot sample)
    {
        _snapshot = sample;
        Cpu.Text = sample.Cpu is double cpu ? $"{cpu:F0}%" : "—";
        Ram.Text = sample.Memory is double ram ? $"{ram:F0}%" : "—";
        Gpu.Text = sample.Gpu is double gpu ? $"{gpu:F0}%" : "—";
        CpuGraph.Add(sample.Timestamp, sample.Cpu);
        RamGraph.Add(sample.Timestamp, sample.Memory);
        GpuGraph.Add(sample.Timestamp, sample.Gpu);
        if (_scope == Scope.Codex) ShowCodex(sample);
        Mode.Text = _refresh.Label;
        Indicator.SetResourceReference(Shape.FillProperty, "DbPositive");
        _expanded.RemoveWhere(name => !sample.Processes.Any(p => string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase)));
        Display();
    }

    private void Display(bool reset = false)
    {
        if (_snapshot == null) return;
        var previous = Rows.SelectedItem as ProcessLine;
        var focus = Rows.IsKeyboardFocusWithin;
        var scroll = Rows.Template?.FindName("PART_ScrollViewer", Rows) as ScrollViewer;
        double position = reset ? 0 : scroll?.VerticalOffset ?? 0;
        var source = _scope switch
        {
            Scope.Codex => _codex?.Processes ?? [],
            Scope.Background => BackgroundApps.Select(_snapshot.Processes),
            _ => _snapshot.Processes
        };
        var lines = ProcessList.Build(source, Query.Text, _sort, _descending, _expanded, _group);
        _refreshingRows = true;
        Rows.ItemsSource = lines;
        scroll?.ScrollToVerticalOffset(position);
        if (!reset && previous != null)
        {
            Rows.SelectedItem = lines.FirstOrDefault(p => p.Id == previous.Id &&
                p.Started == previous.Started && p.Name == previous.Name);
            if (focus && Rows.SelectedItem is ProcessLine selected && IsActive)
            {
                Rows.Focus();
                // Recycled rows don't exist until the next layout pass. Don't take focus
                // back if the user has since moved on to the filter or another window.
                Dispatcher.InvokeAsync(() =>
                {
                    if (!IsActive || !Rows.IsKeyboardFocusWithin || !ReferenceEquals(Rows.SelectedItem, selected)) return;
                    if (Rows.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem container)
                        container.Focus();
                }, DispatcherPriority.Loaded);
            }
        }
        _refreshingRows = false;
        if (reset || (previous != null && (Rows.SelectedItem is not ProcessLine selectedRow ||
            previous.Priority != selectedRow.Priority || previous.IsBackground != selectedRow.IsBackground))) SelectionChanged();
        int matches = lines.Where(p => !p.Nested).Sum(p => p.Count);
        int total = source.Count;
        string count = matches == total ? $"{total:N0}" : $"{matches:N0} of {total:N0}";
        Report.Text = $"{count} {(total == 1 ? "process" : "processes")}   ·   Updated {_snapshot.Timestamp.ToLocalTime():HH:mm:ss}";
        Empty.Text = total > 0 ? "No matching processes." :
            _scope == Scope.Codex ? "No Codex processes detected." :
            _scope == Scope.Background ? "No eligible background apps found." : "Process list unavailable. Retrying…";
        Empty.Visibility = lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Expand(ProcessLine line)
    {
        if (!line.Group) return;
        if (!_expanded.Add(line.Name)) _expanded.Remove(line.Name);
        Display();
    }

    private void Headers()
    {
        foreach (var (button, key, name) in _columns)
        {
            button.Content = name + (key == _sort ? _descending ? "  ↓" : "  ↑" : "");
            button.SetResourceReference(ForegroundProperty, key == _sort ? "DbAccent" : "DbMuted");
            AutomationProperties.SetItemStatus(button, key != _sort ? "" : _descending ? "Descending" : "Ascending");
        }
        foreach (var (button, active) in new[] { (Grouped, _group), (Individual, !_group), (AllProcesses, _scope == Scope.All),
            (Codex, _scope == Scope.Codex), (BackgroundTab, _scope == Scope.Background), (StartupTab, _scope == Scope.Startup),
            (ResourceTab, _scope == Scope.Resources) })
        {
            button.SetResourceReference(BackgroundProperty, active ? "DbAccent" : "DbSoft");
            button.SetResourceReference(ForegroundProperty, active ? "DbAccentInk" : "DbInk");
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
    }

    private void UpdateLiveStatus() =>
        LiveStatus.Visibility = _scope is Scope.Startup or Scope.Resources || (!_shell && ActualWidth < 960) ? Visibility.Collapsed : Visibility.Visible;

    internal void ShowResources() => ScopeClick(ResourceTab, new RoutedEventArgs());
    internal void ShowDaybreakMemory()
    {
        ShowResources();
        if (_scope==Scope.Resources && _resources is { ShowingMemory:false } view)
            view.ProfilePage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal async Task ExerciseResourcesAsync(bool readOnly)
    {
        if (!ShellTrial.Hosted) throw new InvalidOperationException("Hosted desktop required.");
        ShowResources();
        for (int i = 0; i < 100 && _resources?.HasReading != true; i++) await Task.Delay(100);
        if (_resources is not { HasReading: true } view || !view.IsVisible || view.Available.Text == "—" ||
            readOnly && view.FocusButton.IsEnabled) throw new InvalidOperationException("Resource sample unavailable.");
        if (view.Rows.Items.Count == 0 || !view.MemoryTab.IsVisible || string.IsNullOrEmpty(view.Headroom.Text))
            throw new InvalidOperationException("Memory overview unavailable.");
        view.ByCommit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var committed = view.Rows.Items.OfType<ResourceLine>().Select(row => row.Commit).ToArray();
        if (!committed.SequenceEqual(committed.OrderByDescending(value => value)))
            throw new InvalidOperationException("Combined memory ranking is incorrect.");
        view.Services.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (view.Services.IsEnabled && view.Rows.Items.Count == 0) throw new InvalidOperationException("Missing service hosts.");
        view.Apps.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.Query.Text = "Daybreak";
        if (view.Rows.Items.Count == 0) throw new InvalidOperationException("Resource search unavailable.");
        view.CpuPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // The collapsed ScrollViewer creates its presenter on the next layout pass.
        view.UpdateLayout();
        if (view.HasReading || !view.ShowingCpu || !view.CpuDetail.IsVisible || view.CpuDetail.ActualHeight <= 0)
            throw new InvalidOperationException("Daybreak CPU panel did not open.");
        if (view.CpuDetail.Areas.Items.Count != view.CpuDetail.Readings.Length ||
            !view.CpuDetail.Readings.Any(p => p.Area == CpuArea.Diagnostics && p.Calls > 0))
            throw new InvalidOperationException("Daybreak CPU counters unavailable.");
        view.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ShowDaybreakMemory();
        UpdateLayout();
        if (!view.ShowingMemory || view.Profiler is not { Last.Desktop.Resident: > 0 } memoryPanel ||
            !memoryPanel.IsVisible || memoryPanel.ActualWidth<300)
            throw new InvalidOperationException("Daybreak memory panel did not open.");
        memoryPanel.Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (memoryPanel.Last!.Helper != null && memoryPanel.Last.Recovery==null)
            throw new InvalidOperationException("Attached recovery helper could not be measured.");
        view.ProfileBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AllProcesses.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (view.HasReading || _shell && (CloseApp.IsVisible || EndTask.IsVisible || StartupTab.IsVisible))
            throw new InvalidOperationException("Resource lifecycle or shell controls.");
    }

    private void ScopeClick(object sender, RoutedEventArgs e)
    {
        if (_shell && sender != AllProcesses && sender != ResourceTab) return;
        var next = sender == ResourceTab ? Scope.Resources : sender == StartupTab ? Scope.Startup : sender == BackgroundTab ? Scope.Background :
            sender == Codex ? Scope.Codex : Scope.All;
        if (_scope == next || _acting) return;
        bool fresh = next is Scope.Startup or Scope.Background or Scope.Resources ||
            _scope is Scope.Startup or Scope.Background or Scope.Resources;
        _scope = next;
        bool background = next == Scope.Background;
        var lastColumn = background ? ProcessSort.Priority : ProcessSort.Threads;
        _columns[^1] = (ByThreads, lastColumn, background ? "Priority" : "Threads");
        if (_sort is ProcessSort.Priority or ProcessSort.Threads) _sort = lastColumn;
        _codex = null;
        if (fresh)
        {
            StopSampling();
            _snapshot = null;
            Rows.ItemsSource = null;
            Empty.Text = _paused ? "Resume to read this list." : "Reading processes…";
            Empty.Visibility = Visibility.Visible;
            Report.Text = "";
            CodexTotals.Text = "Codex";
            Activity.Text = "";
        }
        if (next == Scope.Resources && _resources == null)
        {
            _resources = new ResourceView(_canFocus);
            ResourceHost.Children.Add(_resources);
        }
        ResourceHost.Visibility = next == Scope.Resources ? Visibility.Visible : Visibility.Collapsed;
        ProcessesPanel.Visibility = next is Scope.Startup or Scope.Resources ? Visibility.Collapsed : Visibility.Visible;
        StartupPanel.Visibility = next == Scope.Startup ? Visibility.Visible : Visibility.Collapsed;
        CodexPanel.Visibility = next == Scope.Codex ? Visibility.Visible : Visibility.Collapsed;
        BackgroundHint.Visibility = ChangePriority.Visibility = next == Scope.Background ? Visibility.Visible : Visibility.Collapsed;
        CloseApp.Visibility = _shell || next == Scope.Background ? Visibility.Collapsed : Visibility.Visible;
        if (next == Scope.Codex && _snapshot != null) ShowCodex(_snapshot);
        UpdateLiveStatus();
        Headers();
        if (Query.Text.Length == 0) Display(reset: true);
        else Query.Clear();
        SelectionChanged();
        if (fresh) RefreshMode();
    }

    private void ShowCodex(ProcessSnapshot sample)
    {
        var (pulse, privacy) = _readPulse?.Invoke() ?? (null, false);
        var data = _codex = CodexActivity.Build(sample, pulse, privacy);
        var count = data.Processes.Count;
        string memory = data.WorkingSet == null ? "—" : $"{data.WorkingSet.Value / 1048576d:N0} MiB";
        double? peak = data.Processes.Max(p => p.Gpu);
        CodexTotals.Text = $"Codex  ·  {count} {(count == 1 ? "process" : "processes")}  ·  {ProcessLine.Percent(data.Cpu)} CPU  ·  {memory} RAM  ·  {ProcessLine.Percent(peak)} peak GPU";
        Activity.Text = _readPulse == null ? "Open from Daybreak to include Agent Pulse activity." :
            !data.HasPulse || data.Total == 0 ? "No selected Codex activity available." :
            $"{data.Total} selected {(data.Total == 1 ? "thread" : "threads")}  ·  {data.Active} active  ·  {data.Waiting} waiting  ·  {data.Idle} idle" +
            (data.Errors > 0 ? $"  ·  {data.Errors} error" : "") +
            (data.Stale + data.Unknown > 0 ? $"  ·  {data.Stale + data.Unknown} stale or unknown" : "");
    }

    private void ShowPulse(object sender, RoutedEventArgs e) => _openPulse?.Invoke();

    private void SelectionChanged()
    {
        if (_shell) return;
        var line = Rows.SelectedItem as ProcessLine;
        bool background = _scope == Scope.Background;
        bool available = !_acting && (background ? ProcessActions.BackgroundCandidate(line) : ProcessActions.Candidate(line));
        CloseApp.IsEnabled = !background && available;
        EndTask.IsEnabled = available;
        bool restore = line?.Priority == 0x4000;
        ChangePriority.Content = restore ? "Restore normal…" : "Lower priority…";
        ChangePriority.IsEnabled = available && background && ProcessActions.BackgroundCandidate(line,
            restore ? BackgroundAction.Normal : BackgroundAction.BelowNormal);
        Selection.Text = line == null ? "Select a process to manage it." :
            line.Group ? "Expand the group and select one process." :
            available ? $"{line.Name}  ·  PID {line.Pid}" + (background ? $"  ·  {line.PriorityName}" : "") :
            "This process can’t be managed here.";
        Selection.ToolTip = Selection.Text;
        Selection.SetResourceReference(ForegroundProperty, "DbMuted");
    }

    private void ActionClick(object sender, RoutedEventArgs e)
    {
        if (_shell) return;
        if (_acting || _closed || _scope == Scope.Startup || Rows.SelectedItem is not ProcessLine row) return;
        bool background = _scope == Scope.Background;
        bool endTask = sender == EndTask;
        var action = endTask ? BackgroundAction.EndTask :
            row.Priority == 0x4000 ? BackgroundAction.Normal : BackgroundAction.BelowNormal;
        if (background ? (!endTask && sender != ChangePriority) || !ProcessActions.BackgroundCandidate(row, action)
                       : (!endTask && sender != CloseApp) || !ProcessActions.Candidate(row)) return;
        string name = $"{row.Name} (PID {row.Pid})";
        string title = endTask ? "End task" : background ? "Change priority" : "Close app";
        string question = endTask && background ?
            $"End {name} immediately?\n\nThis may interrupt an open app or lose unsaved work. The app may restart this process. Startup settings stay unchanged." :
            endTask ?
            $"End {name} immediately?\n\nUnsaved work may be lost. Related work may stop. This does not change startup settings." :
            background ? $"Set {name} to {(action == BackgroundAction.Normal ? "Normal" : "Below normal")} priority?\n\nThis applies only to the running process. You can change it back from Background." :
            $"Ask {name} to close?\n\nThe app may prompt you to save your work.";
        _acting = true;
        try
        {
            // Capture the selected instance before showing a dialog. Its row can move as usage changes.
            bool Confirm() => MessageBox.Show(this, question, title, MessageBoxButton.YesNo,
                endTask ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            var result = background ? ProcessActions.RunBackground(row, action, Confirm) : ProcessActions.Run(row, endTask, Confirm);
            if (_closed) return;
            Rows.SelectedItem = null;
            Selection.Text = result.Message;
            Selection.ToolTip = result.Message;
            Selection.SetResourceReference(ForegroundProperty, result.Success ? "DbPositive" : "DbWarning");
        }
        finally { _acting = false; }
        if (!_paused && !_closed) Read();
    }

    private void SortClick(object sender, RoutedEventArgs e)
    {
        var key = _columns.First(column => column.Button == sender).Key;
        if (key == ProcessSort.Pid) _group = false;
        _descending = key == _sort ? !_descending : key is not (ProcessSort.Name or ProcessSort.Pid);
        _sort = key;
        Headers();
        Display(reset: true);
    }

    private void GroupingClick(object sender, RoutedEventArgs e)
    {
        _group = sender == Grouped;
        if (_group && _sort == ProcessSort.Pid) { _sort = ProcessSort.Memory; _descending = true; }
        Headers();
        Display(reset: true);
    }

    private void FreezeClick(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        Freeze.Content = _paused ? "Resume" : "Pause";
        Mode.Text = _paused ? "Paused" : "Refreshing";
        Indicator.SetResourceReference(Shape.FillProperty, _paused ? "DbWarning" : "DbMuted");
        RefreshMode();
    }

    private void ClearClick(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }
    private void OpenWindows(object sender, RoutedEventArgs e) { if (!_shell) SystemLinks.Open("taskmgr"); }
}
