using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Daybreak;

// The bar owns its reservation, keyboard shortcuts and panels. Window
// switching requires an explicit user selection and leaves Explorer intact.
internal sealed partial class CommandBar : Window
{
    private const double BarWidth = 54;
    private const int Shortcut = 0x4442;
    private const int LaptopKey = 0x4C50;
    private bool _laptopShortcut;
    private readonly CommandStrip _strip = new();
    private CodexRail? _codexRail;
    private AttentionSnapshot _railAttention = AttentionSnapshot.Empty;
    private bool CodexMode => _codexRail != null && Content == _codexRail;
    internal bool ShowingMeters => _shown && !CodexMode;
    private readonly Action<string> _dispatch;
    private readonly ShellBar _shell;
    private readonly DispatcherTimer _collapse = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly DispatcherTimer _reveal = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly Brush _edge = Theme.BarAccent;
    private readonly Brush _dark = Theme.Bar;
    private HwndSource? _source;
    private bool _closing, _shown;
    private PulseDetails? _panel;
    private ContextMenu? _more;
    private Profile _profile;
    private PulseSnapshot _snapshot;
    private double?[] _lastReadings = [];
    internal bool Right { get; }
    internal bool AutoHide { get; }
    internal bool ShortcutAvailable { get; private set; }
    internal bool IsReserved => _shell.IsRegistered;
    internal bool PointerOverBars => IsMouseOver || TaskbarHovered;

    private void SyncRail()
    {
        if (_closing) return;
        bool compact = HasTaskbar && _taskbar?.IsVisible == true;
        if (compact == CodexMode) return;
        if (_more != null) _more.IsOpen = false;
        _deskTray?.Close();
        if (compact)
        {
            var rail = new CodexRail();
            _codexRail = rail;
            rail.InvokeCommand += Queue;
            rail.Update(_profile, _snapshot);
            rail.UpdateAttention(_railAttention);
            rail.Visibility = _shown ? Visibility.Visible : Visibility.Collapsed;
            Content = rail;
            _strip.Apps.Update([], _images.Get, Right, false);
        }
        else
        {
            _codexRail!.InvokeCommand -= Queue;
            _codexRail = null;
            _strip.Update(_profile, _snapshot, _lastReadings, DateTime.Now);
            _strip.Visibility = _shown ? Visibility.Visible : Visibility.Collapsed;
            Content = _strip;
            PresentRunningApps();
        }
        ShowKeyboardState();
    }

    private void ShowKeyboardState()
    {
        if (!_shown && !HasTaskbar) return;
        bool keyboard = OnScreenKeyboard.IsVisible();
        if (!CodexMode) _strip.KeyboardStatus(keyboard);
        _taskbar?.KeyboardStatus(CodexMode, keyboard);
    }
    internal Func<TaskbarStatus>? ReadTaskbar { get; set; }
    internal event Action? Failed;
    internal Func<bool>? AllowPanelOpening { get; set; }
    internal Action? ShowAllAgents { get; set; }
    private bool _startOpen;

    internal void SetStartShortcut(string text) => _strip.StartShortcut = text;
    internal void UpdateWork(string? workspace, string? workProfile, bool privacy) =>
        _strip.UpdateWork(workspace, workProfile, privacy);

    internal void StartVisibility(bool open, bool fromTaskbar = false)
    {
        _startOpen = open;
        if (open) { _collapse.Stop(); Reveal(!fromTaskbar); }
        else DelayHide();
    }

