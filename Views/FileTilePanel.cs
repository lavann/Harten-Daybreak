using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Daybreak;

// Keep the ListBox's own item generator, selection and drag targets. A
// photo directory can have 50,000 rows. Realise just the viewport plus
// one row on either side, independent of the number of files in the tab.
internal sealed class FileTilePanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty TileHeightProperty = DependencyProperty.Register(
        nameof(TileHeight), typeof(double), typeof(FileTilePanel),
        new FrameworkPropertyMetadata(124d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double TileHeight { get => (double)GetValue(TileHeightProperty); set => SetValue(TileHeightProperty, value); }
    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => ViewportWidth;
    public double ExtentHeight { get; private set; }
    public double ViewportWidth { get; private set; }
    public double ViewportHeight { get; private set; }
    public double VerticalOffset { get; private set; }
    public double HorizontalOffset => 0;
    private int _columns = 1, _first;
    private double _width;

    protected override Size MeasureOverride(Size available)
    {
        var list = ItemsControl.GetItemsOwner(this);
        if (list == null) return default;
        int count = list.Items.Count;
        var width = double.IsFinite(available.Width) ? available.Width : list.ActualWidth;
        var height = double.IsFinite(available.Height) ? available.Height : list.ActualHeight;
        int columns = Math.Max(1, (int)(width / (TileHeight > 150 ? 194 : 122)));
        double extent = Math.Ceiling((double)count / columns) * TileHeight;
        double y = Math.Clamp(VerticalOffset, 0, Math.Max(0, extent - height));
        bool changed = (ViewportWidth, ViewportHeight, VerticalOffset, ExtentHeight) != (width, height, y, extent);
        (ViewportWidth, ViewportHeight, VerticalOffset, ExtentHeight) = (width, height, y, extent);
        _width = width / columns;
        _columns = columns;
        if (changed) ScrollOwner?.InvalidateScrollInfo();

        _first = Math.Max(0, (int)(y / TileHeight) - 1) * columns;
        int end = Math.Min(count, ((int)Math.Ceiling((y + height) / TileHeight) + 1) * columns);
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        for (int i = children.Count - 1; i >= 0; --i)
        {
            var pos = new GeneratorPosition(i, 0);
            int index = generator.IndexFromGeneratorPosition(pos);
            if (index >= _first && index < end) continue;
            generator.Remove(pos, 1);
            RemoveInternalChildRange(i, 1);
        }
        if (_first < end)
        {
            var start = generator.GeneratorPositionFromIndex(_first);
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
                for (int index = _first; index < end; ++index)
                {
                    if (generator.GenerateNext(out bool fresh) is not UIElement child) break;
                    if (fresh)
                    {
                        InsertInternalChild(index - _first, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(_width, TileHeight));
                }
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int index = _first + i;
            InternalChildren[i].Arrange(new Rect(index % _columns * _width,
                index / _columns * TileHeight - VerticalOffset, _width, TileHeight));
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (args.Action == NotifyCollectionChangedAction.Reset) SetVerticalOffset(0);
        if (args.ItemUICount > 0 && args.Action is NotifyCollectionChangedAction.Remove or
            NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move)
            RemoveInternalChildRange(args.Action == NotifyCollectionChangedAction.Move ?
                args.OldPosition.Index : args.Position.Index, args.ItemUICount);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        double top = index / _columns * TileHeight;
        if (top < VerticalOffset) SetVerticalOffset(top);
        else if (top + TileHeight > VerticalOffset + ViewportHeight)
            SetVerticalOffset(Math.Min(top, top + TileHeight - ViewportHeight));
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (!IsAncestorOf(visual) || rectangle.IsEmpty) return Rect.Empty;
        var rect = visual.TransformToAncestor(this).TransformBounds(rectangle);
        var old = VerticalOffset;
        if (rect.Top < 0) SetVerticalOffset(old + rect.Top);
        else if (rect.Bottom > ViewportHeight) SetVerticalOffset(old + rect.Bottom - ViewportHeight);
        rect.Offset(0, old - VerticalOffset);
        return Rect.Intersect(rect, new Rect(0, 0, ViewportWidth, ViewportHeight));
    }

    public void SetVerticalOffset(double offset)
    {
        double y = Math.Clamp(double.IsNaN(offset) ? 0 : offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));
        if (VerticalOffset == y) return;
        VerticalOffset = y;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }
    public void LineUp() => SetVerticalOffset(VerticalOffset - 40);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 40);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - TileHeight);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + TileHeight);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void SetHorizontalOffset(double offset) { }
    public void LineLeft() { }
    public void LineRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void PageLeft() { }
    public void PageRight() { }
}
