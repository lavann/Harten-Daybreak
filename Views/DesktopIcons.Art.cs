using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Shape = System.Windows.Shapes.Path;

namespace Daybreak;

internal sealed partial class DesktopIcons
{
    // Draw by kind. Displaying a shortcut never asks a shell extension to
    // inspect its contents or retrieve a target's icon over the network.
    private Button Tile(FileItem? item, string name, string tip)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(Picture(item));
        var label = new TextBlock
        {
            Text = name, FontFamily = new FontFamily("Segoe UI"), FontSize = 12, LineHeight = 16,
            MaxHeight = 32, MaxWidth = PitchX - 16, Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        stack.Children.Add(new Border
        {
            Child = label, Background = Shade(0xAE101D26), Padding = new Thickness(5, 1, 5, 2),
            CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 3, 0, 0)
        });
        var tile = new Button
        {
            Content = stack, Tag = item, ToolTip = tip, Width = PitchX - 2, Height = PitchY - 2,
            Style = (Style)FindResource("Flat"), Padding = new Thickness(0, 4, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(tile, name);
        AutomationProperties.SetHelpText(tile, tip + (item == null ? "" : "\nDrag or press Ctrl+Arrow to rearrange."));
        return tile;
    }

    private static SolidColorBrush Shade(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    private static FrameworkElement Picture(FileItem? item)
    {
        var drawing = new Grid { Width = 46, Height = 44 };
        void Shape(string path, uint colour)
        {
            var data = Geometry.Parse(path);
            data.Freeze();
            drawing.Children.Add(new Shape { Data = data, Fill = Shade(colour) });
        }
        if (item?.IsFolder != false)
        {
            Shape("M2,10 Q2,6 6,6 H18 L23,11 H40 Q44,11 44,15 V35 Q44,39 40,39 H6 Q2,39 2,35 Z", 0xFFC47B20);
            Shape("M6,14 H40 V21 H6 Z", 0xFFFFF4D3);
            Shape("M2,18 H44 V34 Q44,38 40,38 H6 Q2,38 2,34 Z", 0xFFFFC455);
            Shape("M2,18 H44 V20 H2 Z", 0xFFFFDE8E);
        }
        else
        {
            Shape("M8,6 Q8,2 12,2 H28 L39,13 V38 Q39,42 35,42 H12 Q8,42 8,38 Z", 0xFFBCD6E3);
            Shape("M8,6 Q8,2 12,2 H28 V10 Q28,13 31,13 H39 V36 Q39,40 35,40 H12 Q8,40 8,36 Z", 0xFFF4FAFF);
            string ext = Path.GetExtension(item.Name).ToUpperInvariant();
            if (ext == ".LNK")
            {
                Shape("M13,26 L24,15 H20 V12 H30 V22 H27 V17 L16,28 Z", 0xFF007C83);
                Shape("M13,31 H33 V34 H13 Z", 0xFF7BBFC2);
            }
            else if (ext is ".JPG" or ".JPEG" or ".PNG" or ".WEBP" or ".BMP" or ".GIF")
            {
                Shape("M11,33 L19,20 L24,27 L29,21 L36,33 Z", 0xFF287F99);
                Shape("M11,33 L19,25 L28,33 Z", 0xFF36B899);
                Shape("M16,16 A3,3 0 1 1 16,10 A3,3 0 1 1 16,16 Z", 0xFFF4AE42);
            }
            else
            {
                Shape("M13,14 H24 V16 H13 Z M13,19 H33 V21 H13 Z", 0xFF92ADBC);
                var tint = ext switch
                {
                    ".PDF" or ".PPTX" => 0xFFC9423F,
                    ".XLSX" or ".CSV" => 0xFF167651,
                    ".DOCX" or ".RTF" => 0xFF2258BD,
                    ".ZIP" or ".RAR" or ".7Z" => 0xFF754AA2,
                    _ => 0xFF35647D
                };
                string code = ext.Length is > 1 and <= 5 && ext[1..].All(char.IsAsciiLetterOrDigit)
                    ? ext[1..] : "FILE";
                drawing.Children.Add(new Border
                {
                    Background = Shade(tint), CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(4, 1, 4, 2),
                    Child = new TextBlock { Text = code, Foreground = Brushes.White, FontSize = 9.5, FontWeight = FontWeights.Bold }
                });
            }
        }
        return drawing;
    }
}
