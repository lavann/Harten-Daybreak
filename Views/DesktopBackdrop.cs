using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal static class DesktopBackdrop
{
    private static readonly Lazy<Brush> Sunrise = new(() =>
    {
        var brush = new ImageBrush(new BitmapImage(new Uri("pack://application:,,,/Assets/Daybreak.png")))
            { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    });

    internal static Brush BuiltIn(string source)
    {
        if (source == "Sunrise") return Sunrise.Value;
        var colours = source switch
        {
            "Forest" => ("#335647", "#183F3B", "#0C1E1E"),
            "Ocean" => ("#1B7785", "#194062", "#07152B"),
            _ => ("#433568", "#A04F64", "#302138")
        };
        static Color Read(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        var brush = new LinearGradientBrush(Read(colours.Item1), Read(colours.Item3), 57);
        brush.GradientStops.Add(new(Read(colours.Item2), .58));
        brush.Freeze();
        return brush;
    }

    // Decode a bounded local file through Files' existing handle checks.
    // Never pass an arbitrary URI to WPF or fetch a remote image on sign-in.
    internal static async Task<Brush?> Picture(string source, int size = 3840)
    {
        if (DesktopPicture.BuiltIn(source)) return BuiltIn(source);
        if (!DesktopPicture.LocalImage(source)) return null;
        using var job = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var item = await Task.Run(() =>
            {
                string path = FileBrowser.Normalize(source);
                return FileBrowser.Local(new DriveInfo(path[..3]).DriveType) && !FileShares.IsMapped(path)
                    ? FileOperations.Pick(path) : null;
            }, job.Token).WaitAsync(job.Token);
            if (item == null) return null;
            var image = await FileThumbnail.Load(item, size, job.Token).WaitAsync(job.Token);
            if (image == null) return null;
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }
        catch (Exception ex) when (FilesWindow.Expected(ex) || ex is OperationCanceledException or FormatException)
        { return null; }
    }

    private static readonly DependencyProperty RequestedProperty =
        DependencyProperty.RegisterAttached("Requested", typeof(string), typeof(DesktopBackdrop));
    internal static async void Paint(Panel panel, string source)
    {
        panel.SetValue(RequestedProperty, source);
        panel.Background = BuiltIn("Sunrise");
        var picture = await Picture(source);
        if (picture != null && (string)panel.GetValue(RequestedProperty) == source)
            panel.Background = picture;
    }

    internal static ContextMenu Menu(FrameworkElement owner, Action personalise, Action gallery, Action? showIcons = null)
    {
        var styles = new ResourceDictionary { Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
        var menu = new ContextMenu { Style = (Style)styles["JumpMenu"] };
        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text, Style = (Style)styles["JumpCommand"] };
            item.Click += (_, _) => owner.Dispatcher.InvokeAsync(action);
            menu.Items.Add(item);
        }
        if (showIcons != null) Add("Show desktop icons", showIcons);
        Add("Personalise desktop…", personalise);
        Add("Widget gallery…", gallery);
        return menu;
    }
}
