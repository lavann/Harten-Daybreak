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
    private bool _reading, _closed, _paused, _group = true, _descending = true;
    private ProcessSort _sort = ProcessSort.Memory;
    private WindowState _restore = WindowState.Normal;

    internal TaskManagerWindow()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        _columns = [(ByName, ProcessSort.Name, "Name"), (ByPid, ProcessSort.Pid, "PID"),
            (ByCpu, ProcessSort.Cpu, "CPU"), (ByMemory, ProcessSort.Memory, "Memory"),
            (ByThreads, ProcessSort.Threads, "Threads")];
        Headers();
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
        if (_reading || _monitor is not { } source) return;
        _reading = true;
        try
        {
            var sample = await Task.Run(source.Sample);
            if (_monitor != source) return;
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
        CpuGraph.Add(sample.Timestamp, sample.Cpu);
        RamGraph.Add(sample.Timestamp, sample.Memory);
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
        var lines = ProcessList.Build(_snapshot.Processes, Query.Text, _sort, _descending, _expanded, _group);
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
        int matches = lines.Where(p => !p.Nested).Sum(p => p.Count);
        int total = _snapshot.Processes.Count;
        string count = matches == total ? $"{total:N0}" : $"{matches:N0} of {total:N0}";
        Report.Text = $"{count} {(total == 1 ? "process" : "processes")}   ·   Updated {_snapshot.Timestamp.ToLocalTime():HH:mm:ss}";
        Empty.Text = total == 0 ? "Process list unavailable. Retrying…" : "No matching processes.";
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
        foreach (var button in new[] { Grouped, Individual })
        {
            bool active = (button == Grouped) == _group;
            button.SetResourceReference(BackgroundProperty, active ? "DbAccent" : "DbSoft");
            button.SetResourceReference(ForegroundProperty, active ? "DbAccentInk" : "DbInk");
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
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
