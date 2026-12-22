using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;

namespace Daybreak;

// Use the local Windows typeface. Space the visible outlines so the short
// and long days feel balanced without distorting any individual letter.
internal sealed class DayHeading : FrameworkElement
{
    private static readonly Typeface Typeface = new(new FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.Light, FontStretches.Normal);

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(DayHeading),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Ink
    {
        get => (Brush)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    private Geometry? _word;
    private DayOfWeek _day;
    public DayOfWeek Day
    {
        get => _day;
        set
        {
            _day = value;
            var name = value.ToString().ToUpperInvariant();
            AutomationProperties.SetName(this, value.ToString());
            var letters = new GeometryGroup();
            double x = 0;
            foreach (char c in name)
            {
                var text = new FormattedText(c.ToString(), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, Typeface, 80, Brushes.Black, 1);
                var shape = text.BuildGeometry(new Point());
                shape.Transform = new TranslateTransform(x - shape.Bounds.Left, 0);
                letters.Children.Add(shape);
                x = shape.Bounds.Right + 32;
            }
            letters.Freeze();
            _word = letters;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_word == null) return;
        var bounds = _word.Bounds;
        var s = Math.Min(ActualWidth / bounds.Width, ActualHeight / bounds.Height);
        dc.PushTransform(new MatrixTransform(s, 0, 0, s,
            (ActualWidth - bounds.Width * s) / 2 - bounds.X * s,
            (ActualHeight - bounds.Height * s) / 2 - bounds.Y * s));
        // Keep the space between letters draggable in a layered desktop window.
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), null, bounds);
        dc.DrawGeometry(Ink, null, _word);
        dc.Pop();
    }
}
