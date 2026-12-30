using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed partial class PerformanceWindow : Window
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly Queue<PerformanceReading> _history = new();
    private readonly Func<int?> _guard;
    private readonly Func<SearchIndexStats?> _index;
    private readonly Func<string?> _windowStats;
    private readonly bool _shell;
    private PerformanceSampler? _reader;
    private PerformanceReading? _previous;
    private bool _reading, _paused, _closed;
    private readonly RefreshSchedule _refresh = new();

    internal PerformanceWindow(bool shell, Action tasks, Action controls, Func<int?>? guard = null,
        Func<SearchIndexStats?>? index = null, Func<string?>? windowStats = null)
    {
        InitializeComponent();
        _shell = shell;
        _guard = guard ?? (() => null);
        _index = index ?? (() => null);
        _windowStats = windowStats ?? (() => null);
        Tasks.Click += (_,_) => tasks();
        Controls.Click += (_,_) => controls();
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        SizeChanged += (_,_) => Figures.Columns = ActualWidth < 641 ? 2 : 4;
        _timer.Tick += (_,_) => Sample();
        Activated += (_,_) => { if (_refresh.Activity != ViewActivity.Live) Sample(); };
        IsVisibleChanged += (_,_) => Sync();
        StateChanged += (_,_) => Sync();
        Closed += (_,_) => { _closed = true; Sync(); };
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Close(); }
        };
    }

    private void PauseClick(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        Breakdown.Reset.IsEnabled = !_paused;
        Pause.Content = _paused ? "Resume" : "Pause";
        Sync();
    }

    private void Sync()
    {
        if (_closed || _paused || !IsVisible || WindowState == WindowState.Minimized)
        {
            _timer.Stop();
            _reader = null;
            _previous = null;
            Live.Text = "Paused";
            return;
        }
        if (_reader != null) return;
        _reader = new();
        _refresh.Reset();
        var now = DateTimeOffset.Now;
        foreach (var graph in new[] { AppCpu, AppRam, SystemCpu, SystemMemory }) graph.Add(now,null);
        _timer.Start();
        Sample();
    }

    private async void Sample()
    {
        if (_reading || _reader is not { } reader) return;
        bool due = _refresh.Due(Environment.TickCount64, 2, VisualRefresh.Activity(this));
        Live.Text = _refresh.Label;
        if (!due) return;
        _reading = true;
        try
        {
            int? guardId = _guard();
            var reading = await Task.Run(() => reader.Read(guardId));
            if (_reader != reader) return;
            if (reading == null) { Stamp.Text = "Retrying…"; return; }
            Present(reading, _index(), FolderSearchWindow.LocalStats);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (_reader == reader) Stamp.Text = "Counters unavailable. Retrying…"; }
        finally { _reading = false; }
    }

    private const double MiB = 1048576;
    private static string Mi(long bytes) => $"{bytes / MiB:N1} MiB";
    private static string Percent(double? value) => value.HasValue ? $"{value:0.00}%" : "—";
    private static string Search(string label, SearchIndexStats stats)
    {
        string state = stats.Building ? "Indexing…" : stats.Watchers == 0 && stats.Files == 0 && stats.Milliseconds == 0
            ? "No index loaded" : (stats.Files == 1 ? "1 file" : $"{stats.Files:N0} files") +
                (stats.Watchers == 1 ? "  ·  1 watcher  ·  " : $"  ·  {stats.Watchers} watchers  ·  ") +
                (!stats.Incremental ? "Full scan" : stats.Changes == 1 ? "1 change" : $"{stats.Changes:N0} changes") +
                $" in {stats.Milliseconds:N1} ms" +
                SearchFeedback.Timing(stats.Engine, stats.QueryMilliseconds);
        if (stats.PackedBytes > 0)
            state += "  ·  Packed names " + (stats.PackedBytes < 1024 ? $"{stats.PackedBytes} B" :
                stats.PackedBytes < MiB ? $"{stats.PackedBytes/1024d:N1} KiB" : Mi(stats.PackedBytes));
        return label + "   ·   " + state;
    }

    internal void Present(PerformanceReading data, SearchIndexStats? start, SearchIndexStats? files)
    {
        Breakdown.Refresh();
        var now = data.At;
        if (_previous?.At > now) _history.Clear();
        while (_history.TryPeek(out var first) && ((now - first.At).TotalSeconds > 60 || _history.Count >= 31))
            _history.Dequeue();
        _history.Enqueue(data);
        Cpu.Text = Percent(data.TotalCpu);
        Memory.Text = Mi(data.Working);
        PrivateBytes.Text = Mi(data.Private);
        Handles.Text = data.Handles.ToString("N0");
        var peak = _history.Max(v => v.Working);
        var mean = _history.Average(v => v.TotalCpu);
        AppRam.Ceiling = Math.Max(64, 64 * Math.Ceiling(peak / MiB / 64));
        AppCpu.Ceiling = Math.Max(1, Math.Ceiling(_history.Max(v => v.TotalCpu) ?? 0));
        CpuMean.Text = $"CPU mean {Percent(mean)}  ·  scale 0–{AppCpu.Ceiling:0}%";
        RamPeak.Text = $"RAM peak {Mi(peak)}  ·  scale 0–{AppRam.Ceiling:0} MiB";
        Parts.Text = (_shell ? "Shell" : "App") + $"   {Percent(data.Cpu)} CPU   ·   {Mi(data.Main.Working)} RAM" +
            (data.Guard is { } guard ? $"      Guard   {Percent(data.GuardCpu)} CPU   ·   {Mi(guard.Working)} RAM" : "");
        WindowUpdates.Text = _windowStats() ?? "Window tracking inactive";
        Heap.Text = $"Managed heap   {Mi(data.Managed)}";
        if (_previous is { } prev && data.Allocated >= prev.Allocated &&
            (now - prev.At).TotalSeconds is > .1 and < 12)
            Heap.Text += $"    ·    Allocating {(data.Allocated - prev.Allocated) / MiB / (now-prev.At).TotalSeconds:N2} MiB/s";
        _previous = data;
        PcCpu.Text = "CPU   " + Percent(data.SystemCpu);
        PcRam.Text = "Memory   " + Percent(data.SystemRam);
        void Draw(UsageGraph graph, string label, double? value)
        {
            graph.Add(now,value);
            AutomationProperties.SetName(graph,label+", last 60 seconds");
        }
        Draw(AppCpu,"Daybreak CPU "+Cpu.Text,data.TotalCpu);
        Draw(AppRam,"Daybreak RAM "+Memory.Text,data.Working / MiB);
        Draw(SystemCpu,PcCpu.Text,data.SystemCpu);
        Draw(SystemMemory,PcRam.Text,data.SystemRam);
        var lines = new List<string>();
        if (start != null) lines.Add(Search(_shell ? "Shell" : "Start", start));
        if (files != null) lines.Add(Search("Files",files));
        Index.Text = lines.Count > 0 ? string.Join(Environment.NewLine,lines) :
            "No active index. Use Ctrl+Shift+F in Daybreak Files to search a folder.";
        Index.ToolTip = SearchFeedback.TimingHint + "\nPacked names counts native rows and path data. File metadata, Unicode fallback and the rest of Daybreak are excluded.";
        Stamp.Text = $"Updated {now:HH:mm:ss}";
    }

    internal async Task ExerciseAsync()
    {
        if (!ShellTrial.Hosted || !_shell) throw new InvalidOperationException();
        for (int i = 0; i < 60 && _history.Count == 0; i++) await Task.Delay(50);
        if (_history.Count == 0 || _history.Last().Working <= 0 || !_timer.IsEnabled)
            throw new InvalidOperationException("No resource reading.");
        if (Breakdown.Areas.Items.Count < 2) throw new InvalidOperationException("CPU details missing.");
        Pause.RaiseEvent(new(System.Windows.Controls.Button.ClickEvent));
        if (_timer.IsEnabled || _reader != null || Breakdown.Reset.IsEnabled)
            throw new InvalidOperationException("Sampler did not pause.");
        Pause.RaiseEvent(new(System.Windows.Controls.Button.ClickEvent));
        if (!_timer.IsEnabled) throw new InvalidOperationException("Sampler did not resume.");
    }
}
