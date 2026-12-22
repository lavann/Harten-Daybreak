using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Daybreak;

// One recognizer stays with a group as it moves between the preview and desktop.
internal sealed class WidgetDrag
{
    private readonly FrameworkElement _target;
    private readonly Action _begin;
    private readonly Action<double, double> _moved;
    private readonly Action<bool> _end;
    private UIElement? _root;
    private IInputElement? _capture;
    private Point _origin;
    private Vector _threshold, _last;
    private bool _dragging, _ownCapture;

    internal WidgetDrag(FrameworkElement target, Action begin, Action<double, double> moved, Action<bool> end)
    {
        _target = target;
        _begin = begin;
        _moved = moved;
        _end = end;

        // Observe the bubbling press after ButtonBase has taken its normal capture.
        target.AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler(Press), true);
        target.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(Move), true);
        target.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(Release), true);
        target.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(LostCapture), true);
        target.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(QueryCursor), true);
        target.IsVisibleChanged += (_, _) => { if (!target.IsVisible) Finish(true); };
        PresentationSource.AddSourceChangedHandler(target, (_, e) =>
        {
            if (_root != null && e.NewSource?.RootVisual != _root) Finish(true);
        });
    }

    private bool Excluded(DependencyObject? node)
    {
        while (node != null && node != _target)
        {
            if (node is Thumb or ScrollBar) return true;
            node = node is Visual or Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return node != _target;
    }

    private void Press(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _root != null ||
            e.StylusDevice?.TabletDevice.Type == TabletDeviceType.Touch ||
            Excluded(e.OriginalSource as DependencyObject) ||
            PresentationSource.FromVisual(_target)?.RootVisual is not UIElement root) return;

        // Plain surfaces (such as the weekday) need capture even before the
        // threshold, so a quick movement off the edge doesn't lose the gesture.
        if (Mouse.Captured != null && !_target.IsMouseCaptureWithin) return;
        _ownCapture = Mouse.Captured == null;
        if (_ownCapture && !_target.CaptureMouse()) return;
        _capture = Mouse.Captured;
        _root = root;
        _origin = _target.PointToScreen(e.GetPosition(_target));
        var dpi = VisualTreeHelper.GetDpi(_target);
        _threshold = new Vector(SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX,
                                SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY);
        _last = default;
    }

    private void Move(object sender, MouseEventArgs e)
    {
        if (_root == null || e.LeftButton != MouseButtonState.Pressed) return;
        if (Mouse.Captured != _capture || PresentationSource.FromVisual(_target)?.RootVisual != _root)
        {
            Finish(true);
            return;
        }

        // Compute both positions in physical pixels. The group's own coordinate
        // system moves underneath the pointer during the drag.
        Vector delta = _target.PointToScreen(e.GetPosition(_target)) - _origin;
        if (!_dragging)
        {
            if (Math.Abs(delta.X) <= _threshold.X && Math.Abs(delta.Y) <= _threshold.Y) return;
            // Change the expected owner first: capture transfer synchronously
            // notifies the old child button, clearing its pressed state.
            _capture = _target;
            _ownCapture = true;
            if (!_target.IsMouseCaptured && !_target.CaptureMouse())
            {
                Finish(true);
                return;
            }
            if (_root == null) return;
            _dragging = true;
            _root.PreviewKeyDown += Escape;
            _begin();
            Mouse.UpdateCursor();
        }
        e.Handled = true;
        if (_dragging && delta != _last)
        {
            _last = delta;
            _moved(delta.X, delta.Y);
        }
    }

    private void Release(object sender, MouseButtonEventArgs e)
    {
        if (_root == null || e.ChangedButton != MouseButton.Left) return;
        // Suppress ButtonBase's release click only after a real drag.
        if (_dragging) e.Handled = true;
        Finish(false);
    }

    private void LostCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == _capture) Finish(true);
    }

    private void Escape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Finish(true);
    }

    private void QueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (!_dragging) return;
        e.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void Finish(bool cancelled)
    {
        if (_root == null) return;
        bool started = _dragging;
        _root.PreviewKeyDown -= Escape;
        _root = null;
        _dragging = false;
        _capture = null;
        if (_ownCapture && _target.IsMouseCaptured) _target.ReleaseMouseCapture();
        if (!started) return;
        Mouse.UpdateCursor();
        _end(cancelled);
    }
}
