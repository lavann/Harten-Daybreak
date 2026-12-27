using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal static class StartAnchor
{
    // Subscribe only for the life of this launcher. Keep the same search,
    // selection and keyboard focus while the physical taskbar moves.
    internal static void Attach(Window popup, DesktopTaskbar source)
    {
        source.HoldStart(true);
        bool closed = false;
        void Place()
        {
            if (closed) return;
            try
            {
                if (!source.IsVisible || !source.Reserved) { LostSource(); return; }
                Visual reference = popup.IsLoaded ? popup : source;
                var dpi = VisualTreeHelper.GetDpi(reference);
                var work = source.TrayArea(reference);
                var button = source.StartButton.PointToScreen(new Point());
                var bar = source.PointToScreen(new Point());
                var rect = source.AtTop
                    ? StartPlacement.Below(work.Left, work.Top, work.Right, work.Bottom,
                        button.X / dpi.DpiScaleX, work.Top)
                    : StartPlacement.Above(work.Left, work.Top, work.Right, work.Bottom,
                        button.X / dpi.DpiScaleX, bar.Y / dpi.DpiScaleY);
                popup.Width = rect.Width;
                popup.Height = rect.Height;
                popup.Left = rect.Left;
                popup.Top = rect.Top;
            }
            catch (InvalidOperationException) { LostSource(); }
        }

        void LostSource()
        {
            popup.Dispatcher.InvokeAsync(() =>
            {
                if (!closed && popup is not Launcher { Busy: true }) popup.Close();
            });
        }
        void Loaded(object sender, RoutedEventArgs e) => Place();
        void DpiChanged(object sender, DpiChangedEventArgs e) =>
            popup.Dispatcher.InvokeAsync(Place, DispatcherPriority.Loaded);
        void Removed(object? sender, EventArgs e) => LostSource();

        source.PlacementChanged += Place;
        source.VisualPositionChanged += Place;
        source.Closed += Removed;
        popup.Loaded += Loaded;
        popup.DpiChanged += DpiChanged;
        popup.Closed += (_, _) =>
        {
            closed = true;
            source.HoldStart(false);
            source.PlacementChanged -= Place;
            source.VisualPositionChanged -= Place;
            source.Closed -= Removed;
            popup.Loaded -= Loaded;
            popup.DpiChanged -= DpiChanged;
        };
        Place();
    }
}
