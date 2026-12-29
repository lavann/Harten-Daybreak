using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

// Keep controls open while crossing to a menu or preview. No idle polling
// while the strip is collapsed or the pointer is resting on the taskbar.
internal sealed class TaskbarReveal : IDisposable
{
    internal const string MenuLabel = "Auto-hide Daybreak taskbar";

    internal static void AddToggle(ContextMenu menu, Func<bool> enabled, Action toggle)
    {
        var item = new MenuItem
        {
            Header = MenuLabel, IsCheckable = true, IsChecked = enabled(),
            ToolTip = "Move to the screen edge to reveal the taskbar. Applies to all Daybreak taskbars."
        };
        // Personalise or another monitor may have changed the shared setting.
        menu.Opened += (_, _) => item.IsChecked = enabled();
        item.Click += (_, _) => toggle();
        menu.Items.Insert(0, item);
    }

    private readonly UIElement _target;
    private readonly Func<bool> _busy;
    private readonly Action<bool> _paint;
    private readonly DispatcherTimer _delay = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(850) };
    private bool _auto, _disposed;
    internal bool Shown { get; private set; } = true;

    internal TaskbarReveal(UIElement target, Func<bool> busy, Action<bool> paint)
    {
        _target = target;
        _busy = busy;
        _paint = paint;
        _delay.Tick += Collapse;
        target.MouseEnter += Enter;
        target.MouseLeave += Leave;
        target.PreviewMouseDown += Click;
        target.PreviewTouchDown += Touch;
        target.GotKeyboardFocus += Focused;
        target.LostKeyboardFocus += Unfocused;
    }

    internal void Apply(bool auto)
    {
        _auto = auto;
        _delay.Stop();
        Set(true);
        Schedule();
    }

    internal void Set(bool reveal)
    {
        if (_disposed || Shown == reveal || (!_auto && !reveal)) return;
        Shown = reveal;
        _paint(reveal);
        if (!reveal) _delay.Stop();
    }

    internal void Reveal()
    {
        _delay.Stop();
        Set(true);
        Schedule();
    }

    private void Schedule()
    {
        if (_auto && !_disposed && Shown && !_target.IsMouseOver) _delay.Start();
    }

    private void Enter(object sender, MouseEventArgs args) => Reveal();
    private void Leave(object sender, MouseEventArgs args) => Schedule();
    private void Focused(object sender, KeyboardFocusChangedEventArgs args) => Reveal();
    private void Unfocused(object sender, KeyboardFocusChangedEventArgs args) => Schedule();
    private void Click(object sender, MouseButtonEventArgs args)
    {
        if (Shown) return;
        args.Handled = true;
        Reveal();
    }
    private void Touch(object? sender, TouchEventArgs args)
    {
        if (Shown) return;
        args.Handled = true;
        Reveal();
    }

    private void Collapse(object? sender, EventArgs args)
    {
        if (_target.IsMouseOver) { _delay.Stop(); return; }
        if (_target.IsMouseCaptureWithin || _target.AreAnyTouchesCapturedWithin ||
            (_target.IsKeyboardFocusWithin && InputManager.Current.MostRecentInputDevice is KeyboardDevice) ||
            _busy()) return;
        Set(false);
    }

    public void Dispose()
    {
        _disposed = true;
        _delay.Stop();
        _target.MouseEnter -= Enter;
        _target.MouseLeave -= Leave;
        _target.PreviewMouseDown -= Click;
        _target.PreviewTouchDown -= Touch;
        _target.GotKeyboardFocus -= Focused;
        _target.LostKeyboardFocus -= Unfocused;
    }
}
