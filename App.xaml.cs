using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App : Application
{
    private Profile _profile = new();
    private readonly MachineMeter _meter = new();
    private AgentProviders _reader = new();
    private readonly WorkspaceFocus _focus = new();
    private readonly WorkSession _work = new();
    private readonly FileSearchCache _fileSearch = new();
    private readonly WorkspaceActivity _activity = new();
    private readonly RefreshSchedule _meterSchedule = new();
    private PulseSnapshot _allAgents = new([], DateTimeOffset.MinValue, null);
    private PulseDetails? _details;
    private TaskManagerWindow? _tasks;
    private PerformanceWindow? _performance;
    private long? _lastDetailed;
    private ControlCentre? _controls;
    private ShellHome? _shellPreview;
    private FilesWindow? _files;
    private readonly DiskSession _diskSession=new();

    private void ShowFiles(string? folder = null, string? selected = null)
    {
        if (_terminating || (folder != null && _profile.PulsePrivate)) return;
        if (_files == null)
        {
            OpenFilesWindow(new FilesWindow(false, folder) { InitialSelection = selected, PrivateSearch = _profile.PulsePrivate });
        }
        else if (folder != null) _files.Reveal(folder, selected);
        if (_files?.WindowState == WindowState.Minimized) _files.WindowState = WindowState.Normal;
        _files?.Activate();
    }
    private void OpenFilesWindow(FilesWindow window)
    {
        _diskSession.Reveal=ShowFiles;
        _diskSession.Changed=()=>_bar?.SetTaskbarClock(DateTime.Now);
        window.AttachDisk(_diskSession);
        window.OperationFinished += (key, text) => _notices.Post(key, "Daybreak Files", text, "daybreak-files");
        window.SpawnFiles=OpenFilesWindow;
        window.Activated+=(_,_)=>_files=window;
        _files = window;
        window.Closed += (_, _) => { if (_files==window) _files=Windows.OfType<FilesWindow>().FirstOrDefault(w=>w!=window); };
        window.Show();
    }
    private PulseSnapshot _snapshot = new([], DateTimeOffset.Now, null);
    private DateTimeOffset _nextPulse = DateTimeOffset.MinValue;
    private bool _readingPulse;
    private bool _eventPending;
    private AgentConnections? _connections;
    private readonly List<DesktopHost> _hosts = [];
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromSeconds(2) };
    private Board _board = null!;
    private Window _preview = null!;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _icon;
    private CancellationTokenSource? _weather;
    private DateTimeOffset _nextForecast = DateTimeOffset.MinValue;
    private bool _sampling;
    private volatile bool _dialogOpen;
    private Mutex? _instance;
    private Rect _area;
    private bool Desktop => _hosts.Count > 0;
    private Window? DialogOwner => Desktop ? null : _preview;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--decision-hook", ..])
        {
            if (e.Args is [_,var provider]) DecisionPipe.RunHook(provider).GetAwaiter().GetResult();
            Shutdown();
            return;
        }
        if (e.Args is ["--taskbar-guard", ..]) { Shutdown(TaskbarGuard.Run(e.Args)); return; }
        DaybreakCpu.Launch();
        if (e.Args is ["--shell-session", ..]) { ReplacementWorker.Start(this, e.Args); return; }
        // A prototype session never enters the regular sidebar, tray,
        // personal settings, search, weather or agent startup path.
        if (e.Args is ["--shell-preview"] or ["--shell-preview", _])
        {
            Theme.Apply(e.Args.Length == 2 ? e.Args[1] : "Harten");
            var preview = new ShellHome(trial: false);
            MainWindow = preview;
            preview.Closed += (_, _) => Shutdown();
            preview.Show();
            return;
        }
        if (e.Args is ["--shell-lab"] or ["--shell-vm-check"] or ["--shell-vm-endurance"])
        {
            ShellTrial.Start(this, check: e.Args[0] != "--shell-lab", endurance:e.Args[0]=="--shell-vm-endurance");
            return;
        }
        if (e.Args is ["--shell-display", ..]) { ShellWorker.Start(this, e.Args); return; }
        if (e.Args is ["--shell-vm-owner", var supervisor]) { CommandBar.GuardCrashOwner(this, supervisor); return; }
        if (e.Args is ["--shell-vm-tray", var token, var controller]) { CommandBar.TestTrayClient(this, token, controller); return; }
        if (e.Args is [var flag, ..] && flag.StartsWith("--shell-", StringComparison.Ordinal))
        { Shutdown(2); return; }
        if(e.Args is ["--files" or "--select",..])
        {
            if(e.Args.Length!=2){Shutdown(2);return;}
            try
            {
                var request=FileBrowser.Handoff(e.Args[0],e.Args[1]);
                _profile=Profile.Load(Profile.Folder);
                Theme.Apply(_profile.ThemeName);
                ShutdownMode=ShutdownMode.OnLastWindowClose;
                OpenFilesWindow(new FilesWindow(false,request.Folder)
                    {InitialSelection=request.Selection,PrivateSearch=_profile.PulsePrivate});
            }
            catch(Exception error) when(FilesWindow.Expected(error) || error is JsonException){Shutdown(2);}
            return;
        }
        if (e.Args is ["--controls"] or ["--controls", _])
        {
            Theme.Apply(e.Args.Length == 2 ? e.Args[1] : "Daybreak");
            var controls = new ControlCentre();
            MainWindow = controls;
            controls.Closed += (_, _) => Shutdown();
            controls.Show();
            return;
        }
        if (e.Args is ["--tasks"] or ["--tasks", _])
        {
            Theme.Apply(e.Args.Length == 2 ? e.Args[1] : "Daybreak");
            var tasks = new TaskManagerWindow();
            MainWindow = tasks;
            tasks.Closed += (_, _) => Shutdown();
            tasks.Show();
            return;
        }
        if (e.Args is ["--render", var path, ..])
        {
            try
            {
                Theme.Apply(e.Args.Length > 2 ? e.Args[2] : "Daybreak");
                if (e.Args is [_, _, _, "briefing"]) BriefingWindow.RenderSample(path);
                else RenderExample(path, e.Args is [_, _, _, "attention"]);
                Shutdown(0);
            }
            catch (Exception error) { Console.Error.WriteLine(error); Shutdown(1); }
            return;
        }

        if (ReplacementWorker.Running) { Shutdown(); return; }
        _instance = new Mutex(false, @"Local\Harten.Daybreak.448a3004", out var created);
        if (!created)
        {
            if (e.Args is not [SessionStartup.Argument])
                MessageBox.Show("Daybreak is running. Double-click the sunrise icon in the system tray to open it.", "Harten Daybreak");
            Shutdown();
            return;
        }
        try { _profile = Profile.Load(Profile.Folder); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show("Daybreak couldn't read its settings. The original file is untouched. Check or rename state.json in\n" + Profile.Folder, "Harten Daybreak");
            Shutdown(1);
            return;
        }

        LoadPersonalisation();
        StartActivity();
        _connections=new AgentConnections(Dispatcher,AgentChanged,
            ()=>RefreshAttention(force:true),true,
            ()=>!_terminating && TrialDesktop.On(TrialDesktop.Home) && TrialDesktop.Active(TrialDesktop.Home));
        _connections.Configure(_profile);
        _briefingHistory.Configure(_profile.PulseThreads,_profile.PulsePrivate);
        CreateBoard();
        _notices.Quiet = _profile.QuietNotifications;
        _work.Changed = WorkChanged;
        _activity.Changed = WorkspaceDesktopChanged;
        _board.ShowProfile(_profile, false);
        RefreshAttention(force: true);
        _board.ShowWeather(null, _profile.Weather);
        var area = SystemParameters.WorkArea;
        _preview = new Window
        {
            Title = "Harten Daybreak   ·   Preview",
            Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Daybreak.ico")),
            Content = _board, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = Math.Min(1536, area.Width * .94), Height = Math.Min(900, area.Height * .92),
            MinWidth = Math.Min(area.Width, 740), MinHeight = Math.Min(area.Height, 492)
        };
        _preview.Closed += (_, _) => Shutdown();
        _preview.PreviewKeyDown += (_, key) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (key.Key == Key.K) Dispatch("search");
            else if (key.Key == Key.P) Dispatch("pulse");
            else if (key.Key == Key.OemComma) Dispatch("settings");
            else return;
            key.Handled = true;
        };
        MainWindow = _preview;
        CreateTray();
        bool recovered = TaskbarGuard.RecoveryPending;
        RecoverTaskbar();
        bool signingIn = e.Args is [SessionStartup.Argument];
        bool desktopStart = e.Args is ["--desktop"] or ["--desktop","--pulse" or "--agent-search" or "--laptop"] || (_profile.CommandCentre && e.Args is not ["--preview"]);
        if (desktopStart) _preview.ShowActivated = false;
        _preview.Show();
        ConfigureStartShortcut();
        if (desktopStart) ShowDesktop();
        _pulse.Tick += Pulse;
        _pulse.Start();
        Pulse(null, EventArgs.Empty);
        StartSessions(signingIn,recovered);
        if (e.Args is ["--desktop", "--resources"]) Dispatch("resources");
        if (e.Args is ["--desktop", "--laptop"])
            Dispatcher.InvokeAsync(() => { Dispatch("controls"); _controls?.ShowLaptop(); }, DispatcherPriority.Background);
        if (e.Args is ["--desktop", "--memory"]) Dispatcher.InvokeAsync(() => Dispatch("memory"), DispatcherPriority.Background);
        if (e.Args is ["--desktop", "--pulse"] && _profile.PulseThreads.Length > 0)
            Dispatcher.InvokeAsync(() => Dispatch("pulse"), DispatcherPriority.Background);
        if (e.Args is ["--desktop","--agent-search"])
            Dispatcher.InvokeAsync(() => ToggleStart(chats:true), DispatcherPriority.Background);
    }

    private void CreateBoard()
    {
        Theme.Apply(_profile.ThemeName);
        _board = NewBoard();
        _board.Command = Dispatch;
        WireMoves();
        _board.AgentTile.ResizeStarted += StartPulseResize;
        _board.AgentTile.ResizeMoved += DragPulse;
        _board.AgentTile.ResizeEnded += EndPulseResize;
        _board.AgentTile.ResetSize += () => SavePulseSize(new PulseSize(1, 1));
        _board.AgentTile.AnswerRequested += OpenQuestion;
        _board.AgentTile.BriefingRequested += () => Dispatch("briefing");
    }

    private static Board NewBoard()
    {
        var picture = new BitmapImage(new Uri("pack://application:,,,/Assets/Daybreak.png"));
        return new Board { Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } };
    }

    // Render the actual controls with sample data, without reading a profile,
    // calling the weather service, touching Explorer or displaying any window.
    private static void RenderExample(string path, bool attention)
    {
        var board = NewBoard();
        var profile = new Profile
        {
            Weather = true, Tasks = ["Morning walk", "Water plants", "Buy coffee"],
            PulseThreads = ["sample"], PulseHeightFactor = 1.54,
            CommandCentre = attention, BarRight = true,
            Note = "Take the long way home by the lake.",
            Edited = new DateTimeOffset(new DateTime(2025, 10, 14, 8, 16, 0, DateTimeKind.Local))
        };
        board.ShowProfile(profile, false);
        board.Tick(new DateTime(2025, 10, 14, 8, 21, 0));
        board.ShowWeather(new Forecast(13, 3));
        FrameworkElement scene = board;
        if (attention)
        {
            var now = new DateTimeOffset(new DateTime(2025, 10, 14, 8, 21, 0, DateTimeKind.Local));
            var decision = new AgentEntry("00000000-0000-4000-8000-000000000001", "Release review",
                "Waiting", "Which build should we send to the test group?", now.AddMinutes(-3));
            var error = new AgentEntry("local:build", "Local · Build monitor", "Error", "Packaging the Windows build failed.", now.AddMinutes(-7));
            var review = new AgentEntry("00000000-0000-4000-8000-000000000002", "Design system",
                "Idle", "All four themes are ready for review.", now.AddMinutes(-19)) { Completed = true };
            var agents = new PulseSnapshot([decision, error, review,
                new("local:tests", "Local · Tests", "Active", "Checking keyboard navigation.", now),
                new("local:docs", "Local · Documentation", "Idle", "", now)], now, null);
            var queue = new AttentionSnapshot([new(decision, "Decision"), new(error, "Error"), new(review, "Review")], now, null, false, 0);
            board.ShowAgents(profile, agents, queue);
            board.Dock.Visibility = Visibility.Hidden;
            var strip = new CommandStrip();
            strip.Update(profile, agents, [9, 61, 42, 2], now.LocalDateTime);
            strip.UpdateAttention(queue);
            // Never enumerate real windows when generating public previews.
            var area = new WorkspaceBounds(0, 0, 1728, 972);
            LiveWindow Example(int id, string key, string name, string title, string state = "Normal") =>
                new(id, 1, title, new(key, name, $"example-{id}", "", "Example", area, area, state));
            var examples = SwitchList.Build([
                Example(1, "explorer", "File Explorer", "Design assets", "Maximized"),
                Example(2, "notepad", "Notepad", "Release notes"),
                Example(3, "calc", "Calculator", "Calculator", "Minimized"),
                Example(4, "explorer", "File Explorer", "Source files"),
                Example(5, "notepad", "Notepad", "Review checklist", "Minimized")
            ], 2, false);
            strip.Apps.Update(examples, w => SystemLinks.Icon(w.Info.AppKey), true, true);
            DockPanel.SetDock(strip, Dock.Right);
            scene = new DockPanel { Children = { strip, board } };
        }
        else board.AgentTile.Update(new PulseSnapshot([
            new("00000000-0000-4000-8000-000000000001", "Design system", "Active", "Checking colour contrast in dark mode", null),
            new("00000000-0000-4000-8000-000000000002", "Release notes", "Active", "Summarising changes since Friday", null),
            new("local:calendar", "Local · Calendar", "Idle", "Tests passed", null),
            new("00000000-0000-4000-8000-000000000004", "Navigation", "Idle", "Review complete", null)
        ], DateTimeOffset.Now, null), false);
        board.Readings([9, 61, 42, 2]);
        var size = new Size(1728, 972);
        scene.Measure(size);
        scene.Arrange(new Rect(size));
        scene.UpdateLayout();
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(scene);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        png.Save(stream);
    }

    private void CreateTray()
    {
        using var iconFile = GetResourceStream(new Uri("Assets/Daybreak.ico", UriKind.Relative)).Stream;
        _icon = new System.Drawing.Icon(iconFile, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        void Add(string label, string command) => menu.Items.Add(label, null, (_, _) => Dispatcher.InvokeAsync(() => Dispatch(command)));
        Add("Daybreak Start", "search");
        _startMenuItem = (Forms.ToolStripMenuItem)menu.Items[0]!;
        Add("Daybreak Task Manager", "tasks");
        _tasksMenuItem = (Forms.ToolStripMenuItem)menu.Items[1]!;
        Add("Control Centre", "controls");
        Add("Performance", "performance");
        Add("Daybreak tray", "daybreak-tray");
        Add("Notifications", "notifications");
        Add("Daybreak Shell preview", "shell-preview");
        Add("Project Centre", "project-centre");
        Add("Daily briefing", "briefing");
        Add("Search files", "files");
        Add("Daybreak Files", "daybreak-files");
        Add("Save current workspace…", "save-workspace");
        Add("Sessions", "sessions");
        Add("Open preview", "preview");
        Add("Show desktop widgets", "desktop");
        AddProfileMenu(menu);
        Add("My Attention", "attention");
        Add("Agent Pulse", "pulse");
        Add("Agent Activity", "activity");
        Add("Agent connections", "connections");
        Add("Local automation", "automation");
        Add("Show all selected agents", "all-agents");
        Add("Choose agents", "choose");
        Add("Reset widget positions", "reset-positions");
        Add("Personalise desktop…", "personalise");
        Add("Widget gallery…", "gallery");
        Add("Settings", "settings");
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add("Quit Harten Daybreak", "exit");
        _tray = new Forms.NotifyIcon { Text = "Harten Daybreak", Icon = _icon, ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(() => Dispatch("preview"));
    }

    private void Dispatch(string key) => DispatchCommand(key, null);

    private async void DispatchCommand(string key, DesktopTaskbar? startSource)
    {
        if (_terminating) return;
        // Showing an input device must leave an in-progress edit intact.
        if (key == "osk")
        {
            if (!OnScreenKeyboard.Show())
                MessageBox.Show("Windows could not show the On-Screen Keyboard. Try Windows Settings → Accessibility → Keyboard.",
                    "Harten Daybreak", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_dialogOpen || _move != null || _resize != null || _start?.Busy == true || _projects?.Editing == true) return;
        if ((_restoring || _sessionWindow?.Working==true) && key is "settings" or "classic" or
            "desktop" or "preview" or "switch-work" or "open-workspaces" or "save-workspace") return;
        if (key is not ("search" or "switch-work")) _start?.Close();
        _bar?.ClosePanel();
        _dialogOpen = true;
        try
        {
            switch (key)
            {
                case "shell-preview":
                    if (_shellPreview == null)
                    {
                        _shellPreview = new ShellHome(trial: false);
                        _shellPreview.Closed += (_, _) => _shellPreview = null;
                        _shellPreview.Show();
                    }
                    if (_shellPreview?.WindowState == WindowState.Minimized) _shellPreview.WindowState = WindowState.Normal;
                    _shellPreview?.Activate();
                    break;
                case "sessions": case "session-signin":
                    ShowSessions(key=="session-signin");
                    break;
                case "activity": case "automation":
                    ShowActivity(key == "automation");
                    break;
                case "briefing": ShowBriefing(); break;
                case "connections": _connections?.Show(DialogOwner); break;
                case "performance":
                    if (_performance == null)
                    {
                        _performance = new PerformanceWindow(false, () => Dispatch("tasks"), () => Dispatch("controls"),
                            () => _guard?.ProcessId, () => _profile.PulsePrivate ? null : _fileSearch.Stats,
                            () => _bar?.WindowStats);
                        _performance.Closed += (_, _) => _performance = null;
                        _performance.Show();
                    }
                    if (_performance?.WindowState == WindowState.Minimized) _performance.WindowState = WindowState.Normal;
                    _performance?.Activate();
                    break;
                case "system-tools":
                case "laptop":
                case "controls":
                    if (_controls == null)
                    {
                        _controls = new ControlCentre { OpenPerformance = () => Dispatch("performance") };
                        _controls.Closed += (_, _) => _controls = null;
                        _controls.Show();
                    }
                    _controls?.BringForward();
                    if(key=="laptop")_controls?.ShowLaptop();
                    if(key=="system-tools")_controls?.ShowSystemTools();
                    break;
                case "project-centre": ShowProjectCentre(null); break;
                case string project when project.StartsWith("project-centre:", StringComparison.Ordinal) &&
                    Guid.TryParseExact(project["project-centre:".Length..], "D", out _):
                    ShowProjectCentre(project["project-centre:".Length..]);
                    break;
                case "tasks": case "resources": case "memory":
                    if (_tasks == null)
                    {
                        _tasks = new TaskManagerWindow(() => (_allAgents, _profile.PulsePrivate), () => Dispatch("pulse"),
                            performance: () => Dispatch("performance"));
                        _tasks.Closed += (_, _) => _tasks = null;
                        _tasks.Show();
                    }
                    if (key == "resources") _tasks?.ShowResources();
                    if (key == "memory") _tasks?.ShowDaybreakMemory();
                    _tasks?.BringForward();
                    break;
                case "toggle-taskbar-auto-hide": ToggleTaskbarAutoHide(); break;
                case "toggle-taskbar":
                    Commit(_profile with { ShowTaskbar = !_profile.ShowTaskbar });
                    break;
                case "toggle-daybreak-only" when _bar != null:
                    Commit(_profile with { ShowTaskbar = true, DaybreakOnly = !_profile.DaybreakOnly });
                    break;
                case "restore-windows-taskbar" when _profile.DaybreakOnly:
                    Commit(_profile with { DaybreakOnly = false });
                    break;
                case "toggle-extra-taskbars":
                    Commit(_profile with { ExtraTaskbars = !_profile.ExtraTaskbars });
                    break;
                case "arrange":
                    _bar?.ShowArrange();
                    break;
                case "daybreak-tray": case "notifications":
                    if (_bar == null) OpenClassicTray(key == "notifications");
                    else _bar.ShowTray(key == "notifications");
                    break;
                case "windows-taskbar-on": case "windows-taskbar-off":
                    SetWindowsTaskbar(key == "windows-taskbar-on");
                    break;
                case "classic": case "fixed": case "autohide": case "pin": case "left": case "right":
                    SelectProfile(key);
                    break;
                case "system-tray":
                    if (_bar?.IsVisible == true && !SystemTray.Focus())
                        TaskbarWarning("Press Win+B to focus the Windows system tray, then use the arrow keys.");
                    break;
                case "codex": OpenRecentThread(); break;
                case "attention" when _profile.PulseThreads.Length > 0: ShowAttention(); break;
                case "all-agents": ShowAllAgents(); break;
                case "pulse" when _profile.PulseThreads.Length > 0:
                    _details = new PulseDetails(DialogOwner, _profile.PulsePrivate, () => Dispatch("choose"),
                        activity: () => Dispatch("activity"));
                    _details.ShowAll = ShowAllAgents;
                    if (!_profile.PulsePrivate)
                    {
                        _details.ApplySize(_profile.PulseWindowWidth, _profile.PulseWindowHeight);
                        if (_profile.Position("PulseDetails") is { } saved)
                        {
                            var areas = WidgetArea.Displays(_preview);
                            var screen = areas.FirstOrDefault(s => s.Device == saved.Display) ?? areas[0];
                            var frame = WidgetArea.Restore(screen.Bounds,
                                new Rect(0, 0, _details.Width, _details.Height), saved);
                            _details.WindowStartupLocation = WindowStartupLocation.Manual;
                            _details.Left = frame.Left;
                            _details.Top = frame.Top;
                            _details.Width = frame.Width;
                            _details.Height = frame.Height;
                        }
                    }
                    _details.Update(_snapshot);
                    try
                    {
                        var initial = new Size(_details.Width, _details.Height);
                        _details.ShowDialog();
                        var size = _details.SavedSize;
                        var updated = _profile;
                        if (!_profile.PulsePrivate && !size.IsEmpty && size.Width > 0 && size.Height > 0 &&
                            (Math.Abs(size.Width - initial.Width) > 1 || Math.Abs(size.Height - initial.Height) > 1))
                            updated = updated with { PulseWindowWidth = size.Width, PulseWindowHeight = size.Height };
                        if (_details.MovedFrame is Rect moved)
                        {
                            var screen = WidgetArea.Best(WidgetArea.Displays(_preview), moved);
                            updated = updated.WithPosition("PulseDetails", screen.Remember(moved));
                        }
                        if (updated != _profile) Commit(updated);
                    }
                    finally { _details = null; }
                    break;
                case "attention":
                case "pulse":
                case "choose":
                    if (await Settings.SelectPulse(DialogOwner, _profile) is { } changes && Commit(changes))
                    {
                        if (Desktop) ShowDesktop();
                        RefreshAgents();
                    }
                    break;
                case "switch": if (Desktop) ShowPreview(); else ShowDesktop(); break;
                case "preview": ShowPreview(); break;
                case "desktop": ShowDesktop(); break;
                case "reset-positions":
                    if (_profile.ActivePositions != null && Commit(_profile.ClearPositions()) && Desktop)
                        ShowDesktop();
                    break;
                case "personalise": ShowPersonalise(DialogOwner); break;
                case "gallery": ShowGallery(DialogOwner); break;
                case "settings":
                    bool wasCentre = _profile.CommandCentre;
                    string previousTheme = _profile.ThemeName;
                    var settings = new Settings(_profile, DialogOwner, _taskbarSession.Status);
                    settings.PersonaliseRequested = () => ShowPersonalise(settings);
                    if (settings.ShowDialog() != true) break;
                    if (Desktop && _profile.CommandCentre &&
                        settings.Result == (_profile with { AutoHideWindowsTaskbar = settings.Result.AutoHideWindowsTaskbar }))
                    {
                        SetWindowsTaskbar(settings.Result.AutoHideWindowsTaskbar);
                        break;
                    }
                    if (Commit(settings.Result))
                    {
                        _weather?.Cancel();
                        _nextForecast = DateTimeOffset.MinValue;
                        _board.ShowWeather(null, _profile.Weather);
                        if (Desktop ? _profile.ThemeName == previousTheme : _profile.CommandCentre && !wasCentre)
                            ShowDesktop();
                        Pulse(null, EventArgs.Empty);
                    }
                    break;
                case "search": ToggleStart(source: startSource); break;
                case "files": ToggleStart(files: true); break;
                case "daybreak-files": ShowFiles(); break;
                case "windows-explorer": SystemLinks.Open("explorer"); break;
                case "switch-work": ToggleStart(switchWork: true); break;
                case "open-workspaces": ToggleStart(workspaces: true); break;
                case "save-workspace": ToggleStart(true); break;
                case "note":
                    var draft = _profile.Note;
                    while (Editors.Note(DialogOwner, draft) is string note && note != _profile.Note)
                    {
                        if (Commit(_profile with { Note = note, Edited = DateTimeOffset.Now })) break;
                        draft = note;
                    }
                    break;
                case "reminders":
                    var reminders = _profile.Tasks;
                    while (Editors.Reminders(DialogOwner, reminders) is { } list)
                    {
                        if (Commit(_profile with { Tasks = list })) break;
                        reminders = list;
                    }
                    break;
                case "exit":
                    if (FileWorkInProgress()) break;
                    if (_work.Active is { BackgroundApps.Length: > 0 } || _work.Pending != 0)
                    {
                        await _work.SetAsync(null);
                        if (_work.Pending != 0 && MessageBox.Show(
                            "Some background priorities could not be restored. They may stay lowered until the apps exit. Quit anyway?",
                            "Work profiles", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                            != MessageBoxResult.Yes) break;
                    }
                    _terminating = true;
                    ReleaseBar();
                    Shutdown();
                    break;
                default: SystemLinks.Open(key); break;
            }
        }
        finally { _dialogOpen = false; }
    }

    private bool FileWorkInProgress()
    {
        if (DesktopIcons.ActivePastes==0 && !Windows.OfType<FilesWindow>().Any(w => w.Writing)) return false;
        MessageBox.Show("A file operation is still running. Wait for it to finish, then try again.", "Daybreak Files");
        return true;
    }

    private bool Commit(Profile next)
    {
        if ((next.PulsePrivate != _profile.PulsePrivate || next.ThemeName != _profile.ThemeName) &&
            FileWorkInProgress()) return false;
        next = next.PrepareLayout();
        try { next.Save(Profile.Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Daybreak could not save your changes. Check free space and access to\n" + Profile.Folder, "Harten Daybreak");
            return false;
        }
        bool resetAgents = next.PulsePrivate != _profile.PulsePrivate || !next.PulseThreads.SequenceEqual(_profile.PulseThreads);
        if (next.PrivateWindows!=_profile.PrivateWindows || next.ThemeName!=_profile.ThemeName || next.CommandCentre!=_profile.CommandCentre) _sessionWindow?.Close();
        bool repaint = next.ThemeName != _profile.ThemeName;
        bool changeMode = next.DaybreakOnly != _profile.DaybreakOnly;
        bool changeKeys = next.TaskManagerOverride != _profile.TaskManagerOverride ||
            next.WindowsKeyFiles != _profile.WindowsKeyFiles || next.WindowsKeyStart != _profile.WindowsKeyStart ||
            next.AltTabSwitcher != _profile.AltTabSwitcher || next.ShowRunningApps != _profile.ShowRunningApps;
        if (changeMode && !next.DaybreakOnly) StopOnly();
        if (resetAgents || repaint)
        {
            _attentionDetails?.Close();
            _projects?.Close();
        }
        if (repaint || next.PulsePrivate != _profile.PulsePrivate)
            foreach (var files in Windows.OfType<FilesWindow>().ToArray()) files.Close();
        if (resetAgents) _lastSend = null;
        if (repaint) { _activityWindow?.Close(); _briefing?.Close(); }
        if (resetAgents)
        {
            _connections?.Configure(next);
            _eventPending=false;
            _briefingHistory.Configure(next.PulseThreads,next.PulsePrivate);
            _timeline.Configure(next.PulseThreads, next.PulsePrivate);
            _notices.ClearActivity();
            _activityWindow?.Update(true);
            _reader = new AgentProviders();
            _focus.Reset();
            _nextPulse = DateTimeOffset.MinValue;
            _allAgents = _snapshot = new([], DateTimeOffset.MinValue, null);
        }
        bool shortcutChanged = next.StartShortcut != _profile.StartShortcut ||
            next.TaskManagerShortcut != _profile.TaskManagerShortcut;
        bool privacyChanged = next.PulsePrivate != _profile.PulsePrivate;
        if (next.PrivateWindows != _profile.PrivateWindows || privacyChanged)
            DisposeClassicTray();
        if (next.PulsePrivate && !_profile.PulsePrivate) _chatSession?.Forget();
        _profile = next;
        _notices.Quiet = next.QuietNotifications;
        if (repaint || next.CommandCentre != (_bar != null)) DisposeClassicTray();
        if (next.PulsePrivate) _fileSearch.Clear();
        if (shortcutChanged) ConfigureStartShortcut();
        if (repaint)
        {
            bool inDesktop = Desktop;
            ReleaseDesktop();
            ReleaseBar();
            CreateBoard();
            _preview.Content = _board;
            _board.ShowProfile(next, false);
            RefreshAttention(force: true);
            _board.Readings(_readings);
            if (inDesktop) ShowDesktop();
        }
        _board.ShowProfile(_profile, Desktop);
        RefreshHeading();
        RefreshAttention(force: true);
        _bar?.Update(_profile, _snapshot, _readings, DateTime.Now);
        if (changeMode && !repaint && Desktop && _bar != null) SyncWindowsTaskbar();
        else if (changeKeys && !repaint && Desktop) ConfigureDesktopKeys();
        if (!repaint && privacyChanged && Desktop) RefreshSurfaces();
        return true;
    }

    private void ShowDesktop()
    {
        _start?.Close();
        ReleaseDesktop();
        _preview.Hide();
        _board.ShowProfile(_profile, true);
        SyncBar();
        SyncWindowsTaskbar();
        _displays = WidgetArea.Displays(_preview);
        _area = _displays[0].Bounds;
        var rects = DesktopRects();
        for (int i = 0; i < _board.Groups.Length; i++)
        {
            var group = _board.Groups[i];
            _board.Children.Remove(group);
            var host = new DesktopHost(group, rects[i]);
            _hosts.Add(host);
            if (_profile.CommandCentre && DesktopPreferences.Current.Hidden.Contains(group.Name)) continue;
            if (group.Visibility != Visibility.Visible) continue;
            host.Show();
        }
        SyncCustomKeys();
        SyncWorkspaceLibrary();
        RefreshSurfaces();
    }

    private void ReleaseDesktop()
    {
        ReleaseSurfaces();
        _resize = null;
        _move = null;
        foreach (var host in _hosts) host.Release();
        _hosts.Clear();
    }

    private void ShowPreview()
    {
        ReleaseCustomKeys();
        ReleaseBar();
        ReleaseWindowsTaskbar();
        if (Desktop)
        {
            ReleaseDesktop();
            ApplySessionLibrary(null);
            foreach (var part in _board.Groups) _board.Children.Add(part);
            _board.ShowProfile(_profile, false);
        }
        _preview.Show();
        if (_preview.WindowState == WindowState.Minimized) _preview.WindowState = WindowState.Normal;
        _preview.Activate();
    }

    private void WorkChanged()
    {
        UpdateWorkIndicator();
        // Keep the existing two-second cadence when no profile is active. A
        // one-second clock allows odd sample intervals without rounding them up.
        _pulse.Interval = TimeSpan.FromSeconds(_work.Active != null &&
            (_work.MeterSeconds % 2 != 0 || _work.PulseSeconds % 2 != 0) ? 1 : 2);
        _meterSchedule.Reset();
        _nextPulse = DateTimeOffset.MinValue;
        if (_work.PauseWeather)
        {
            if (_weather is { IsCancellationRequested: false }) _weather.Cancel();
            _nextForecast = DateTimeOffset.MinValue;
        }
    }

    private async void Pulse(object? sender, EventArgs e)
    {
        if (_start == null) _fileSearch.TrimIdle(Environment.TickCount64);
        CheckSession();
        _board.Tick(DateTime.Now);
        if (!_terminating && !_dialogOpen && _start?.Busy != true) CheckWindowsTaskbar();
        if (Desktop && !_dialogOpen && _start?.Busy != true && _resize == null && _move == null &&
            !_displays.SequenceEqual(WidgetArea.Displays(_preview))) ShowDesktop();
        RefreshAgents();
        var now = DateTimeOffset.UtcNow;
        if (_profile.Weather && !_work.PauseWeather && now >= _nextForecast) RefreshWeather();
        if (_sampling || (!Desktop && _preview.WindowState == WindowState.Minimized)) return;
        _bar?.SetTaskbarClock(DateTime.Now);
        long stamp = Environment.TickCount64;
        var activity = VisualRefresh.Activity(_board.MeterTile, _bar?.ShowingMeters == true);
        if (!_meterSchedule.Due(stamp, _work.MeterSeconds, activity)) return;
        _sampling = true;
        try
        {
            bool detailed = MeterSchedule.Detailed(stamp, _lastDetailed, _board.MeterTile.IsVisible, _work.Active != null);
            if (detailed) _lastDetailed = stamp;
            _readings = await Task.Run(() => _meter.SampleDesktop(detailed));
            _board.Readings(_readings);
            _bar?.Update(_profile, _snapshot, _readings, DateTime.Now);
        }
        finally { _sampling = false; }
    }

    private void AgentChanged()
    {
        if (_terminating || _profile.PulsePrivate) return;
        if (_readingPulse) { _eventPending=true; return; }
        _nextPulse=DateTimeOffset.MinValue;
        RefreshAgents();
    }

    private async void RefreshAgents()
    {
        var now = DateTimeOffset.UtcNow;
        if (_terminating || _readingPulse || _profile.PulseThreads.Length == 0 || !WorkSession.Due(now, _nextPulse, _work.PulseSeconds)) return;
        _nextPulse = now.AddSeconds(_work.PulseSeconds);
        var reader = _reader;
        var profile = _profile;
        _readingPulse = true;
        PulseSnapshot snapshot;
        try
        {
            snapshot = await Task.Run(() =>
            {
                _connections?.Prepare(reader);
                return reader.Read(profile.PulseThreads, profile.PulsePrivate, now);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            snapshot = new([], now, "Could not read local sessions. Check CODEX_HOME and file access.");
        }
        finally
        {
            _readingPulse=false;
            if (_eventPending && !_terminating)
            {
                _eventPending=false;
                _=Dispatcher.InvokeAsync(AgentChanged,DispatcherPriority.Background);
            }
        }
        if (_terminating || _reader != reader || Dispatcher.HasShutdownStarted) return;
        _allAgents = snapshot;
        _briefingHistory.Observe(snapshot);
        ActivityDelivery.Accept(_timeline,snapshot,_notices,_activityWindow);
        PresentAgents();
    }

    private void ShowAllAgents()
    {
        _focus.Select(null);
        PresentAgents();
    }

    private void PresentAgents()
    {
        var snapshot = _focus.Filter(_profile, _allAgents);
        bool changed = snapshot.Scope != _snapshot.Scope || snapshot.Error != _snapshot.Error ||
            !_snapshot.Agents.SequenceEqual(snapshot.Agents);
        _snapshot = snapshot;
        _start?.Update(_allAgents);
        RefreshAttention(changed);
        _bar?.Update(_profile, snapshot, _readings, DateTime.Now);
        _details?.Update(snapshot);
    }

    private async void RefreshWeather()
    {
        _nextForecast = DateTimeOffset.UtcNow.AddMinutes(30);
        _weather?.Cancel();
        _weather?.Dispose();
        _weather = new CancellationTokenSource();
        var token = _weather.Token;
        var result = await WeatherClient.FetchAsync(_profile.Latitude, _profile.Longitude, token);
        if (!token.IsCancellationRequested) _board.ShowWeather(result);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _chatSession?.Forget();
        _terminating = true;
        _connections?.Dispose();
        _sessionLife.Cancel();
        ReleaseCustomKeys();
        _fileSearch.Dispose();
        DisposeClassicTray();
        _work.Shutdown();
        UnregisterStartShortcut();
        ReleaseBar();
        ReleaseWindowsTaskbar();
        _pulse.Stop();
        _weather?.Cancel();
        _weather?.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _icon?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
