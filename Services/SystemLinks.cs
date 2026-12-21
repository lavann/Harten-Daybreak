using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal static class SystemLinks
{
    private static string Target(string key) => key switch
    {
        "explorer" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        "notepad" or "calc" or "taskmgr" => Path.Combine(Environment.SystemDirectory, key + ".exe"),
        "network" => "ms-settings:network-status",
        "sound" => "ms-settings:sound",
        "date" => "ms-settings:dateandtime",
        "background" => "ms-settings:personalization-background",
        "taskbar" => "ms-settings:taskbar",
        "credit" => "https://open-meteo.com/",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    internal static ImageSource Icon(string key)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(Target(key));
            if (icon != null)
                return Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception e) when (e is ArgumentException or IOException or Win32Exception or UnauthorizedAccessException) { }
        return new BitmapImage(new Uri("pack://application:,,,/Assets/Daybreak.ico"));
    }

    internal static void Open(string key)
    {
        try
        {
            var target = Target(key);
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = !Path.IsPathFullyQualified(target) });
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            MessageBox.Show("Windows could not open this item.", "Harten Daybreak");
        }
    }
}
