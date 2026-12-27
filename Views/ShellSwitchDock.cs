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
    private readonly Dictionary<string,Button> _extraTools = new();
    private readonly StackPanel _overflowTools = new() { Orientation=Orientation.Horizontal };
    private readonly DispatcherTimer _hoverTimer = new(DispatcherPriority.Background);
    private ShellSwitchView? _hover;
    private Button? _hoverButton;
    private Button? _switchButton;
    private (Button Button, nint Foreground)? _dockPress;
    internal event Action? PinsChanged;
    internal bool IsPinned(string key) => _pinned.Contains(key);
    private bool SwitchBarBusy => _hover!=null || _switchView!=null ||
        DockRow.Children.OfType<Button>().Any(b=>b.ContextMenu?.IsOpen==true) ||
        _extraTools.Values.Any(b=>b.ContextMenu?.IsOpen==true) ||
        _windowStrips.Keys.Any(strip=>strip.Children.OfType<Button>().Any(button=>button.ContextMenu?.IsOpen==true));

    private void InitSwitcher()
    {
        _switchButton = new Button
        {
            Style=(Style)FindResource("DockAction"), Width=40, Padding=new(6,0,6,0), TabIndex=6,
            Content=SwitchIcon("\uE7C4"), ToolTip="Switch windows · Ctrl+Shift+Tab"
        };
        AutomationProperties.SetName(_switchButton,"Switch windows");
        AutomationProperties.SetAcceleratorKey(_switchButton,"Ctrl+Shift+Tab");
        _switchButton.Click += (_,_) => OpenSwitcher();
        DockRow.Children.Insert(DockRow.Children.IndexOf(ArrangeButton),_switchButton);
        DockRow.Children.Insert(DockRow.Children.IndexOf(_switchButton),_overflowTools);
        if (_replacement)
        {
            Activated += LowerDesktop;
            HomeButton.ToolTip = "Minimise all tools and apps";
            AutomationProperties.SetName(HomeButton, "Minimise all tools and apps");
            SwitchHint.Text = "Ctrl+Tab in Daybreak switches tools and apps";
            ((DockPanel)DockFrame.Child).Children.Add(WindowStrip(null));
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

    private static TextBlock SwitchIcon(string symbol)=>new()
    {
        Text=symbol, FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize=21,
        VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center, Foreground=Theme.BarCool
    };

    internal void TogglePin(string key)
    {
        if (_closing || !(Keys.Contains(key) || ExtraKeys.Contains(key) || _appButtons.ContainsKey(key))) return;
        if (!_pinned.Remove(key)) _pinned.Add(key);
        RefreshSwitcher();
        PinsChanged?.Invoke();
    }

    private void RefreshSwitcher()
    {
        if (_closing || _switchButton==null) return;
        _canCycle = CanCycle;
        _switchOrder.RemoveAll(k=>!_tools.ContainsKey(k) && !_appButtons.ContainsKey(k) &&
            (!_replacement || !InstalledWindows.Any(row=>InstalledKey(row)==k)));
        if (_front is string current)
        {
            _switchOrder.Remove(current);
            _switchOrder.Insert(0,current);
        }
        foreach (var button in new[]{NoteButton,CalcButton,MonitorButton,FilesButton})
            button.Visibility=IsPinned((string)button.Tag) || Tool((string)button.Tag)!=null ? Visibility.Visible:Visibility.Collapsed;
        foreach (var (key,app) in _appButtons)
            app.Dock.Visibility=IsPinned(key) || _apps?.State(key)!=TrialAppState.Closed ? Visibility.Visible : Visibility.Collapsed;
        // Keep the main dock keyboard order stable. Extra tools are pinned to
        // the right of the fixed slots, with running tools behind them.
        string[] show=_pinned.Concat(_tools.Keys).Where(k=>ExtraKeys.Contains(k)).Distinct().ToArray();
        foreach (var old in _extraTools.Keys.Except(show).ToArray())
        {
            var b=_extraTools[old];
            if (_hoverButton==b) HideHover();
            _overflowTools.Children.Remove(b);
            _extraTools.Remove(old);
        }
        int order=0;
        foreach (string key in show)
        {
            if (!_extraTools.TryGetValue(key,out var button))
            {
                var glyph=SwitchIcon(key switch
                {
                    "activity"=>"\uE9D2","settings"=>"\uE713","attention"=>"\uEA8F","controls"=>"\uE9E9",
                    "pulse"=>"\uE9D9","projects"=>"\uE821","search"=>"\uE721","calendar"=>"\uE787",
                    "sessions"=>"\uE81C","reminders"=>"\uE73A","notes"=>"\uE70B","weather"=>"\uE706",
                    "keyboard"=>"\uE765","briefing"=>"\uE8A1",_=>"\uE950"
                });
                var mark=new Border{Style=(Style)FindResource("BarMark")};
                button=new Button{Content=new Grid{Children={glyph,mark}},Tag=key,Width=42,
                    Style=(Style)FindResource("DockAction"),Padding=new Thickness(5,0,5,0)};
                WireSwitchButton(button,key,ToolName(key));
                button.Click += DockClick;
                _extraTools.Add(key,button);
            }
            if (_overflowTools.Children.IndexOf(button)!=order)
            {
                _overflowTools.Children.Remove(button);
                _overflowTools.Children.Insert(order,button);
            }
            order++;
            var marker=(Border)((Grid)button.Content).Children[1];
            var tool=Tool(key);
            bool active=DockToolActive(key,tool);
            button.Background=active ? Theme.BarAlt: Brushes.Transparent;
            marker.Visibility=tool==null ? Visibility.Hidden:Visibility.Visible;
            marker.Width=active ? 18 : 7;
            string state=tool==null ? "Open" : !tool.IsVisible ? "Restore" : active ? "Minimise":"Switch to";
            button.ToolTip=state+" "+ToolName(key);
            AutomationProperties.SetName(button,(string)button.ToolTip);
        }
        if (_hover?.Target is { } hovered && !StillHere(hovered)) HideHover();
        AdaptDock(Home.ActualWidth>0 ? Home.ActualWidth : Width);
    }

    // At the smallest width keep the primary and trial buttons accessible.
    // Overflow is always available via Switch windows and Start.
    private double FitShellButtons(double width)
    {
        if (_switchButton==null) return 0;
        int available=(int)Math.Max(0,Math.Floor((width-640)/42));
        int index=0;
        foreach (Button child in _overflowTools.Children)
            child.Visibility=index++<available ? Visibility.Visible:Visibility.Collapsed;
        bool show=width>=540 || _appButtons.Count<3;
        _switchButton.Visibility=show ? Visibility.Visible:Visibility.Collapsed;
        return (show ? 40:0) + 42*Math.Min(index,available);
    }

    private bool DockToolActive(string key, Window? tool) =>
        tool?.IsVisible == true && (_replacement ? tool.IsActive : _front == key);

    private nint DockForeground(Button button)
    {
        var press = _dockPress;
        _dockPress = null;
        return press is { } down && down.Button == button ? down.Foreground : WorkspaceWindows.Foreground;
    }

    private void WireSwitchButton(Button button,string key,string? name)
    {
        if (_replacement)
        {
            // The bar declines WM_MOUSEACTIVATE, but WPF can still focus the
            // button before Click. Remember only this press, never a poll.
            button.PreviewMouseLeftButtonDown += (_,_) => _dockPress = (button, WorkspaceWindows.Foreground);
            // ButtonBase releases capture before raising Click. Discard a
            // cancelled drag after the current routed event has finished.
            button.LostMouseCapture += (_,_) => Dispatcher.InvokeAsync(() =>
            {
                if (_dockPress?.Button == button) _dockPress = null;
            }, DispatcherPriority.Send);
        }
        bool installed = name == null;
        var menu = new ContextMenu {Background=Theme.Card,Foreground=Theme.Ink};
        var open = new MenuItem{Header="Open "+name,MinHeight=36};
        var minimise = new MenuItem{Header="Minimise",MinHeight=36};
        var close = new MenuItem{Header="Close window…",MinHeight=36};
        var pin = new MenuItem{Header="Pin to taskbar",MinHeight=36};
        var windows = new MenuItem{Header="Switch windows",MinHeight=36};
        menu.Items.Add(open); menu.Items.Add(minimise); menu.Items.Add(close);
        menu.Items.Add(new Separator());
        if (installed) AddWindowPinChoice(menu, key);
        else menu.Items.Add(pin);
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
        AutomationProperties.SetHelpText(button,"Right-click or press Shift+F10 for window actions and available pins.");
        button.MouseEnter += (_,_) =>
        {
            if (_closing || !PreviewsAllowed || _switchView!=null || !button.IsEnabled || menu.IsOpen) return;
            if (_hoverButton==button && _hover!=null) { _hoverTimer.Stop(); return; }
            HideHover();
            if (!installed && Tool(key)==null && !_appButtons.ContainsKey(key)) return;
            _hoverButton=button;
            WaitHover(360);
        };
        button.MouseLeave += (_,_) =>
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
            var x=target.PointToScreen(new Point(target.ActualWidth/2,0)).X/VisualTreeHelper.GetDpi(target).DpiScaleX;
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
