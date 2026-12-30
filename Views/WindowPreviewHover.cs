using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

// Only the hovered app owns a delay. A brief grace period lets the pointer
// cross the gap from the taskbar without immediately losing the popup.
internal sealed class WindowPreviewHover
{
    private readonly DesktopTaskbar _bar;
    private readonly DispatcherTimer _delay = new(DispatcherPriority.Background);
    private IReadOnlyList<SwitchGroup> _groups = [];
    private string? _key;
    private Button? _target;
    private WindowPreview? _popup;
    internal bool Enabled { get; set; }
    internal bool Open => _popup != null;

    internal WindowPreviewHover(DesktopTaskbar bar)
    {
        _bar = bar;
        _delay.Tick += Tick;
        bar.PreviewMouseDown += (_, _) => Hide();
        bar.ContextMenuOpening += (_, _) => Hide();
        bar.IsVisibleChanged += (_, _) => Hide();
        bar.IsEnabledChanged += (_, _) => Hide();
        bar.PlacementChanged += Hide;
        bar.VisualPositionChanged += Hide;
        bar.Closed += (_, _) => { Hide(); _groups = []; };
    }

    internal void Watch(string key, Button button)
    {
        ToolTipService.SetIsEnabled(button, !Enabled);
        button.MouseEnter += (_, _) =>
        {
            if (_target == button) { if (_popup != null) _delay.Stop(); return; }
            Hide();
            if (!Enabled || _bar.PreviewSelected == null || !button.IsEnabled ||
                Mouse.LeftButton != MouseButtonState.Released || Mouse.RightButton != MouseButtonState.Released) return;
            _target = button;
            _key = key;
            Wait(340);
        };
        button.MouseLeave += (_, _) =>
        {
            if (_target != button) return;
            if (_popup == null) Hide();
            else if (!_popup.IsMouseOver) Wait(240);
        };
        button.AddHandler(ContextMenuService.ContextMenuOpeningEvent,new ContextMenuEventHandler((_,_)=>Hide()),true);
    }

    internal void Update(IReadOnlyList<SwitchGroup> groups)
    {
        _groups = groups;
        if (_popup == null) return;
        if (Current() is { } group) _popup.Refresh(group);
        else Hide();
    }

    internal void Retire(Button button)
    {
        if (button == _target) Hide();
    }

    private SwitchGroup? Current() => Enabled && _bar is { Reserved: true, IsVisible: true, IsEnabled: true } &&
        _target is { IsVisible: true, IsEnabled: true } && _target.ContextMenu?.IsOpen != true &&
        _bar.ContextMenu?.IsOpen != true ? _groups.FirstOrDefault(g => g.Key == _key) : null;

    private void Wait(int milliseconds)
    {
        _delay.Stop();
        _delay.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _delay.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        _delay.Stop();
        if (_popup != null)
        {
            if (!_popup.IsMouseOver && _target?.IsMouseOver != true) Hide();
            return;
        }
        if (Current() is not { } group || _target?.IsMouseOver != true) { Hide(); return; }
        var popup = new WindowPreview(_bar, _target, group);
        _popup = popup;
        popup.MouseEnter += (_, _) => { if (_popup == popup) _delay.Stop(); };
        popup.MouseLeave += (_, _) => { if (_popup == popup && _target?.IsMouseOver != true) Wait(240); };
        popup.Closed += (_, _) => { if (_popup == popup) Reset(); };
        popup.Selected += window =>
        {
            if (_popup != popup) return;
            var current = Current()?.Windows.FirstOrDefault(row => row.Handle == window.Handle &&
                row.ProcessId == window.ProcessId && row.Info.SessionKey == window.Info.SessionKey);
            Hide();
            if (current != null) _bar.PreviewSelected?.Invoke(current);
        };
        if (!popup.Open()) Hide();
    }

    private void Reset()
    {
        _delay.Stop();
        _target = null;
        _key = null;
        _popup = null;
    }

    internal void Hide()
    {
        var popup = _popup;
        Reset();
        popup?.Dismiss();
    }
}
