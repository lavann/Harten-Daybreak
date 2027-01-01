using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Reuse Command Centre's window scan for the strip and its hover previews.
internal sealed class DesktopTaskbar : Window
{
    internal const int HeightDip = 52;
    private readonly ShellBar _shell;
    private readonly TaskbarReveal _reveal;
    internal TaskbarSurface Surface {get;}=new();
    private TaskbarStyle _style;
    private bool _startVisible;
    private readonly WindowPreviewHover _previews;
    private readonly Dictionary<string,BarItem> _buttons=new(StringComparer.Ordinal);
    private readonly Dictionary<string,BarItem> _launchers=new(StringComparer.Ordinal);
    private TaskbarPinController? _buttonOwner;
    private readonly BarItem _picker,_tray,_bell,_clock,_keyboard;
    private readonly BarItem _diskButton;
    private string? _active;
    private bool _released;
    private nint _lastForeground, _activatingFrom, _pressedFrom;

    // Windows activates the bar before WPF raises Click. Only associate
    // the previous foreground with this particular left-button gesture.
    internal nint ClickForeground
    {
        get
        {
            nint current = WorkspaceWindows.Foreground;
            return _pressedFrom != 0 && (current == 0 || current == new WindowInteropHelper(this).Handle)
                ? _pressedFrom : current;
        }
    }