    internal CommandBar(Profile profile, PulseSnapshot snapshot, Action<string> dispatch)
    {
        _profile = profile;
        _snapshot = snapshot;
        _dispatch = dispatch;
        Right = profile.BarRight;
        AutoHide = profile.BarAutoHide;
        Title = "Command Centre · Harten Daybreak";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        var area = SystemParameters.WorkArea;
        Width = AutoHide ? 4 : BarWidth;
        Height = area.Height;
        Left = Right ? area.Right - Width : area.Left;
        Top = area.Top;
        Content = _strip;
        _shown = !AutoHide;
        _strip.Visibility = _shown ? Visibility.Visible : Visibility.Collapsed;
        Background = _shown ? _dark : _edge;
        _strip.InvokeCommand += Queue;
        _strip.Apps.Selected += ChooseApp;
        _shell = new ShellBar(this, Right, AutoHide, BarWidth)
        {
            PairedTaskbar = () => _taskbar is { IsVisible: true } bar ? bar.Placement : null
        };
        _shell.PlacementChanged += () =>
        {
            if (_closing) return;
            if (_panel != null) PositionPanel(_panel);
            if (_switcher != null) PositionSwitcher(_switcher);
            _deskTray?.Reposition();
        };
        _shell.Failed += () => Dispatcher.InvokeAsync(() => { if (!_closing) Failed?.Invoke(); });
        _collapse.Tick += (_, _) =>
        {
            _collapse.Stop();
            if (ThreadExportMenu.Holding(this)) { DelayHide(); return; }
            if (!IsMouseOver && !_startOpen && _panel == null && _switcher == null && _arrange?.Panel == null && _deskTray?.Visible != true &&
                ContextMenu?.IsOpen != true && _more?.IsOpen != true && !IsMouseCaptureWithin)
                Reveal(false);
        };
        _reveal.Tick += (_, _) =>
        {
            _reveal.Stop();
            if (IsMouseOver) Reveal(true);
        };
        MouseEnter += (_, _) =>
        {
            _collapse.Stop();
            if (!_shown) _reveal.Start();
        };
        MouseLeave += (_, _) => { _reveal.Stop(); DelayHide(); };
        ContextMenu = Options();
        ContextMenu.Closed += (_, _) => DelayHide();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { ClosePanel(); Reveal(false); e.Handled = true; }
        };
    }

    internal void Start(double?[] readings)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WindowMessage);
        // MOD_NOREPEAT | MOD_CONTROL | MOD_ALT. A conflicting shortcut is left alone.
        ShortcutAvailable = RegisterHotKey(hwnd, Shortcut, 0x4003, 0x50);
        if(ControlSystem.HasBattery())_laptopShortcut=RegisterHotKey(hwnd,LaptopKey,0x4003,0x4C);
        _strip.ShortcutAvailable = ShortcutAvailable;
        _lastReadings = readings;
        _strip.Update(_profile, _snapshot, readings, DateTime.Now);
        if (_shown) _strip.KeyboardStatus(OnScreenKeyboard.IsVisible());
        Show();
        _shell.Attach();
        ConfigureSwitching();
        ArrangeRequested = device => OpenArrange(device);
        ConfigureArrange();
        SyncTaskbar();
        _deskTray?.Start();
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Refresh after display/DPI changes or resume, even if the foreground
        // handle has not changed while the machine was asleep.
        if (message is 0x007E or 0x02E0 || message == 0x218 && wParam is 7 or 18)
            _windows?.Request();
        // Keep the insertion point in the user's app when clicking the keyboard.
        if (message == 0x0021 && _strip.OverKeyboard) // WM_MOUSEACTIVATE
        {
            handled = true;
            return 3; // MA_NOACTIVATE
        }
        if (message == 0x0312 && wParam == SwitchKey && _switchKeyRegistered)
        {
            handled = true;
            Queue("switch-windows");
        }
        else if(message==0x0312 && wParam==LaptopKey && _laptopShortcut)
        {
            handled=true;
            Queue("laptop");
        }
        else if (message == 0x0312 && wParam == Shortcut)
        {
            handled = true;
            Queue("pulse");
        }
        return 0;
    }

    private void Queue(string command)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_closing || !IsEnabled) return;
            if (command.StartsWith("thread:", StringComparison.Ordinal))
            {
                string id = command[7..];
                if (!CodexMode || !_shown || _profile.PulsePrivate || _snapshot.Error != null ||
                    !Array.Exists(_profile.PulseThreads, key => key == id) ||
                    !System.Linq.Enumerable.Any(_snapshot.Agents, item => item.Id == id && item.CanOpen)) return;
                ClosePanel();
                if (!CodexLink.Open(id)) TogglePanel();
                DelayHide();
                return;
            }
            if (command is not ("daybreak-tray" or "notifications")) _deskTray?.Close();
            if (command == "more")
            {
                if (_more?.IsOpen == true) return;
                var menu = _strip.MoreMenu(Right);
                if (menu.Items.Count == 0) return;
                _more = menu;
                _collapse.Stop();
                menu.Closed += (_, _) => { if (_more == menu) _more = null; DelayHide(); };
                menu.IsOpen = true;
            }
            else if (command is "daybreak-tray" or "notifications") ShowTray(command == "notifications");
            else if (command == "osk") _dispatch(command);
            else if (command == "switch-windows") ChooseApp(null);
            else if (command == "arrange") OpenArrange();
            else if (command == "pulse") TogglePanel();
            else
            {
                ClosePanel();
                _dispatch(command == "explorer" ? "daybreak-files" : command);
                DelayHide();
            }
        });
    }

    private ContextMenu Options()
    {
        var menu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink };
        MenuItem Add(string text, string action, bool selected = false)
        {
            var item = new MenuItem { Header = text, IsChecked = selected };
            item.Click += (_, _) => Queue(action);
            menu.Items.Add(item);
            return item;
        }
        var pulse = Add("Agent Pulse", "pulse");
        Add("Daily briefing", "briefing");
        Add("Agent connections", "connections");
        Add("Agent Activity", "activity");
        Add("Local automation", "automation");
        var start = Add("Daybreak Start", "search");
        var windows = Add("Switch windows", "switch-windows");
        Add("Arrange windows", "arrange");
        Add("Daybreak tray", "daybreak-tray");
        Add("Notifications", "notifications");
        var windowsTray = Add("Windows system tray", "system-tray");
        var only = Add("Use Daybreak taskbar only", "toggle-daybreak-only");
        Add("Switch workspace or work profile", "switch-work");
        Add("Sessions", "sessions");
        Add("Note", "note");
        Add("Reminders", "reminders");
        Add("Search files", "files");
        Add("Daybreak Files", "daybreak-files");
        Add("Windows File Explorer", "windows-explorer");
        Add("Project Centre", "project-centre");
        Add("Daybreak Task Manager", "tasks");
        Add("Performance", "performance");
        Add("Control Centre", "controls");
        Add("On-Screen Keyboard", "osk");
        Add("Daybreak Shell preview", "shell-preview");
        Add("My Attention", "attention");
        Add("Save current workspace…", "save-workspace");
        Add("Show all selected agents", "all-agents");
        Add("Choose agents", "choose");
        menu.Items.Add(new Separator());
        Add("Keep Daybreak sidebar fixed", "fixed", !AutoHide);
        Add("Auto-hide Daybreak sidebar", "autohide", AutoHide);
        Add(Right ? "Move to left edge" : "Move to right edge", Right ? "left" : "right");
        menu.Items.Add(new Separator());
        Add("Daybreak settings", "settings");
        var ownTaskbar = new MenuItem { Header = "Show Daybreak taskbar" };
        ownTaskbar.Click += (_, _) => Queue("toggle-taskbar");
        menu.Items.Add(ownTaskbar);
        var taskbar = new MenuItem { Header = "Auto-hide Windows taskbar" };
        ToolTipService.SetShowOnDisabled(taskbar, true);
        taskbar.Click += (_, _) =>
        {
            if (taskbar.IsEnabled) Queue(taskbar.IsChecked ? "windows-taskbar-off" : "windows-taskbar-on");
        };
        menu.Items.Add(taskbar);
        Add("Windows taskbar settings", "taskbar");
        Add("Switch to Classic", "classic");
        Add("Quit Daybreak", "exit");
        menu.Opened += (_, _) =>
        {
            bool guarded = _profile.DaybreakOnly;
            only.Header = guarded ? "Restore Windows taskbar" : "Use Daybreak taskbar only";
            only.InputGestureText = guarded ? "Ctrl+Alt+Shift+F11" : "";
            only.ToolTip = guarded ? "Keep both taskbars in Companion mode." :
                "Hide the Windows taskbar where Daybreak has a bar. Press Ctrl+Alt+Shift+F11 to restore Windows.";
            windowsTray.Visibility = taskbar.Visibility = guarded ? Visibility.Collapsed : Visibility.Visible;
            ownTaskbar.IsChecked = HasTaskbar;
            if (!guarded)
            {
                taskbar.IsChecked = _profile.AutoHideWindowsTaskbar;
                var status = ReadTaskbar?.Invoke() ?? new TaskbarStatus(null, TaskbarEdge.Unknown);
                taskbar.Header = status.MenuText(taskbar.IsChecked);
                taskbar.IsEnabled = status.CanChange(taskbar.IsChecked);
                taskbar.ToolTip = status.Description(taskbar.IsChecked);
            }
            pulse.InputGestureText = ShortcutAvailable ? "Ctrl+Alt+P" : "";
            start.InputGestureText = _strip.StartShortcut;
            windows.Visibility = _profile.ShowRunningApps ? Visibility.Visible : Visibility.Collapsed;
            windows.InputGestureText = _switchKeyRegistered ? "Ctrl+Alt+W" : "";
            _collapse.Stop();
        };
        return menu;
    }

    internal void UpdateAttention(AttentionSnapshot data)
    {
        _railAttention = data;
        _strip.UpdateAttention(data);
        _codexRail?.UpdateAttention(data);
    }

    internal void Update(Profile profile, PulseSnapshot snapshot, double?[] readings, DateTime now)
    {
        if (_closing) return;
        if (profile.PulsePrivate != _profile.PulsePrivate || profile.PrivateWindows != _profile.PrivateWindows ||
            !ReferenceEquals(profile.PulseThreads, _profile.PulseThreads)) ClosePanel();
        bool reconfigure = profile.ShowRunningApps != _profile.ShowRunningApps ||
            profile.PrivateWindows != _profile.PrivateWindows || profile.WindowShortcut != _profile.WindowShortcut;
        bool resize = profile.ShowTaskbar != _profile.ShowTaskbar || profile.ExtraTaskbars != _profile.ExtraTaskbars;
        bool snap = profile.ShiftSnap != _profile.ShiftSnap || profile.SnapSidesWithoutShift != _profile.SnapSidesWithoutShift;
        if (profile.TaskbarJumpLists != _profile.TaskbarJumpLists || profile.PrivateWindows != _profile.PrivateWindows ||
            profile.PulsePrivate != _profile.PulsePrivate) _pins?.CloseJumpList();
        bool previews = profile.TaskbarPreviews != _profile.TaskbarPreviews || profile.PrivateWindows != _profile.PrivateWindows;
        if (previews || profile.AltTabSwitcher != _profile.AltTabSwitcher || reconfigure) CancelCycle();
        bool refreshRail = !ReferenceEquals(_profile, profile) || !ReferenceEquals(_snapshot, snapshot);
        _profile = profile;
        _snapshot = snapshot;
        _lastReadings = readings;
        if (!CodexMode) _strip.Update(profile, snapshot, readings, now);
        if (previews || reconfigure) ConfigurePreviews();
        if (refreshRail) _codexRail?.Update(profile, snapshot);
        ShowKeyboardState();
        if (refreshRail) _panel?.Update(snapshot);
        if (reconfigure) { ConfigureSwitching(); ConfigureArrange(); }
        else if (snap) RestoreSnapSetting();
        if (resize) { _deskTray?.Close(); SyncTaskbar(); }
        SetTaskbarClock(now);
    }

    internal void RefreshPlacement()
    {
        if (!_closing) { _shell.RequestRefresh(); RefreshTaskbarPlacement(); }
    }

    private void DelayHide()
    {
        if (AutoHide && !_closing && !_startOpen && _shown && !IsMouseOver && _panel == null && _switcher == null)
        {
            _collapse.Stop();
            _collapse.Start();
        }
    }

    internal void Reveal(bool show)
    {
        if (_closing || !AutoHide || _shown == show) return;
        _shown = show;
        var surface = (FrameworkElement)Content;
        surface.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Background = show ? _dark : _edge;
        _shell.SetRevealed(show);
        if (show)
        {
            ShowKeyboardState();
            ResumeSwitching();
        }
        else SuspendSwitching();
        if (show && SystemParameters.ClientAreaAnimation)
        {
            var slide = new TranslateTransform();
            surface.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(Right ? BarWidth : -BarWidth, 0, TimeSpan.FromMilliseconds(130))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }
    }

    internal void TogglePanel()
    {
        if (_closing || AllowPanelOpening?.Invoke() == false) return;
        _switcher?.Close();
        if (_panel != null) { ClosePanel(); return; }
        if (_profile.PulseThreads.Length == 0)
        {
            _dispatch("choose");
            return;
        }
        Reveal(true);
        _collapse.Stop();
        var panel = new PulseDetails(null, _profile.PulsePrivate, () => Queue("choose"), flyout: true,
            activity: () => Queue("activity"));
        panel.ShowAll = ShowAllAgents;
        _panel = panel;
        panel.Update(_snapshot);
        PositionPanel(panel);
        panel.Closed += (_, _) =>
        {
            if (panel == _panel) _panel = null;
            DelayHide();
        };
        panel.Deactivated += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (_panel == panel && !panel.IsActive && !IsMouseOver && ContextMenu?.IsOpen != true &&
                !ThreadExportMenu.Holding(panel))
                ClosePanel();
        }, DispatcherPriority.Background);
        panel.Show();
        panel.Activate();
    }

    private void PositionPanel(PulseDetails panel)
    {
        var area = SystemParameters.WorkArea;
        double gap = 8, overlay = AutoHide ? BarWidth : 0;
        double space = Math.Max(1, area.Width - overlay - 2 * gap);
        panel.MinWidth = Math.Min(420, space);
        panel.MinHeight = Math.Min(200, Math.Max(1, area.Height - 2 * gap));
        panel.Width = Math.Min(480, space);
        panel.Height = Math.Min(_profile.PulsePrivate ? 240 : 850, Math.Max(1, area.Height - 2 * gap));
        panel.Top = area.Top + gap;
        panel.Left = Right ? area.Right - overlay - gap - panel.Width : area.Left + overlay + gap;
    }

    internal void ClosePanel()
    {
        HidePreviews();
        CancelCycle();
        _deskTray?.Close();
        _panel?.Close();
        _switcher?.Close();
    }

    internal void Release()
    {
        if (_closing) return;
        Cleanup();
        Close();
    }

    private void Cleanup()
    {
        _closing = true;
        ReleaseDesktopKeys();
        _collapse.Stop();
        _reveal.Stop();
        if (ContextMenu != null) ContextMenu.IsOpen = false;
        if (_more != null) _more.IsOpen = false;
        ClosePanel();
        _deskTray?.Dispose();
        _arrange?.Dispose();
        ReleaseTaskbar();
        StopSwitching();
        if (_source is { IsDisposed: false })
        {
            if (ShortcutAvailable) UnregisterHotKey(_source.Handle, Shortcut);
            if (_laptopShortcut) UnregisterHotKey(_source.Handle,LaptopKey);
            _source.RemoveHook(WindowMessage);
        }
        _shell.Dispose();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing)
        {
            Cleanup();
            // Alt+F4 should never leave an invisible reservation or a missing dock.
            Dispatcher.InvokeAsync(() => _dispatch("classic"));
        }
        base.OnClosing(e);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
