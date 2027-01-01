using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Daybreak;

// The windowed preview hosts only built-in tools. The supervised VM can
// also attach its catalogue of applications to the same Start menu and dock.
internal sealed partial class ShellHome : Window
{
    private static readonly string[] Keys = ["note", "calc", "monitor", "files"];
    private readonly string[] ExtraKeys = ["controls", "tasks", "activity", "briefing", "sessions", "pulse",
        "attention", "projects", "settings", "search", "calendar", "notes", "reminders", "weather", "keyboard","disk-usage"];
    private readonly DiskSession _diskSession=new();
    private readonly Dictionary<string, Window> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WindowState> _restore = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly MachineMeter _meter = new();
    private readonly Stopwatch _elapsed = new();
    private readonly bool _trial;
    private readonly bool _replacement;
    private readonly Func<bool>? _supervised;
    internal bool ReplacementActive => _replacement && !_closing && _supervised?.Invoke()==true &&
        TrialDesktop.On(TrialDesktop.Home) && TrialDesktop.Active(TrialDesktop.Home);
    private Popup? _start;
    private string? _front;
    private DateTime _lastDate;
    private bool _closing;
    internal bool ReturnRequested { get; private set; }
    internal string? FilesFolder { get; set; }

    internal ShellHome(bool trial, Func<bool>? supervised = null)
    {
        _replacement = trial && supervised != null;
        _supervised = supervised;
        if (_replacement) ExtraKeys = [.. ExtraKeys, "apps", "system-tools"];
        InitializeComponent();
        _trial = trial;
        DesktopPreferences.Shell = new() { Enabled = true, Icons = _replacement };
        ApplyShellBarStyle();
        InitTray();
        CreateDock();
        if (trial)
        {
            Title = "Daybreak Shell · VM lab prototype";
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            MinWidth = MinHeight = 0;
            Left = Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            Mode.Text = "VM lab · Explorer in 3:00";
            Mode.ToolTip = "The supervised trial returns to Explorer within three minutes.";
            ReturnText.Text = "Return to Explorer";
            RecoveryKey.Text = "Ctrl+Shift+F11";
            RecoveryKey.Visibility = Visibility.Visible;
            AutomationProperties.SetAcceleratorKey(ReturnButton, RecoveryKey.Text);
            if (_replacement)
            {
                Title = "Harten Daybreak · Desktop";
                ShowInTaskbar = false;
                Mode.Text = "Independent desktop";
                Mode.ToolTip = "Daybreak is your Windows shell. Return to Explorer to suspend it for future sign-ins.";
                Prototype.Visibility = Visibility.Collapsed;
                QueryHint.Text = "Search tools and installed apps";
            }
        }
        else
        {
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, Math.Max(MinWidth, area.Width * .92));
            Height = Math.Min(Height, Math.Max(MinHeight, area.Height * .92));
        }
        AutomationProperties.SetName(ReturnButton, ReturnText.Text);
        ReturnButton.ToolTip = ReturnText.Text + (_replacement ? " (Ctrl+Shift+F11)" : " (Esc)");
        PaintDock();
        InitSwitcher();
        InitShellStart();
        InitShellWidgets();
        WidgetStage.SizeChanged+=(_,_)=>LayoutShellWidgets();
        PreviewKeyDown += HandleKeys;
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            RefreshShellDesktop();
            if (_trial)
            {
                ShowTaskbar();
                StartDisplays();
                if (_replacement)
                {
                    InitInstalledApps();
                    try
                    {
                        var profile = Profile.Load(Profile.Folder);
                        _showQuota = profile.ShowCodexQuota;
                        ShellArrange().EnableEdge(profile.ShiftSnap, sides: profile.SnapSidesWithoutShift);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    { PostShellNotice("arrange", "Arrange windows", "Set up edge snapping in Arrange windows."); }
                }
            }
            _elapsed.Start();
            Tick();
            _timer.Start();
        };
        StateChanged += (_, _) =>
        {
            CloseStart();
            if (WindowState == WindowState.Minimized) _timer.Stop();
            else if (IsLoaded && !_closing) { Tick(); _timer.Start(); }
        };
        Deactivated += (_, _) => CloseStart();
    }

    private bool _showQuota;
    private void Tick()
    {
        if (_closing) return;
        ShellSwitchTick();
        if (_showQuota && ReplacementActive)
        {
            DockFrame.UpdateQuota(true);
            foreach (var pair in _companions.Values)
                if (pair.Bar.Content is TaskbarSurface bar) bar.UpdateQuota(true);
        }
        SampleDashboard();
        Countdown(Home.ActualWidth);
        if (_noticeUntil != 0 && Environment.TickCount64 >= _noticeUntil) RefreshApps();
    }

    private void Countdown(double width)
    {
        if (!_trial || _replacement) return;
        int left = Math.Max(0, 180 - (int)_elapsed.Elapsed.TotalSeconds);
        string label = width >= 735 ? "VM lab · Explorer in" : "VM lab ·";
        Mode.Text = $"{label} {left / 60}:{left % 60:00}";
    }

    private long _clockMinute = -1;
    private void UpdateShellClock(DateTime now)
    {
        FilesButton.FileProgress(FilesWindow.TotalProgress);
        long minute = now.Ticks / TimeSpan.TicksPerMinute;
        if (_clockMinute == minute) return;
        _clockMinute = minute;
        Clock.Text = NotificationsButton.Label = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        DockFrame.InvalidateBar();
    }

    // Shared with offscreen rendering. No device calls or windows opened here.
    internal void Present(DateTime now, double? cpu, double? memory)
    {
        if (_lastDate != now.Date)
        {
            _lastDate = now.Date;
            Heading.Day = now.DayOfWeek;
            Date.Text = now.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
            NotificationsButton.Detail = now.ToString("d MMM", CultureInfo.InvariantCulture);
        }
        UpdateShellClock(now);
        SetMeter(Cpu, CpuFill, cpu);
        SetMeter(Memory, MemoryFill, memory);
        AutomationProperties.SetHelpText(MetricsButton, $"CPU {Cpu.Text}, memory {Memory.Text}");
    }

    private static void SetMeter(TextBlock text, Border fill, double? value)
    {
        double? reading = value is double number && double.IsFinite(number) ? Math.Clamp(Math.Round(number), 0, 100) : null;
        string label = reading.HasValue ? $"{reading:0}%" : "—";
        if (text.Text == label && fill.RenderTransform is ScaleTransform) return;
        text.Text = label;
        fill.RenderTransform = new ScaleTransform((reading ?? 0) / 100, 1);
    }

    private void Adapt(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        Countdown(width);
        PersonaliseLabel.Visibility = width < (_trial ? 870 : 660) ? Visibility.Collapsed : Visibility.Visible;
        Brand.Visibility = width < (_trial ? 762 : 560) ? Visibility.Collapsed : Visibility.Visible;
        Prototype.Visibility = _replacement || width < (_trial ? 710 : 540) ? Visibility.Collapsed : Visibility.Visible;
        AdaptDock(width);
        PositionTaskbar();
        LayoutShellWidgets();
        if (_start?.IsOpen == true) CloseStart();
    }

    internal void ShowStart() => ShowStartAt(StartButton);

    private BarItem? _startAnchor;
    private void ShowStartAt(BarItem anchor)
    {
        if (_closing) return;
        CloseTray();
        RevealShellBar(anchor);
        if (IsVisible && _start == null)
        {
            // A popup keeps Start accessible above our own tool windows.
            Home.Children.Remove(StartPanel);
            StartPanel.Margin = new Thickness(0);
            StartPanel.PreviewKeyDown += HandleKeys;
            _start = new Popup
            {
                PlacementTarget = DockFrame, Placement = PlacementMode.Top, VerticalOffset = -9,
                Child = StartPanel, AllowsTransparency = false, StaysOpen = true
            };
        }
        PrepareShellStart();
        StartPanel.Visibility = Visibility.Visible;
        _startAnchor=anchor;
        anchor.Active=true;
        anchor.Parent?.InvalidateBar();
        if (_start == null) return;
        Activate();
        _start.PlacementTarget = anchor.Parent;
        _start.PlacementRectangle=anchor.Bounds;
        AlignShellStart(_start);
        StartPanel.MaxHeight = Math.Max(80, StartSpace(anchor));
        _start.IsOpen = true;
        Dispatcher.InvokeAsync(() =>
        {
            if (_start.IsOpen && !_closing) { ShellQuery.Focus(); }
        }, DispatcherPriority.Input);
    }

    private void CloseStart([System.Runtime.CompilerServices.CallerMemberName] string caller="")
    {
        ShellChats.Stop();
        if (_replacement && ShellTrial.Hosted && _start?.IsOpen==true) ReplacementWorker.Trace("Start closed by "+caller);
        if(_startAnchor is {} anchor){anchor.Active=false;anchor.Parent?.InvalidateBar();_startAnchor=null;}
        if (_start != null) _start.IsOpen = false;
        StartPanel.Visibility = Visibility.Collapsed;

    }

    private void StartClick(object sender, RoutedEventArgs e)
    {
        var anchor = (BarItem)sender;
        if (StartPanel.Visibility == Visibility.Visible && (_start == null || _startAnchor == anchor))
            CloseStart();
        else
        {
            CloseStart();
            ShowStartAt(anchor);
        }
    }

    private void ClickAway(object sender, MouseButtonEventArgs e)
    {
        if (!(_startAnchor??StartButton).IsMouseOver && !StartPanel.IsMouseOver) CloseStart();
    }

    internal Window? Tool(string key) => _tools.GetValueOrDefault(key);

    internal void OpenTool(string key) => OpenTool(key, FilesFolder, null);

    private void OpenTool(string key, string? folder, string? selection, FilesWindow? preparedFiles = null)
    {
        if (_closing) return;
        CloseTray();
        if (key is "agent-sidebar" or "switcher" or "personalise" or "gallery" or "connections")
        {
            CloseStart();
            if (key=="agent-sidebar") ToggleAgentSidebar();
            else if (key=="connections") ShellConnections.Show(this);
            else if (key=="switcher") OpenSwitcher();
            else if (key=="personalise") OpenPersonalise();
            else OpenShellGallery();
            return;
        }
        if (_appButtons.ContainsKey(key))
        {
            CloseStart();
            RememberShellTool(key);
            _apps?.Open(key);
            return;
        }
        bool extraFiles=key.StartsWith("files-",StringComparison.Ordinal) && (preparedFiles!=null || _tools.ContainsKey(key));
        if (!extraFiles && !Keys.Contains(key, StringComparer.Ordinal) && !ExtraKeys.Contains(key, StringComparer.Ordinal)) return;
        if (key is "apps" or "system-tools" && !ReplacementActive) return;
        if (key=="disk-usage" && _diskSession.Window==null)return;
        RememberShellTool(key);
        CloseStart();
        bool opening = false;
        if (!_tools.TryGetValue(key, out var window))
        {
            opening = true;
            window = key switch
            {
                "disk-usage" => _diskSession.Window!,
                "apps" => CreateInstalledWindow(),
                "monitor" => new PerformanceWindow(true, () => OpenTool("tasks"), () => OpenTool("controls"),
                    index: () => _shellSearch?.Stats, windowStats: () => _installedWatch?.Summary),
                "system-tools" => new SystemToolsWindow(()=>ReplacementActive,true),
                "controls" => new ControlCentre(true) { SystemAccess=()=>ReplacementActive, OpenSystem=()=>OpenTool("system-tools"), OpenPerformance = () => OpenTool("monitor"),
                    DiagnosticsFolder = _replacement && !ShellTrial.Hosted ? Profile.Folder : null },
                "activity" => ActivityTool(),
                "briefing" => CreateBriefingWindow(),
                "sessions" => SessionToolWindow(),
                "tasks" => new TaskManagerWindow(shell: true, performance: () => OpenTool("monitor"), switcher: OpenSwitcher,
                    canFocus: () => ReplacementActive),
                "projects" => CreateProjectsWindow(),
                "pulse" => CreatePulseWindow(),
                "attention" => CreateAttentionWindow(),
                "search" => CreateShellSearch(),
                "settings" => CreateShellSettings(),
                "calendar" or "notes" or "reminders" or "weather" => OrganiserTool(key),
                "keyboard" => CreateShellKeyboard(),
                _ when preparedFiles != null && (key=="files" || extraFiles) => preparedFiles,
                _ => ShellTools.Open(key, folder, selection)
            };
            if (window is FilesWindow browser)
            {
                _diskSession.Present=_=>OpenTool("disk-usage");
                _diskSession.Reveal=OpenDesktopItem;
                browser.AttachDisk(_diskSession);
                if (_replacement)
                {
                    browser.DesktopActive = () => ReplacementActive;
                    browser.SpawnFiles=w=>OpenTool("files-"+Guid.NewGuid().ToString("N"),null,null,w);
                }
                browser.OperationFinished += (eventKey, message) => PostShellNotice(eventKey, "Daybreak Files", message, "files");
            }
            // A native owner rises with its activated tool. Keep the trial
            // backdrop independent so it cannot cover other snapped apps.
            if (!_trial) window.Owner = this;
            window.ShowInTaskbar = false;
            _tools.Add(key, window);
            BindKeyboardTarget(window);
            _restore[key] = WindowState.Normal;
            window.PreviewKeyDown += HandleKeys;
            window.Activated += (_, _) => { CloseStart(); _front = key; PaintDock(); };
            window.StateChanged += (_, _) =>
            {
                if (_closing) return;
                if (window.WindowState == WindowState.Minimized)
                {
                    // Without Explorer, the default minimised caption would
                    // otherwise sit over the bottom of the desktop.
                    if (_front == key) _front = null;
                    window.Hide();
                }
                else _restore[key] = window.WindowState;
                PaintDock();
            };
            window.Closed += (_, _) =>
            {
                _tools.Remove(key);
                _restore.Remove(key);
                if (_front == key) _front = null;
                if (!_closing)
                {
                    PaintDock();
                    if(key!="disk-usage")PostShellNotice("tool-" + key, ToolName(key) + " closed", "Open again from the taskbar.", key);
                }
            };
            if (_trial) PlaceTrialTool(window, key);
            else SetToolLimits(window, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = _restore[key];
        if (!window.IsVisible) window.Show();
        // A tool hidden while iconic can retain its native minimised state
        // even when WPF reports Normal and IsVisible. Restore only our own
        // tool on its dispatcher and only after an explicit selection.
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle != 0 && IsIconic(handle)) ShowWindow(handle, 9); // SW_RESTORE
        window.Activate();
        PaintDock();
        if (opening) PostShellNotice("tool-" + key, ToolName(key) + " opened", "Available on the taskbar.", key);
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);

    private void PlaceTrialTool(Window window, string key)
    {
        // Leave both the return control and the taskbar exposed on the VM display.
        bool files = key is "files" or "disk-usage" or "monitor" or "controls" or "tasks" or "activity" or "sessions" or "apps" or "briefing";
        window.ResizeMode = ResizeMode.CanResize;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        double screen = Math.Max(1,(ActualWidth > 0 ? ActualWidth : Width) - AgentInset);
        double desktop = Desktop.ActualHeight > 0 ? Desktop.ActualHeight : Height - 160;
        double side = files && screen < 746 ? 0 : 8;
        double gap = files && desktop < 444 ? 0 : 7;
        double top = (TopBand.ActualHeight > 0 ? TopBand.ActualHeight : 55) + gap + ShellBarTopInset;
        double width = Math.Max(1, screen - 2 * side);
        double height = Math.Max(1, desktop - 2 * gap);
        if (files && height < 430)
        {
            // On a short console Files may cover the hint above the taskbar.
            // The return control, emergency shortcut and taskbar remain reachable.
            height += Math.Min(430 - height, BottomBand.ActualHeight);
        }
        SetToolLimits(window, width, height);
        if (files)
        {
            window.Width = Math.Min(width, Math.Max(730, width * .88));
            window.Height = Math.Min(height, Math.Max(430, height * .92));
        }
        else
        {
            window.Width = Math.Min(window.Width, width);
            window.Height = Math.Min(window.Height, height);
        }
        double across = key switch { "note" => .29, "calc" => .71, _ => .5 };
        window.Left = LeftAgentInset + side + (width - window.Width) * across;
        window.Top = top + (height - window.Height) / 2;
        TrackTrialTool(window);
    }

    private void ArrangeClick(object sender, RoutedEventArgs e)
    {
        if (_closing) return;
        string? device = (sender as BarItem)?.Parent?.Device;
        if (device == null && _start?.IsOpen == true) device = _startAnchor?.Parent?.Device;
        CloseStart();
        CloseTray();
        OpenArrange(device);
    }

    private void LaunchClick(object sender, RoutedEventArgs e) => LaunchShellChoice((string)((Button)sender).Tag);

    private void DockClick(object sender, RoutedEventArgs e)
    {
        var button = (BarItem)sender;
        nint foreground = _replacement ? DockForeground(button) : 0;
        CloseTray();
        string key = (string)button.Tag;
        if (_apps != null && MinimiseOnClick(key))
            _apps.Minimise(key);
        else if (Tool(key) is { IsVisible: true, IsEnabled: true } current &&
            (_replacement ? new WindowInteropHelper(current).Handle == foreground : _front == key))
            current.WindowState = WindowState.Minimized;
        else OpenTool(key);
    }

    private void MinimiseAll(object sender, RoutedEventArgs e)
    {
        CloseTray();
        CloseStart();
        foreach (var window in _tools.Values.ToArray())
            if (window.IsVisible) window.WindowState = WindowState.Minimized;
        _apps?.MinimiseAll();
        MinimiseInstalledWindows();
    }

    private static string ToolName(string key) => key switch
    {
        "note" => "Scratchpad", "calc" => "Calculator", "monitor" => "Performance", "files" => "Daybreak Files",
        "tasks" => "Task Manager", "controls" => "Control Centre", "system-tools"=>"System tools",
        "disk-usage" => "Disk usage",
        _ when key.StartsWith("files-",StringComparison.Ordinal) => "Daybreak Files",
        "activity" => "Agent Activity",
        "briefing" => "Daily briefing",
        "sessions" => "Sessions",
        "apps" => "Installed apps",
        "projects" => "Project Centre", "pulse" => "Agent Pulse", "attention" => "My Attention",
        "settings" => "Shell settings", "search" => "File search", "calendar" => "Calendar",
        "notes" => "Notes", "reminders" => "Reminders", "weather" => "Weather", "keyboard" => "On-screen keyboard",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    private void PaintDock()
    {
        void Paint(BarItem button,int index)
        {
            string key = (string)button.Tag;
            string title = ToolName(key);
            var window = Tool(key);
            bool current = DockToolActive(key, window);
            string verb = window == null ? "Open" : current ? "Minimise" : window.IsVisible ? "Switch to" : "Restore";
            button.Active=current;
            button.Running=window!=null;
            button.Minimised=window is {IsVisible:false};
            button.ToolTip=$"{verb} {title} · Ctrl+{index} to open";
            button.Name=$"{verb} {title}";
            button.Status=window==null?"Closed":!window.IsVisible?"Minimised":current?"Active":"Open";
        }
        Paint(NoteButton,1);
        Paint(CalcButton,2);
        Paint(MonitorButton,3);
        Paint(FilesButton,4);
        HomeButton.IsEnabled = _tools.Values.Any(window => window.IsVisible) || HasVisibleApp;
        RefreshSwitcher();
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (_closing || e.Handled) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if(key==Key.L && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt) && ControlSystem.HasBattery())
        {
            e.Handled=true;
            if(!e.IsRepeat){OpenTool("controls");(Tool("controls") as ControlCentre)?.ShowLaptop();}
            return;
        }
        if (HandleShellNavigation(key,e)) return;
        if (ShellShortcut(key, e)) return;
        if (Keyboard.Modifiers==(ModifierKeys.Control | ModifierKeys.Shift) && key==Key.S)
        {
            e.Handled=true;
            if (!e.IsRepeat) OpenTool("sessions");
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && key is Key.D8 or Key.D9 or Key.D0)
        {
            e.Handled = true;
            if (!e.IsRepeat) OpenTool(key == Key.D0 ? "activity" : key == Key.D8 ? "controls" : "tasks");
            return;
        }
        if (key == Key.A && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!e.IsRepeat) ArrangeClick(sender, e);
            return;
        }
        // The file browser owns its own tab, search and dismissal keys.
        if (sender is FilesWindow && key != Key.Space) return;
        int shortcut = (int)key - (int)Key.D1;
        bool home = sender == this || sender == StartPanel;
        if (home && key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (StartPanel.Visibility == Visibility.Visible) { CloseStart(); DockFrame.SelectItem(StartButton); }
            else if (!_replacement) ReturnToExplorer();
        }
        else if (home && key == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            e.Handled = true;
            ReturnToExplorer();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && (key is Key.Space or Key.Tab ||
            (shortcut >= 0 && shortcut < Keys.Length + _appButtons.Count)))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (key == Key.Space)
            {
                if (StartPanel.Visibility == Visibility.Visible) { CloseStart(); DockFrame.SelectItem(StartButton); }
                else ShowStart();
            }
            else if (key == Key.Tab) CycleTools();
            else OpenTool(Keys.Concat(_appButtons.Keys).ElementAt(shortcut));
        }
    }

    private void ReturnClick(object sender, RoutedEventArgs e) => ReturnToExplorer();

    internal void ReturnToExplorer()
    {
        if (_closing) return;
        if(DesktopIcons.ActivePastes>0){MessageBox.Show("Wait for desktop paste to finish.");return;}
        if (_replacement && _tools.Values.OfType<FilesWindow>().FirstOrDefault(w=>w.Writing) is {} files)
        {
            OpenTool(_tools.First(pair=>pair.Value==files).Key);
            files.ShowNotice("Wait for the file operation to finish before returning to Explorer.");
            return;
        }
        if (_replacement && MessageBox.Show(this,
            "Close Daybreak and use Explorer now and at future sign-ins? Save your work in Daybreak first. Other applications stay open.",
            "Return to Explorer", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RequestDesktopReturn();
    }

    internal void RequestDesktopReturn()
    {
        ReturnRequested = _trial;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if(DesktopIcons.ActivePastes>0){e.Cancel=true;return;}
        if (!_trial && _tools.Values.OfType<FilesWindow>().FirstOrDefault(w=>w.Writing) is {} files)
        {
            e.Cancel = true;
            files.ShowNotice("Wait for the file operation to finish before closing Daybreak.");
            ReturnRequested = false;
            return;
        }
        _closing = true;
        if (_replacement) DisposeInstalledApps();
        DisposeSwitcher();
        DisposeShellAgents();
        DisposeDashboard();
        _activityTimer?.Stop();
        _shellProviders = null;
        ReleaseShellDesktop();
        _timer.Stop();
        DetachApps();
        CloseStart();
        DisposeArrange();
        StopDisplays();
        DisposeTray();
        CloseTaskbar();
        foreach (var window in _tools.Values.ToArray()) window.Close();
    }
}
