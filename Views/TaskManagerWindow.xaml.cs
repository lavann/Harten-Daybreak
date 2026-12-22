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
    private bool _codexOnly, _acting, _refreshingRows;
    private bool _reading, _closed, _paused, _group = true, _descending = true;
    private ProcessSort _sort = ProcessSort.Memory;
    private WindowState _restore = WindowState.Normal;

    internal TaskManagerWindow(Func<(PulseSnapshot? Pulse, bool Private)>? readPulse = null, Action? openPulse = null)
    {
        InitializeComponent();
        _readPulse = readPulse;
        _openPulse = openPulse;
        PulseButton.Visibility = openPulse == null ? Visibility.Collapsed : Visibility.Visible;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        _columns = [(ByName, ProcessSort.Name, "Name"), (ByPid, ProcessSort.Pid, "PID"),
            (ByCpu, ProcessSort.Cpu, "CPU"), (ByMemory, ProcessSort.Memory, "Memory"), (ByGpu, ProcessSort.Gpu, "GPU"),
            (ByThreads, ProcessSort.Threads, "Threads")];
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
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            { Query.Focus(); Query.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                if (Query.Text.Length > 0) Query.Clear();
                else Close();
                e.Handled = true;
            }
        };
        _timer.Tick += (_, _) => Read();
        IsVisibleChanged += (_, _) => RefreshMode();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _restore = WindowState;
            RefreshMode();
        };
        Closed += (_, _) => { _closed = true; RefreshMode(); };
    }

    internal void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = _restore;
        Activate();
    }

    private void RefreshMode()
    {
        if (_closed || !IsVisible || WindowState == WindowState.Minimized || _paused)
        {
            _timer.Stop();
            _monitor?.Dispose();
            _monitor = null;
            return;
        }
        if (_monitor != null) return;
        _monitor = new ProcessMonitor();
        _timer.Start();
        // Standalone startup can make the window visible before the dispatcher loop starts.
        Dispatcher.InvokeAsync(Read, DispatcherPriority.Background);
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
        finally { _reading = false; }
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
        if (_codexOnly) ShowCodex(sample);
        Mode.Text = "Live · 2 s";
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
        var source = _codexOnly ? _codex?.Processes ?? [] : _snapshot.Processes;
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
        if (reset || (previous != null && Rows.SelectedItem == null)) SelectionChanged();
        int matches = lines.Where(p => !p.Nested).Sum(p => p.Count);
        int total = source.Count;
        string count = matches == total ? $"{total:N0}" : $"{matches:N0} of {total:N0}";
        Report.Text = $"{count} {(total == 1 ? "process" : "processes")}   ·   Updated {_snapshot.Timestamp.ToLocalTime():HH:mm:ss}";
        Empty.Text = total > 0 ? "No matching processes." :
            _codexOnly ? "No Codex processes detected." : "Process list unavailable. Retrying…";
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
        foreach (var button in new[] { Grouped, Individual, AllProcesses, Codex })
        {
            bool active = button == Grouped ? _group : button == Individual ? !_group : button == Codex ? _codexOnly : !_codexOnly;
            button.SetResourceReference(BackgroundProperty, active ? "DbAccent" : "DbSoft");
            button.SetResourceReference(ForegroundProperty, active ? "DbAccentInk" : "DbInk");
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
    }

    private void ScopeClick(object sender, RoutedEventArgs e)
    {
        if (_codexOnly == (sender == Codex)) return;
        _codexOnly = sender == Codex;
        _codex = null;
        CodexPanel.Visibility = _codexOnly ? Visibility.Visible : Visibility.Collapsed;
        if (_codexOnly && _snapshot != null) ShowCodex(_snapshot);
        Headers();
        if (Query.Text.Length == 0) Display(reset: true);
        else Query.Clear();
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
        var line = Rows.SelectedItem as ProcessLine;
        bool available = !_acting && ProcessActions.Candidate(line);
        CloseApp.IsEnabled = EndTask.IsEnabled = available;
        Selection.Text = line == null ? "Select a process to manage it." :
            line.Group ? "Expand the group and select one process." :
            available ? $"{line.Name}  ·  PID {line.Pid}" : "This process can’t be managed here.";
        Selection.ToolTip = Selection.Text;
        Selection.SetResourceReference(ForegroundProperty, "DbMuted");
    }

    private void ActionClick(object sender, RoutedEventArgs e)
    {
        if (_acting || _closed || Rows.SelectedItem is not ProcessLine row || !ProcessActions.Candidate(row)) return;
        bool endTask = sender == EndTask;
        string name = $"{row.Name} (PID {row.Pid})";
        string question = endTask ?
            $"End {name} immediately?\n\nUnsaved work will be lost. Other windows or background tasks in this process may also stop." :
            $"Ask {name} to close?\n\nThe app may prompt you to save your work.";
        _acting = true;
        try
        {
            // Capture the selected instance before showing a dialog. Its row can move as usage changes.
            var result = ProcessActions.Run(row, endTask, () =>
                MessageBox.Show(this, question, endTask ? "End task" : "Close app",
                    MessageBoxButton.YesNo, endTask ? MessageBoxImage.Warning : MessageBoxImage.Question,
                    MessageBoxResult.No) == MessageBoxResult.Yes);
            if (_closed) return;
            Rows.SelectedItem = null;
            Selection.Text = result.Message;
            Selection.ToolTip = result.Message;
            Selection.SetResourceReference(ForegroundProperty, result.Success ? "DbPositive" : "DbWarning");
        }
        finally { _acting = false; }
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
    private void OpenWindows(object sender, RoutedEventArgs e) => SystemLinks.Open("taskmgr");
}
