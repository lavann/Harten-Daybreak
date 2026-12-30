using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// One short-lived shell worker across both pickers. Only realised rows ask
// for icons. Unloading or recycling a row withdraws its queued request.
[ContentProperty(nameof(Fallback))]
internal sealed class StartIcon : Grid
{
    private readonly Image _image = new();
    public TextBlock? Fallback
    {
        get => Children.Count == 2 ? (TextBlock)Children[1] : null;
        set
        {
            if (Children.Count == 2) Children.RemoveAt(1);
            if (value == null) return;
            value.Visibility = Source == null ? Visibility.Visible : Visibility.Collapsed;
            Children.Add(value);
        }
    }
    internal ImageSource? Source
    {
        get => _image.Source;
        private set
        {
            _image.Source = value;
            NativeTaskbar.Changed(Window.GetWindow(this));
            if (Fallback is { } text) text.Visibility = value == null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
        nameof(IconKey), typeof(AppCatalog.IconKey?), typeof(StartIcon),
        new PropertyMetadata(null, (sender, _) => ((StartIcon)sender).UpdateIcon()));
    public AppCatalog.IconKey? IconKey
    {
        get => (AppCatalog.IconKey?)GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    private const int Limit = 48;
    private static readonly Dictionary<AppCatalog.IconKey, BitmapSource?> Cache = new();
    private static readonly Queue<AppCatalog.IconKey> Order = new();
    private static readonly LinkedList<Request> Pending = new();
    private static bool _running;
    private sealed record Request(AppCatalog.IconKey Key, WeakReference<StartIcon> Target);
    private LinkedListNode<Request>? _pending;

    public StartIcon()
    {
        Width = Height = 24;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Children.Add(_image);
        Loaded += (_, _) => UpdateIcon();
        Unloaded += (_, _) => UpdateIcon(clear: true);
    }

    private void UpdateIcon(bool clear = false)
    {
        Source = null;
        lock (Pending)
        {
            if (_pending?.List != null) Pending.Remove(_pending);
            _pending = null;
            if (clear || !IsLoaded || IconKey is not { } key) return;
            if (Cache.TryGetValue(key, out var icon)) { Source = icon; return; }
            _pending = Pending.AddLast(new Request(key, new(this)));
            if (_running)
            {
                Monitor.Pulse(Pending);
                return;
            }
            var worker = new Thread(Read) { Name = "Daybreak app icons", IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            _running = true;
        }
    }

    private static void Read()
    {
        while (true)
        {
            LinkedListNode<Request> node;
            BitmapSource? icon;
            bool cached;
            lock (Pending)
            {
                // A short grace period avoids starting a new thread for each
                // row during continuous scrolling. No idle polling.
                if (Pending.First == null) Monitor.Wait(Pending, 350);
                if (Pending.First == null) { _running = false; return; }
                node = Pending.First;
                Pending.RemoveFirst();
                cached = Cache.TryGetValue(node.Value.Key, out icon);
            }
            var key = node.Value.Key;
            if (!cached)
            {
                try
                {
                    using var cpuScope = DaybreakCpu.Measure(CpuArea.Catalogue);
                    var (item, program) = AppCatalog.IconSource(key);
                    icon = item != null ? ShellIcon.Item(item) : program != null ? ShellIcon.Program(program) : null;
                }
                catch (Exception) { icon = null; } // Missing or broken icon. Keep the glyph.
                lock (Pending)
                {
                    if (Order.Count >= Limit) Cache.Remove(Order.Dequeue());
                    Order.Enqueue(key);
                    Cache[key] = icon;
                }
            }
            if (node.Value.Target.TryGetTarget(out var target))
                target.Dispatcher.InvokeAsync(() =>
                {
                    if (target._pending != node) return;
                    target._pending = null;
                    target.Source = icon;
                });
        }
    }
}