    internal event Action<string, BarItem?>? Command;
    internal event Action<SwitchGroup?>? Selected;
    internal event Action? Failed;
    internal event Action? PlacementChanged;
    internal bool Reserved => _shell.IsRegistered;
    internal bool AtTop => _style.Top;
    internal Func<bool>? HoldOpen { get; init; }
    internal Func<bool>? IsDaybreakOnly { get; init; }
    internal ShellBar Placement => _shell;
    internal event Action? VisualPositionChanged;
    internal string? Device { get; }
    internal BarItem StartButton {get;}
    private BarItem FilesButton {get;}
    internal void ShowDesktopKeys(bool windowsKey,bool altTab,bool files=false)
    {
        StartButton.ToolTip=windowsKey?"Daybreak Start · Win":"Daybreak Start";
        StartButton.Shortcut=windowsKey?"Win":"";
        FilesButton.ToolTip=files?"Daybreak Files · Win+E":"Daybreak Files";
        FilesButton.Shortcut=files?"Win+E":"";
        _picker.Help=altTab?"Hold Alt and tap Tab to switch windows.":"";
    }
    internal Action<LiveWindow>? PreviewSelected {get;set;}
    internal bool PreviewsEnabled
    {
        get=>_previews.Enabled;
        set
        {
            if(_previews.Enabled==value)return;
            HidePreview();
            _previews.Enabled=value;
            foreach(var item in _buttons.Values)item.Preview=value;
        }
    }
    internal void HidePreview()=>_previews.Hide();
    internal DesktopTaskbar():this(null){}
    internal DesktopTaskbar(string? device)
    {
        _previews=new WindowPreviewHover(this);
        Device=Surface.Device=device;
        Title="Taskbar · Harten Daybreak";
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        WindowStartupLocation=WindowStartupLocation.Manual;
        ShowActivated=ShowInTaskbar=false;
        Topmost=true;
        Height=HeightDip;
        Background=Theme.Bar;
        UseLayoutRounding=true;
        Content=Surface;
        Surface.MoveItem=MoveApp;
        Surface.HidePreviews=HidePreview;
        BarItem CommandItem(BarItem item)
        {
            item.Click+=(_,_)=>Command?.Invoke(item.Tag,item);
            return item;
        }
        StartButton=CommandItem(new("search","Daybreak Start","","Start",48)
            {Icon=TaskbarSurface.Logo,LabelWidth=42,LabelThreshold=630});
        FilesButton=CommandItem(new("daybreak-files","Daybreak Files","\uE8B7","Files",47)
            {Ink=Theme.BarWarm,LabelWidth=41,LabelThreshold=630});
        var arrange=CommandItem(new("arrange","Arrange windows","\uE89F"){Ink=Theme.BarCool,MinWidth=480});
        _picker=new("picker","Open windows","\uE7C4","0"){Ink=Theme.BarAccent,Active=true,LabelWidth=25};
        _picker.Click+=(_,_)=>Selected?.Invoke(null);
        _diskButton=CommandItem(new("disk-usage","Disk usage","\uEDA2","Disk usage",44)
            {Visible=false,Ink=Theme.BarWarm,LabelWidth=84,LabelThreshold=960,Running=true});
        Surface.Leading.AddRange([StartButton,FilesButton,_diskButton,arrange,_picker]);
        _keyboard=CommandItem(new("osk","Show Windows On-Screen Keyboard","\uE765"){Visible=false,MinWidth=560});
        _tray=CommandItem(new("daybreak-tray","Daybreak tray","\uE70E","status",42){LabelWidth=38,LabelThreshold=530});
        _bell=CommandItem(new("notifications","Notifications","\uEA8F"));
        _clock=CommandItem(new("date","Date and time settings","","",64));
        _clock.CalendarMenu();
        Surface.Trailing.AddRange([_keyboard,_tray,_bell,_clock]);
        SetUnread(0);
        SetClock(DateTime.Now);
        var arrangeItem = new MenuItem { Header = "Arrange windows" };
        arrangeItem.Click += (_, _) => Command?.Invoke("arrange", arrange);
        var personalise = new MenuItem { Header = "Personalise desktop…" };
        personalise.Click += (_, _) => Command?.Invoke("personalise", null);
        var hide = new MenuItem { Header = device == null ? "Hide Daybreak taskbar" : "Hide secondary taskbars" };
        hide.Click += (_, _) => HideRequested();
        ContextMenu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { personalise, arrangeItem, hide } };
        TaskbarReveal.AddToggle(ContextMenu, () => DesktopPreferences.Current.BarAutoHide,
            () => Command?.Invoke("toggle-taskbar-auto-hide", null));
        if (device == null)
        {
            var mode = new MenuItem();
            mode.Click += (_, _) => Command?.Invoke("toggle-daybreak-only", null);
            ContextMenu.Items.Insert(1, mode);
            ContextMenu.Opened += (_, _) =>
            {
                bool guarded = IsDaybreakOnly?.Invoke() == true;
                mode.Header = guarded ? "Restore Windows taskbar" : "Use Daybreak taskbar only";
                mode.InputGestureText = guarded ? "Ctrl+Alt+Shift+F11" : "";
            };
        }
        _shell = new ShellBar(this, false, false, HeightDip, horizontal: true, device: device);
        _shell.Failed += () => Failed?.Invoke();
        _shell.PlacementChanged += () => PlacementChanged?.Invoke();
        _shell.VisualPositionChanged += () => VisualPositionChanged?.Invoke();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(TaskbarMouse);
        _reveal=new TaskbarReveal(this,()=>_startVisible||_previews.Open||Surface.Dragging||
            HoldOpen?.Invoke()==true||ContextMenu?.IsOpen==true||Surface.HasMenu,ShowBar);
        Closed+=(_,_)=>{_reveal.Dispose();_shell.Dispose();};
        NativeTaskbar.Attach(this,Surface,ContextMenu);
        ApplyTaskbarStyle();
    }
    internal void ApplyTaskbarStyle()
    {
        var p = DesktopPreferences.Current;
        var style = new TaskbarStyle(p.BarTop, p.BarSize, p.BarAutoHide);
        if (_released || _style == style) return;
        Surface.Cancel();
        _style = style;
        HidePreview();
        double scale = style.Height(false) / (double)HeightDip;
        Surface.Density=scale;Surface.Top=style.Top;Surface.Sync();
        _shell.ConfigureTaskbar(style);
        _reveal.Apply(style.AutoHide);
        NativeTaskbar.Changed(this);
    }

    internal void HoldStart(bool open)
    {
        _startVisible = open;
        if (open) _reveal.Reveal();
    }

    internal void ExerciseReveal(bool show)
    {
        if (!ShellTrial.Hosted || !_style.AutoHide || !Reserved)
            throw new InvalidOperationException("A hosted auto-hide taskbar is required.");
        _reveal.Set(show);
    }

    private void ShowBar(bool show)
    {
        if (_released) return;
        Surface.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Background = show ? Theme.Bar : Theme.BarAccent;
        _shell.SetRevealed(show);
        if (show) UpdateLayout();
    }

    internal void KeyboardStatus(bool enabled,bool visible)
    {
        if(_keyboard.Visible==enabled && _keyboard.Active==visible)return;
        _keyboard.Visible=enabled;
        _keyboard.Active=visible;
        _keyboard.Describe(visible?"Windows On-Screen Keyboard is visible":"Show Windows On-Screen Keyboard");
        Surface.Sync();
    }
    private nint TaskbarMouse(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        const int activate = 0x21, down = 0x201, up = 0x202, twice = 0x203;
        // GetForegroundWindow can briefly return NULL while Windows
        // deactivates another input queue, even in WM_MOUSEACTIVATE.
        // Keep the last real foreground seen during hit testing as backup.
        if (message == 0x84) // WM_NCHITTEST
        {
            nint current = WorkspaceWindows.Foreground;
            if (current != 0) _lastForeground = current;
        }
        else if (message == activate)
        {
            _activatingFrom = WorkspaceWindows.Foreground;
            if (_activatingFrom == 0) _activatingFrom = _lastForeground;
            if (_keyboard.IsMouseOver || (Surface.Hover!=null && Surface.Apps.Contains(Surface.Hover)) || FilesButton.IsMouseOver)
            {
                handled = true;
                return 3; // MA_NOACTIVATE. Leave foreground with the app until Click.
            }
        }
        else if (message is down or twice)
        {
            _pressedFrom = _activatingFrom != 0 ? _activatingFrom : WorkspaceWindows.Foreground;
            _activatingFrom = 0;
        }
        else if (message is up or 0x215 or 0x1f or 0x204 or 0x207) // release, cancel or other button
        {
            _activatingFrom = 0;
            // Keep the previous foreground through the current press.
            if (_pressedFrom != 0) Dispatcher.InvokeAsync(() => _pressedFrom = 0);
        }
        return 0;
    }

    internal void Start()
    {
        var area = Device == null ? SystemParameters.WorkArea : _shell.WorkArea(this);
        Left = area.Left;
        Height = _style.Height(false);
        Top = AtTop ? area.Top : area.Bottom - Height;
        Width = area.Width;
        Show();
        _shell.Attach();
    }

    internal void RefreshPlacement() => _shell.RequestRefresh();
    internal Rect TrayArea(Visual reference) => _shell.WorkArea(reference);

    internal void Release()
    {
        if (_released) return;
        _released = true;
        Surface.Cancel();
        _reveal.Dispose();
        HidePreview();
        if (ContextMenu != null) ContextMenu.IsOpen = false;
        _shell.Dispose();
        foreach (string key in _buttons.Keys.ToArray()) Retire(key);
        foreach (var button in _launchers.Values) button.IsEnabled=false;
        _launchers.Clear();
        Surface.Release();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_released) return;
        e.Cancel = true;
        HideRequested();
    }

    private void HideRequested() =>
        Command?.Invoke(Device == null ? "toggle-taskbar" : "toggle-extra-taskbars", null);
    internal void SetDisk(DiskWindow? disk)
    {
        bool visible=disk!=null, active=disk?.IsActive==true, minimized=disk?.WindowState==WindowState.Minimized;
        if(_released || (_diskButton.Visible==visible && _diskButton.Active==active && _diskButton.Minimised==minimized))return;
        _diskButton.Visible=visible;
        _diskButton.Active=active;
        _diskButton.Minimised=minimized;
        _diskButton.Describe(minimized?"Restore Disk usage":active?"Minimise Disk usage":"Disk usage");
        Surface.Sync();
    }

    internal void SetClock(DateTime now)
    {
        FilesButton.FileProgress(FilesWindow.TotalProgress);
        string time=now.ToString("HH:mm",CultureInfo.InvariantCulture),date=now.ToString("d MMM",CultureInfo.InvariantCulture);
        if(_clock.Label==time && _clock.Detail==date)return;
        _clock.Label=time;_clock.Detail=date;
        _clock.Describe($"{now:D} · {time} · Date and time settings");
        Surface.InvalidateBar();
    }
    internal void SetSystemStatus(string audio,string network,string power)=>
        _tray.Describe($"Daybreak tray\nAudio · {audio}\nNetwork · {network}\nPower · {power}");
    internal void SetUnread(int count)
    {
        count=Math.Max(0,count);
        string label=count==0?"":count>99?"99+":count.ToString();
        if(_bell.Badge!=label){_bell.Badge=label;Surface.InvalidateBar();}
        _bell.Describe($"Notifications · {count} unread");
    }
    private bool MoveApp(string source,string target,bool after)
    {
        if (_released || !IsEnabled || !Reserved || _buttonOwner==null) return false;
        return _buttonOwner.Move(source,target,after);
    }

    internal void UpdateApps(bool enabled, IReadOnlyList<SwitchGroup> groups, Func<LiveWindow, ImageSource?> icon,
        bool shortcut, bool unavailable, TaskbarPinController? pins = null)
    {
        if (_released) return;
        nint foreground = WorkspaceWindows.Foreground;
        if (foreground != 0) _lastForeground = foreground;
        // Menus, pending icon reads and launch callbacks capture the old
        // controller. Retire those controls even if the new store has the
        // same keys, so a delayed click can't affect the previous workspace.
        if (!ReferenceEquals(_buttonOwner, pins))
        {
            Surface.Cancel();
            foreach (string key in _buttons.Keys.ToArray()) Retire(key);
            foreach (var button in _launchers.Values)
            {
                button.IsEnabled=false;
                Surface.Remove(button);
            }
            _launchers.Clear();
            _buttonOwner = pins;
            _active = null;
        }
        _picker.Visible=enabled;
        if(!enabled||unavailable)groups=[];
        int total=groups.Sum(group=>group.Windows.Count);
        _picker.Label=unavailable?"!":total.ToString();
        _picker.LabelWidth=total>99?35:25;
        string hint=unavailable?"Open windows · Check again":$"Open windows · {total}";
        _picker.Describe(shortcut?hint+" · Ctrl+Alt+W":hint);
        _picker.Shortcut=shortcut?"Ctrl+Alt+W":"";
        var local = groups.ToDictionary(group => group.Key, StringComparer.Ordinal);
        var pinned = enabled && pins != null ? pins.Store.Items : [];
        foreach (var key in _buttons.Keys.Where(key => !local.ContainsKey(key)).ToArray()) Retire(key);
        foreach (var key in _launchers.Keys.Where(k => local.ContainsKey(k) || !pinned.Any(p => p.Key == k)).ToArray())
        {
            _launchers[key].IsEnabled=false;
            Surface.Remove(_launchers[key]);
            _launchers.Remove(key);
        }
        string? active = null;
        int i = 0;
        var order = enabled && pins != null ? pins.Store.Arrange(groups) : TaskbarPins.Order(pinned, groups);
        foreach (string key in order)
        {
            var pin = pins?.Store.Find(key);
            if (!local.TryGetValue(key, out var group))
            {
                if (!_launchers.TryGetValue(key, out var launch))
                    _launchers.Add(key, launch = Launcher(pins!, pin!));
                launch.IsEnabled = !unavailable;
                Surface.Place(launch,i++);
                continue;
            }
            if (_buttons.TryGetValue(key,out var prior) && !SameTargets(prior.Group!,group)) Retire(key);
            var first=group.Windows[0];
            var image=icon(first);
            if(!_buttons.TryGetValue(key,out var item))
            {
                item=new BarItem(key,group.Name);
                item.Click+=(_,_)=>{if(item.Group is {} live)Selected?.Invoke(live);};
                pins?.Attach(item,key,first,image,Surface);
                item.RaiseTarget=async ()=>{
                    if(item.Group?.Windows.FirstOrDefault() is {} target && !item.Active)
                        await WorkspaceWindows.ActivateAsync(target);
                };
                _previews.Watch(key,item);
                _buttons.Add(key,item);
            }
            item.Group=group;
            item.Icon=image;
            item.Detail=StringInfo.GetNextTextElement(group.Name).ToUpperInvariant();
            item.Running=true;
            item.Active=group.Active;
            item.Pinned=pin!=null;
            item.Status=pin!=null?"Pinned":"";
            item.Minimised=group.Windows.All(w=>w.Info.State=="Minimized");
            int count=group.Windows.Count;
            item.Badge=count<=1?"":count>99?"99+":count.ToString();
            string action=count>1?$"Choose from {count} windows":item.Minimised?"Restore window":group.Active?"Minimise window":"Switch to window";
            item.Describe($"{group.Name} · {action}"+(count==1 && first.Title!=group.Name?"\n"+first.Title:""));
            Surface.Place(item,i++);
            if(group.Active)active=key;
        }
        Surface.Sync();
        if(active!=null && _active!=active && !Surface.Dragging && !IsMouseOver && !IsKeyboardFocusWithin)
            _buttons[active].BringIntoView();
        _active=active;
        _previews.Update(groups);
    }
    private static bool SameTargets(SwitchGroup previous,SwitchGroup next)=>previous.Windows.Count==next.Windows.Count &&
        previous.Windows.Zip(next.Windows).All(pair=>pair.First.Handle==pair.Second.Handle &&
            pair.First.ProcessId==pair.Second.ProcessId && pair.First.Info.SessionKey==pair.Second.Info.SessionKey);

    private void Retire(string key)
    {
        var button=_buttons[key];
        _previews.Retire(button);
        button.IsEnabled=false;
        button.Group=null;
        Surface.Remove(button);
        _buttons.Remove(key);
    }
    private BarItem Launcher(TaskbarPinController pins,TaskbarPin pin)
    {
        var button=new BarItem(pin.Key,$"{pin.Name} · Pinned · Open or switch")
        {
            Pinned=true,Status="Pinned",Detail=StringInfo.GetNextTextElement(pin.Name).ToUpperInvariant()
        };
        button.Click+=(_,_)=>pins.Open(button,pin);
        pins.Attach(button,pin.Key,null,null,Surface);
        pins.SetIcon(button,pin);
        return button;
    }
}
