using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal sealed record ProjectContext(Profile Settings, string? CurrentId, WorkProfile? Active,
    PulseSnapshot Pulse, AttentionSnapshot Attention);

internal sealed partial class ProjectCentre : Window
{
    private readonly Func<ProjectContext> _context;
    private readonly Action<string> _dispatch;
    private readonly Action<Workspace> _restore, _agents;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
    private ProjectSource[] _sources = [];
    private ProjectSource? _selected;
    private ProjectJournal? _journal;
    private string[] _roots = [];
    private CancellationTokenSource? _scan;
    private ProcessMonitor? _monitor;
    private bool _closed, _sampling, _loading;
    private string? _lastActive;
    private (DateTime Workspaces, DateTime Places) _stamp;
    private WindowState _restoreState = WindowState.Normal;
    internal bool Editing { get; private set; }

    internal ProjectCentre(Func<ProjectContext> context, Action<string> dispatch,
        Action<Workspace> restore, Action<Workspace> agents)
    {
        _context = context;
        _dispatch = dispatch;
        _restore = restore;
        _agents = agents;
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(area.Width, MinWidth);
        MinHeight = Math.Min(area.Height, MinHeight);
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        BuildFilters();
        _timer.Tick += (_, _) => Sample();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) Stop();
            else
            {
                _restoreState = WindowState;
                if (!_loading) LibraryChanged();
            }
        };
        Closed += (_, _) => { _closed = true; Stop(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.IsRepeat || Editing || Pick.ContextMenu?.IsOpen == true) return;
            if (e.Key == Key.F5) Reload(_selected?.Key);
            else if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control && _sources.Length > 0)
                PickClick(Pick, e);
            else if (e.Key == Key.Escape) Close();
            else return;
            e.Handled = true;
        };
    }

    internal void BringForward(string? workspaceId)
    {
        _loading = true;
        if (WindowState == WindowState.Minimized) WindowState = _restoreState;
        _loading = false;
        Activate();
        var current = workspaceId ?? _context().CurrentId;
        Reload(current == null ? _selected?.Key : "workspace:" + current);
    }

    internal void LibraryChanged()
    {
        if (_closed || Editing || WindowState == WindowState.Minimized) return;
        var context = _context();
        string? id = context.CurrentId;
        // Closing unrelated Start panels should not rescan Git or reset CPU baselines.
        if (_timer.IsEnabled && !context.Settings.PulsePrivate && id == _lastActive &&
            _stamp != default && _stamp == LibraryStamp())
        {
            UpdateAgents(context);
            return;
        }
        Reload(id != null && id != _lastActive ? "workspace:" + id : _selected?.Key);
    }

    private static (DateTime, DateTime) LibraryStamp()
    {
        try
        {
            return (File.GetLastWriteTimeUtc(Path.Combine(Profile.Folder, WorkspaceStore.FileName)),
                File.GetLastWriteTimeUtc(Path.Combine(Profile.Folder, "start.json")));
        }
        catch (Exception ex) when (DataError(ex)) { return default; }
    }

    private void Stop()
    {
        _timer.Stop();
        _monitor?.Dispose();
        _monitor = null;
        _scan?.Cancel();
        _scan?.Dispose();
        _scan = null;
    }

    private static bool DataError(Exception error) => error is IOException or JsonException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private void Reload(string? key)
    {
        if (_closed || Editing) return;
        Stop();
        var data = _context();
        if (data.Settings.PulsePrivate) { Close(); return; }
        _lastActive = data.CurrentId;
        _stamp = LibraryStamp();
        Warn("");
        var store = new WorkspaceStore();
        var start = new StartLibrary();
        try { store = WorkspaceStore.Load(Profile.Folder); }
        catch (Exception ex) when (DataError(ex)) { Warn("Couldn’t read workspaces. The library is unchanged."); }
        try { start = StartLibrary.Load(Profile.Folder); }
        catch (Exception ex) when (DataError(ex)) { Warn("Couldn’t read the Start project list."); }
        _sources = ProjectSource.List(store, start, data.Settings, data.CurrentId);
        Pick.ContextMenu = null;
        _selected = _sources.FirstOrDefault(s => s.Key == key) ?? _sources.FirstOrDefault();
        _journal = null;
        ProjectHeader.Visibility = Page.Visibility = _selected == null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = _selected == null ? Visibility.Visible : Visibility.Collapsed;
        if (_selected == null) return;
        try { _journal = ProjectJournal.Load(_selected.JournalRoot(Profile.Folder), _selected.Id); }
        catch (Exception ex) when (DataError(ex)) { Warn("Couldn’t read the project journal. It has been left untouched."); }
        PresentProject(_selected, _journal);
        _timer.Start();
        if (_selected.Layout is { Windows.Length: > 0 }) _monitor = new ProcessMonitor(includeGpu: false);
        Sample();
        if (_roots.Length > 0) ReadFolders();
    }

    private void Warn(string message)
    {
        Warning.Text = message;
        Warning.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ReadFolders()
    {
        _scan = new CancellationTokenSource();
        var token = _scan.Token;
        try
        {
            var result = await ProjectFolders.ReadAsync(_roots, token);
            if (!token.IsCancellationRequested && !_closed) PresentFolders(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested && !_closed)
                PresentFolders(new FolderOverview([], [], "Couldn’t inspect these folders. Refresh to retry."));
        }
    }

    private async void Sample()
    {
        if (_closed || Editing || WindowState == WindowState.Minimized || _selected == null) return;
        var data = _context();
        if (data.Settings.PulsePrivate) { Close(); return; }
        UpdateAgents(data);
        if (_sampling || _monitor is not { } monitor || _selected.Layout is not { } layout) return;
        _sampling = true;
        try
        {
            var rows = await Task.Run(() =>
            {
                var windows = ProjectActivity.CaptureWindows();
                var sample = monitor.Sample();
                return ProjectActivity.Applications(layout, windows, sample.Processes);
            });
            if (!_closed && _monitor == monitor) PresentApplications(rows);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed && _monitor == monitor)
            {
                AppRows.Children.Clear();
                SampleTime.Text = "Window readings unavailable. Retrying…";
            }
        }
        finally
        {
            _sampling = false;
            if (!_closed && _monitor != null && _monitor != monitor) _ = Dispatcher.InvokeAsync(Sample);
        }
    }

    private void PickClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, PlacementTarget = Pick };
        foreach (var source in _sources)
        {
            var label = source.Layout == null ? "Project folder" : "Workspace";
            var button = new MenuItem
            {
                Header = Line($"{source.Name}   ·   {label}", Theme.Ink, 14),
                IsChecked = source.Key == _selected?.Key, MaxWidth = 530,
                ToolTip = source.Place?.Folder ?? source.Name
            };
            button.Click += (_, _) => { if (_selected?.Key != source.Key) Reload(source.Key); };
            menu.Items.Add(button);
        }
        Pick.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } source || _journal == null || Editing || _context().Settings.PulsePrivate) return;
        var dialog = new ProjectJournalEditor(this, source.Name, _journal);
        Editing = true;
        try
        {
            if (dialog.ShowDialog() != true || dialog.Result is not { } next) return;
            next.Save(source.JournalRoot(Profile.Folder), source.Id);
        }
        catch (Exception ex) when (DataError(ex))
        {
            Warn("The journal changed or couldn’t be saved. Refresh before editing again.");
            return;
        }
        finally { Editing = false; }
        Reload(source.Key);
    }

    private void OpenFolder(string path, ProjectFile? file = null)
    {
        if (_closed || _context().Settings.PulsePrivate || !_roots.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        try
        {
            ProcessStartInfo? start = null;
            if (file == null && ProjectFolders.SafeDirectory(path))
                start = new WorkspaceTarget(WorkspaceTarget.Folder, path).StartInfo();
            else if (file != null && ProjectSource.ResolveFile(file, _roots) is string selected)
                start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                    { UseShellExecute = false, Arguments = $"/select,\"{selected}\"" };
            if (start == null) { Warn("This item is no longer available. Refresh to check the folder."); return; }
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (DataError(ex) || ex is InvalidOperationException or Win32Exception)
        { Warn("Couldn’t show this item in File Explorer."); }
    }

    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (_selected?.Layout is { } workspace) _restore(workspace);
        else if (_selected?.Place is { } place) OpenFolder(place.Folder);
    }
    private void LinkClick(object sender, RoutedEventArgs e) { if (_selected?.Layout is { } workspace) _agents(workspace); }
    private void TasksClick(object sender, RoutedEventArgs e) => _dispatch("tasks");
    private void AttentionClick(object sender, RoutedEventArgs e) => _dispatch("attention");
    private void ManageClick(object sender, RoutedEventArgs e) => _dispatch("open-workspaces");
    private void RefreshClick(object sender, RoutedEventArgs e) => Reload(_selected?.Key);
}
