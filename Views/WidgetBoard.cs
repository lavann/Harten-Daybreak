using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// Leave the canvas background null so the desktop and its icons stay clickable.
internal sealed class WidgetBoard : Canvas, IDisposable
{
    private sealed class Session(WidgetCatalogue catalogue)
    {
        internal readonly WidgetCatalogue Catalogue = catalogue;
        internal readonly FocusCycle Focus = new();
    }

    private static Session? _desktop, _shell, _workspace;
    private static Session For(bool shell) => shell ? _shell ??= new(new WidgetCatalogue(null)) :
        _workspace ?? (_desktop ??= new(new WidgetCatalogue(Profile.Folder)));
    internal static void UseWorkspace(WidgetCatalogue? gallery)
    {
        if (ReferenceEquals(_workspace?.Catalogue, gallery)) return;
        _workspace = gallery == null ? null : new(gallery);
    }
    internal static bool HasWidgets(bool shell) => For(shell).Catalogue.Slots.Any(slot => slot.Visible);
    internal static void ResetShell() => _shell = null;

    private readonly Session _session;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private bool _disposed;
    internal event Action? Arranged;

    internal static void OpenGallery(Window? owner, bool shell, Action changed)
    {
        var session = For(shell);
        var gallery = new WidgetGallery(owner, session.Catalogue, shell);
        gallery.ShowDialog();
        if (!gallery.Changed) return;
        if (!session.Catalogue.Slots.Any(s => s.Key == "focus" && s.Visible))
            session.Focus.Reset();
        changed();
    }

    internal WidgetBoard(bool shell)
    {
        _session = For(shell);
        ClipToBounds = true;
        _timer.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => Tick();
        SizeChanged += (_, _) => ArrangeCards();
        Refresh();
    }

    internal void Refresh()
    {
        if (_disposed) return;
        _timer.Stop();
        Children.Clear();
        foreach (var slot in _session.Catalogue.Slots.Where(s => s.Visible))
        {
            var face = new WidgetBoardFace(slot, _session.Focus, Tick);
            var tile = new Viewbox { Child = face, Stretch = Stretch.Uniform };
            Children.Add(tile);
            WireDrag(tile, slot.Key);
        }
        ArrangeCards();
        Tick();
    }

    private void Tick()
    {
        _timer.Stop();
        if (_disposed || !IsVisible || Children.Count == 0) return;
        var now = DateTimeOffset.Now;
        bool running = _session.Focus.Running(Environment.TickCount64);
        bool clock = false;
        foreach (Viewbox tile in Children)
        {
            var face = (WidgetBoardFace)tile.Child;
            if (face.Slot.Card is { Date: null }) continue;
            clock |= face.Slot.Key != "focus";
            face.Update(now);
        }
        if (!running && !clock) return;
        _timer.Interval = running ? TimeSpan.FromSeconds(1) :
            TimeSpan.FromMilliseconds(60050 - now.TimeOfDay.TotalMilliseconds % 60000);
        _timer.Start();
    }

    private void ArrangeCards()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        if (Children.Count == 0) { Arranged?.Invoke(); return; }
        var first = (WidgetBoardFace)((Viewbox)Children[0]).Child;
        double cellWidth = first.Width + 12, cellHeight = first.Height + 12;
        int cols = Enumerable.Range(1, Math.Min(3, Children.Count)).MaxBy(n =>
            Math.Min(ActualWidth / (cellWidth * n), ActualHeight / (cellHeight * Math.Ceiling((double)Children.Count / n))));
        int rows = (Children.Count + cols - 1) / cols;
        double scale = Math.Min(1, Math.Min(ActualWidth / (cellWidth * cols), ActualHeight / (cellHeight * rows)));
        for (int i = 0; i < Children.Count; i++)
        {
            var tile = (Viewbox)Children[i];
            string key = ((WidgetBoardFace)tile.Child).Slot.Key;
            // The gallery can remove a slot while its modal window is still
            // open and the display resizes. Its owner refreshes on close.
            var slot = _session.Catalogue.Slots.FirstOrDefault(s => s.Key == key) ?? ((WidgetBoardFace)tile.Child).Slot;
            tile.Width = first.Width * scale;
            tile.Height = first.Height * scale;
            double x = ActualWidth - tile.Width, y = ActualHeight - tile.Height;
            SetLeft(tile, slot.X * x ?? x / 2 + (i % cols - (cols - 1) * .5) * cellWidth * scale);
            SetTop(tile, slot.Y * y ?? y / 2 + (i / cols - (rows - 1) * .5) * cellHeight * scale);
        }
        Arranged?.Invoke();
    }

    private void WireDrag(Viewbox tile, string key)
    {
        Point origin = default;
        DpiScale dpi = default;
        _ = new WidgetDrag(tile, () =>
        {
            origin = new(GetLeft(tile), GetTop(tile));
            dpi = VisualTreeHelper.GetDpi(this);
            foreach (UIElement other in Children) SetZIndex(other, other == tile ? 1 : 0);
        }, (dx, dy) =>
        {
            SetLeft(tile, Math.Clamp(origin.X + dx / dpi.DpiScaleX, 0, Math.Max(0, ActualWidth - tile.Width)));
            SetTop(tile, Math.Clamp(origin.Y + dy / dpi.DpiScaleY, 0, Math.Max(0, ActualHeight - tile.Height)));
        }, cancelled =>
        {
            if (_disposed || !Children.Contains(tile)) return;
            if (!cancelled)
            {
                try
                {
                    _session.Catalogue.Move(key, WidgetPosition.Fraction(GetLeft(tile), ActualWidth - tile.Width),
                        WidgetPosition.Fraction(GetTop(tile), ActualHeight - tile.Height));
                }
                catch (Exception ex) when (WidgetCatalogue.Expected(ex))
                {
                    MessageBox.Show("Couldn’t save the new widget position. Check widgets.json and reopen Daybreak.",
                        "Widget gallery", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            ArrangeCards();
        });
    }

    public void Dispose()
    {
        _disposed = true;
        Arranged = null;
        _timer.Stop();
        Children.Clear();
    }
}
