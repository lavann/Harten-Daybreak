using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

// Only windows owned by the shell and the trial job can make this list.
// No document names, desktop-wide scans or captured preview bitmaps.
namespace Daybreak;

internal sealed record ShellTarget(string Key, string Name, string State, nint Handle, uint Pid, Window? Tool);

internal sealed class ShellSwitchView : Window
{
    private readonly ShellTarget[] _items;
    private readonly Func<ShellTarget,bool> _valid;
    private readonly Action<ShellTarget> _choose;
    private readonly ListBox _list = new();
    private readonly TextBlock _empty;
    private readonly Border _surface;
    private readonly bool _preview;
    private readonly TextBlock _counter;
    private WindowPreviewThumbnail? _thumbnail;
    private bool _closed;
    internal bool Cycle { get; }
    internal bool HasPreviews => _preview;
    internal Action<ShellTarget>? CloseSelected { get; set; }
    internal int Count => _items.Length;
    internal int Selected => _list.SelectedIndex;
    internal ShellTarget? Target => _list.SelectedItem is ListBoxItem { Tag: ShellTarget target } ? target : null;

    internal ShellSwitchView(ShellTarget[] items, int selected, Rect area, bool preview, bool cycle,
        Func<ShellTarget, bool> valid, Action<ShellTarget> choose, Rect? hover = null)
    {
        _items = items;
        _valid = valid;
        _choose = choose;
        _preview = preview;
        Cycle = cycle;
        bool compact = hover.HasValue;
        bool passive = compact || cycle;
        Title = compact ? "Taskbar preview" : "Switch windows · Daybreak Shell";
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        ShowInTaskbar = false;
        ShowActivated = Focusable = !passive;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        Topmost = true;
        Width = hover?.Width ?? Math.Max(1,Math.Min(area.Width-24,preview ? 693 : 416));
        Height = hover?.Height ?? Math.Max(1,Math.Min(area.Height-24,Math.Clamp(119+items.Length*60,298,482)));
        Left = hover?.Left ?? area.Left+(area.Width-Width)/2;
        Top = hover?.Top ?? area.Top+(area.Height-Height)/2;
        var body = new DockPanel { Margin = new Thickness(compact ? 11 : 16) };
        Content = new Border { Child=body, Background=Theme.Surface, BorderBrush=Theme.Line, BorderThickness=new(1) };
        var title = new DockPanel { Margin = new Thickness(0,0,0,compact ? 7:12) };
        DockPanel.SetDock(title,Dock.Top);
        body.Children.Add(title);
        _counter = Text("",13,Theme.Accent);
        DockPanel.SetDock(_counter,Dock.Right);
        AutomationProperties.SetLiveSetting(_counter,AutomationLiveSetting.Polite);
        title.Children.Add(_counter);
        title.Children.Add(Text(compact ? items[0].Name : "Switch windows",compact ? 15:19,Theme.Ink,true));
        if (!compact)
        {
            var footer = new DockPanel { Margin = new Thickness(0,10,0,0) };
            DockPanel.SetDock(footer,Dock.Bottom);
            body.Children.Add(footer);
            Button Action(string caption,Action click)
            {
                var action = new Button { Content = caption, Style=(Style)FindResource("Pill"), Padding=new(12,6,12,6), Margin=new(5,0,0,0) };
                action.Click += (_,_) => click();
                DockPanel.SetDock(action,Dock.Right);
                footer.Children.Add(action);
                return action;
            }
            var go = Action("Switch",Accept);
            go.Background = Theme.Accent;
            go.Foreground = Theme.AccentInk;
            Action("Cancel",Close);
            if (!cycle)
                Action("Close window…",() =>
                {
                    if (Target is not { } row || _closed || !_valid(row)) return;
                    Close();
                    CloseSelected?.Invoke(row);
                });
            footer.Children.Add(Text(cycle ? "Release Alt to switch   ·   Esc to cancel" : "↑ ↓  Select   ·   Enter  Switch   ·   Esc  Cancel",12.5,Theme.Muted));
        }
        _empty = Text("",14,Theme.Muted);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _surface = new Border { Background=Theme.Soft, CornerRadius=new(8), Child=_empty, Cursor=Cursors.Hand };
        _surface.MouseLeftButtonDown += (_,e) => { e.Handled=true; Accept(); };
        if (compact || preview && Width >= 526)
        {
            if (!compact)
            {
                _surface.Width = Width * .45;
                _surface.Margin = new Thickness(12,0,0,0);
                DockPanel.SetDock(_surface,Dock.Right);
            }
            body.Children.Add(_surface);
        }
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new(0);
        _list.Foreground = Theme.Ink;
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_list,"Open shell windows");
        if (!compact) body.Children.Add(_list);
        foreach (var target in items)
        {
            var row = new StackPanel();
            row.Children.Add(Text(target.Name,15,Theme.Ink,true));
            row.Children.Add(Text(target.State,12.5,Theme.Muted));
            var item = new ListBoxItem { Tag=target, Margin=new(0,0,0,4), Padding=new Thickness(0),
                Content=new Border { Child=row, CornerRadius=new(8), BorderThickness=new(1), Padding=new(12,7,12,7) } };
            AutomationProperties.SetName(item,$"{target.Name} · {target.State}");
            item.PreviewMouseLeftButtonDown += (_,e) => { e.Handled=true; _list.SelectedItem=item; Accept(); };
            _list.Items.Add(item);
        }
        _list.SelectionChanged += (_,_) => Present();
        _list.SelectedIndex = selected;
        Loaded += (_,_) => { if (!passive) _list.Focus(); Present(); };
        // Accept, Escape and a pointer click can all close an active window.
        // WM_ACTIVATE may then arrive inside Close, before Closed is raised.
        Closing += (_,_) => _closed=true;
        Closed += (_,_) => _thumbnail?.Dispose();
        if (!passive) Deactivated += (_,_) => Dispatcher.InvokeAsync(() =>
        {
            if (!_closed && IsVisible && !IsActive) Close();
        }, System.Windows.Threading.DispatcherPriority.Background);
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter) Accept();
            else if (e.Key is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right)
                Move(e.Key is Key.Up or Key.Left || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            else return;
            e.Handled=true;
        };
    }

    private static TextBlock Text(string value,double size,Brush brush,bool bold=false) => new()
    {
        Text=value, FontSize=size, Foreground=brush, FontWeight=bold ? FontWeights.SemiBold:FontWeights.Normal,
        VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis
    };

    internal void Move(bool back) => _list.SelectedIndex = AltTabOrder.Next(Count,Selected,back);

    private void Present()
    {
        if (_closed || Target is not { } target) return;
        foreach (ListBoxItem item in _list.Items)
        {
            var card = (Border)item.Content;
            card.Background = item.IsSelected ? Theme.Hover : Theme.Card;
            card.BorderBrush = item.IsSelected ? Theme.Accent : Theme.Line;
        }
        _counter.Text = _list.Parent==null ? "" : $"{Selected+1} of {Count}";
        AutomationProperties.SetName(_counter,target.Name+" "+_counter.Text);
        if (_list.IsVisible) _list.ScrollIntoView(_list.SelectedItem);
        _thumbnail?.Dispose();
        _thumbnail = null;
        _empty.Text = !_valid(target) ? "Window closed" :
            target.State=="Minimised" ? target.State : "Preview unavailable";
        AutomationProperties.SetName(_surface,target.Name);
        if (!_surface.IsVisible || !_preview || !_valid(target) || target.State=="Minimised") return;
        UpdateLayout();
        _thumbnail = WindowPreviewThumbnail.Attach(_surface,target.Handle,target.Pid);
        if (_thumbnail != null) _empty.Text="";
    }

    internal void Accept()
    {
        if (_closed || Target is not { } target) return;
        Close();
        if (_valid(target)) _choose(target);
    }
}
