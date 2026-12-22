using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal static class CodexLink
{
    internal static bool Open(string id)
    {
        string? url = AgentEntry.ConversationUrl(id);
        if (url == null)
        {
            MessageBox.Show("This entry has no valid local Codex conversation ID.", "Agent Pulse");
            return false;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (MessageBox.Show("Windows couldn’t open Codex. Check that the desktop app is installed and handles codex links.\n\nCopy the conversation link instead?",
                "Agent Pulse", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            {
                try { Clipboard.SetText(url); }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    MessageBox.Show("The clipboard is busy. Please try again.", "Agent Pulse");
                }
            }
            return false;
        }
    }
}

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
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = key == "taskmgr" || !Path.IsPathFullyQualified(target) });
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            MessageBox.Show("Windows could not open this item.", "Harten Daybreak");
        }
    }
}
