using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private readonly List<string> _pinned = new(Keys);
    private readonly Dictionary<string,BarItem> _extraTools = new();
    private readonly DispatcherTimer _hoverTimer = new(DispatcherPriority.Background);
    private ShellSwitchView? _hover;
    private BarItem? _hoverButton;
    private BarItem? _switchButton;
    internal event Action? PinsChanged;
    internal bool IsPinned(string key) => _pinned.Contains(key);
    private bool SwitchBarBusy=>_hover!=null || _switchView!=null || _windowStrips.Keys.Any(s=>s.Dragging||s.HasMenu);
    private void InitSwitcher()
    {
        _switchButton=new("switch","Switch windows","\uE7C4"){Ink=Theme.BarCool,Shortcut="Ctrl+Shift+Tab"};
        _switchButton.Click+=(_,_)=>OpenSwitcher();
        DockFrame.Trailing.Insert(0,_switchButton);
        WireStrip(DockFrame,null);
        if (_replacement)
        {
            Activated += LowerDesktop;
            HomeButton.ToolTip = "Minimise all tools and apps";
            HomeButton.Name=HomeButton.ToolTip;
            SwitchHint.Text = "Ctrl+Tab in Daybreak switches tools and apps";
        }
        foreach(var button in new[]{NoteButton,CalcButton,MonitorButton,FilesButton})
        {
            string key=(string)button.Tag;
            WireSwitchButton(button,key,ToolName(key));
        }
        _hoverTimer.Tick += HoverTick;
        DockFrame.PreviewMouseDown += (_,_)=>HideHover();
        DockFrame.IsVisibleChanged += (_,_)=>HideHover();
        SizeChanged += (_,_)=>DismissSwitch();
        LocationChanged += (_,_)=>DismissSwitch();
        IsEnabledChanged += (_,_) =>
        {
            _keysAvailable=IsEnabled && !_closing && (!_replacement || CanUseShellShortcuts);
            if (!_keysAvailable) DismissSwitch();
        };
        RefreshSwitcher();
    }

    internal void TogglePin(string key)
    {
        if (_closing || key=="disk-usage" || !(Keys.Contains(key) || ExtraKeys.Contains(key) || _appButtons.ContainsKey(key))) return;
        if (!_pinned.Remove(key)) _pinned.Add(key);
        RefreshSwitcher();
        PinsChanged?.Invoke();
    }

    private void RefreshSwitcher()
    {
        if (_closing || _switchButton==null) return;
        NativeTaskbar.Changed(_taskbar);
        foreach(var pair in _companions.Values)NativeTaskbar.Changed(pair.Bar);
        _canCycle = CanCycle;
        _switchOrder.RemoveAll(k=>!_tools.ContainsKey(k) && !_appButtons.ContainsKey(k) &&
            (!_replacement || !InstalledWindows.Any(row=>InstalledKey(row)==k)));
        if (_front is string current)
        {
            _switchOrder.Remove(current);
            _switchOrder.Insert(0,current);
        }
        foreach (var button in new[]{NoteButton,CalcButton,MonitorButton,FilesButton})
            button.Visible=IsPinned(button.Tag) || Tool(button.Tag)!=null;
        foreach (var (key,app) in _appButtons)
            app.Dock.Visible=IsPinned(key) || _apps?.State(key)!=TrialAppState.Closed;
        // New tools join the same strip as running apps and existing pins.
        string[] show=_pinned.Concat(_tools.Keys).Where(k=>ExtraKeys.Contains(k) || k.StartsWith("files-",StringComparison.Ordinal)).Distinct().ToArray();
        foreach (var old in _extraTools.Keys.Except(show).ToArray())
        {
            var b=_extraTools[old];
            if (_hoverButton==b) HideHover();
            DockFrame.Remove(b);
            _extraTools.Remove(old);
        }
        foreach (string key in show)
        {
            if (!_extraTools.TryGetValue(key,out var button))
            {
                var glyph=key switch
                {
                    "activity"=>"\uE9D2","settings"=>"\uE713","attention"=>"\uEA8F","controls"=>"\uE9E9",
                    "pulse"=>"\uE9D9","projects"=>"\uE821","search"=>"\uE721","calendar"=>"\uE787",
                    "sessions"=>"\uE81C","reminders"=>"\uE73A","notes"=>"\uE70B","weather"=>"\uE706",
                    "keyboard"=>"\uE765","briefing"=>"\uE8A1","disk-usage"=>"\uEDA2",_=>"\uE950"
                };
                button=new BarItem(key,ToolName(key),glyph){Ink=Theme.BarCool};
                WireSwitchButton(button,key,ToolName(key));
                button.Click += DockClick;
                _extraTools.Add(key,button);
                DockFrame.Add(button);
            }
            var tool=Tool(key);
            bool active=DockToolActive(key,tool);
            button.Active=active;button.Running=tool!=null;
            button.Minimised=tool is {IsVisible:false};
            string state=tool==null ? "Open" : !tool.IsVisible ? "Restore" : active ? "Minimise":"Switch to";
            button.ToolTip=state+" "+ToolName(key);
            button.Name=button.ToolTip;
        }
        if (_hover?.Target is { } hovered && !StillHere(hovered)) HideHover();
        SyncDockOrder();
        AdaptDock(Home.ActualWidth>0 ? Home.ActualWidth : Width);
    }
    private bool DockToolActive(string key, Window? tool) =>
        tool?.IsVisible == true && (_replacement ? tool.IsActive : _front == key);

    private static nint DockForeground(BarItem button)=>button.Parent?.Foreground is nint h && h!=0?h:WorkspaceWindows.Foreground;
    private void WireSwitchButton(BarItem button,string key,string? name)
    {
        bool installed = name == null;
        void AttachMenu()
        {
            var menu = new ContextMenu {Background=Theme.Card,Foreground=Theme.Ink};
            var open = new MenuItem{Header="Open "+name,MinHeight=36};
            var minimise = new MenuItem{Header="Minimise",MinHeight=36};
            var close = new MenuItem{Header="Close window…",MinHeight=36};
            var pin = new MenuItem{Header="Pin to taskbar",MinHeight=36};
            var windows = new MenuItem{Header="Switch windows",MinHeight=36};
            menu.Items.Add(open); menu.Items.Add(minimise); menu.Items.Add(close);
            menu.Items.Add(new Separator());
            if (installed) AddWindowPinChoice(menu, key);
            else if(key!="disk-usage" && !key.StartsWith("files-",StringComparison.Ordinal))menu.Items.Add(pin);
            AddMoveChoices(button,menu);
            menu.Items.Add(windows);
            ShellTarget? selected=null;
            bool pinned=false;
            menu.Opened += (_,_) =>
            {
                HideHover();
                pinned=IsPinned(key);
                pin.Header=pinned ? "Unpin from taskbar" : "Pin to taskbar";
                selected=Targets().FirstOrDefault(t=>t.Key==key);
                open.IsEnabled=!installed || selected!=null;
                open.Header=(selected==null ? "Open " : selected.State=="Minimised" ? "Restore ":"Switch to ")+(name ?? "window");
                minimise.IsEnabled=selected!=null && selected.State!="Minimised";
                close.IsEnabled=selected!=null;
            };
            open.Click += (_,_)=>{ if (selected!=null) SwitchTo(selected); else if (!installed) OpenTool(key); };
            minimise.Click += (_,_) =>
            {
                if (selected==null || !StillHere(selected)) return;
                if (selected.Tool!=null) selected.Tool.WindowState=WindowState.Minimized;
                else if (installed) MinimiseInstalled(selected);
                else _apps?.Minimise(key);
            };
            close.Click += (_,_)=>{ if (selected!=null) ConfirmClose(selected); };
            pin.Click += (_,_)=>{ if (pinned==IsPinned(key)) TogglePin(key); };
            windows.Click += (_,_)=>Dispatcher.InvokeAsync(OpenSwitcher);
            button.ContextMenu=menu;
        }
        button.BuildMenu=AttachMenu;
        button.Help="Drag or use Ctrl+Shift+Left/Right to reorder. Right-click or press Shift+F10 for window actions.";
        button.Enter = () =>
        {
            if (_closing || !PreviewsAllowed || _switchView!=null || !button.IsEnabled || button.ContextMenu?.IsOpen==true ||
                Mouse.LeftButton==MouseButtonState.Pressed) return;
            if (_hoverButton==button && _hover!=null) { _hoverTimer.Stop(); return; }
            HideHover();
            if (!installed && Tool(key)==null && !_appButtons.ContainsKey(key)) return;
            _hoverButton=button;
            WaitHover(360);
        };
        button.Leave = () =>
        {
            if (_hoverButton!=button) return;
            if (_hover==null) HideHover(); else WaitHover(250);
        };
    }

    private void AddSwitchOptions(ContextMenu menu)
    {
        var show = new MenuItem { Header="Switch windows" };
        show.Click += (_,_)=>Dispatcher.InvokeAsync(OpenSwitcher);
        var preview = new MenuItem { Header="Live previews",IsCheckable=true };
        preview.Click += (_,_)=>ShowShellPreviews=preview.IsChecked;
        var shortcuts = new MenuItem { Header="Shell keyboard shortcuts",IsCheckable=true,
            ToolTip="Use Win, Win+E, Alt+Tab and Ctrl+Shift+Esc on this Daybreak desktop." };
        shortcuts.Click += (_,_)=>ShellShortcuts=shortcuts.IsChecked;
        menu.Opened += (_,_) =>
        {
            HideHover();
            shortcuts.Visibility=CanUseShellShortcuts ? Visibility.Visible:Visibility.Collapsed;
            shortcuts.IsChecked=ShellShortcuts;
            preview.IsChecked=ShowShellPreviews;
        };
        menu.Items.Insert(0,preview);
        menu.Items.Insert(0,show);
        menu.Items.Add(shortcuts);
    }

    private void WaitHover(int ms)
    {
        _hoverTimer.Stop();
        _hoverTimer.Interval=TimeSpan.FromMilliseconds(ms);
        _hoverTimer.Start();
    }

    private void HoverTick(object? sender,EventArgs args)
    {
        _hoverTimer.Stop();
        if (_hover!=null)
        {
            if (!_hover.IsMouseOver && _hoverButton?.IsMouseOver!=true) HideHover();
            return;
        }
        if (_hoverButton is not { IsVisible:true, IsEnabled:true,IsMouseOver:true, Tag:string key } target ||
            _closing || !PreviewsAllowed || target.ContextMenu?.IsOpen==true || _start?.IsOpen==true ||
            _traySession?.Visible==true || _switchView!=null) { HideHover(); return; }
        var row=Targets().FirstOrDefault(t=>t.Key==key);
        if (row==null) { HideHover(); return; }
        try
        {
            var area=PreviewArea(target);
            double width=Math.Min(254,area.Width-12), height=Math.Min(185,area.Height-12);
            if (width<120 || height<100) { HideHover();return; }
            var x=target.PointToScreen(new Point(target.ActualWidth/2,0)).X/VisualTreeHelper.GetDpi(target.Parent!).DpiScaleX;
            var rect=new Rect(Math.Clamp(x-width/2,area.Left+6,area.Right-width-6),
                _barStyle.Top ? area.Top+6:area.Bottom-height-6,width,height);
            var popup=new ShellSwitchView([row],0,area,true,false,StillHere,SwitchTo,rect);
            _hover=popup;
            popup.Closed += (_,_)=>{ if (_hover==popup) { _hoverTimer.Stop(); _hover=null; _hoverButton=null; } };
            popup.MouseEnter += (_,_)=>_hoverTimer.Stop();
            popup.MouseLeave += (_,_)=>WaitHover(250);
            popup.Show();
        }
        catch(Exception ex) when (FilesWindow.Expected(ex)) { HideHover(); }
    }

    private void HideHover()
    {
        _hoverTimer.Stop();
        _hoverButton=null;
        var previous=_hover;
        _hover=null;
        previous?.Close();
    }
}
