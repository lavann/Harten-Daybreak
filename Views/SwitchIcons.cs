using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Read a window's own icon without opening its executable or capturing its
// contents. The native handle is borrowed. Only the frozen bitmap is cached.
internal sealed class SwitchIcons
{
    private readonly Dictionary<string, (string Session, ImageSource? Image)> _icons = new(StringComparer.Ordinal);

    internal ImageSource? Get(LiveWindow window) =>
        _icons.TryGetValue(window.Info.AppKey, out var entry) ? entry.Image : null;

    internal static SwitchIcons Capture(IReadOnlyList<SwitchGroup> groups, SwitchIcons previous)
    {
        var result = new SwitchIcons();
        foreach (var group in groups)
        {
            var window = group.Windows[0];
            if (previous._icons.TryGetValue(group.Key, out var entry) && entry.Session == window.Info.SessionKey)
                result._icons.Add(group.Key, entry);
            else
                result._icons.Add(group.Key, (window.Info.SessionKey, Read(window)));
        }
        return result;
    }

    private static ImageSource? Read(LiveWindow window)
    {
        try
        {
            const uint getIcon = 0x007f, abortIfHung = 2, errorOnExit = 32;
            nint hwnd = window.Handle;
            if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != window.ProcessId) return null;
            // ICON_BIG first, then the window class icon or small icon.
            nint icon = 0;
            if (SendMessageTimeoutW(hwnd, getIcon, 1, 0, abortIfHung | errorOnExit, 25, out var big) != 0)
                icon = big;
            if (icon == 0) icon = ClassIcon(hwnd, -14);
            if (icon == 0 && SendMessageTimeoutW(hwnd, getIcon, 2, 0, abortIfHung | errorOnExit, 25, out var small) != 0)
                icon = small;
            if (icon == 0) icon = ClassIcon(hwnd, -34);
            if (icon == 0 || GetWindowThreadProcessId(hwnd, out pid) == 0 || pid != window.ProcessId) return null;

            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception e) when (e is ArgumentException or Win32Exception or IOException or
            InvalidOperationException or ExternalException or NotSupportedException) { return null; }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    private static nint ClassIcon(nint hwnd, int key) => IntPtr.Size == 8 ? GetClassLongPtrW(hwnd, key) : GetClassLongW(hwnd, key);
    [DllImport("user32.dll")] private static extern int GetClassLongW(nint hwnd, int key);
    [DllImport("user32.dll")] private static extern nint GetClassLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint message,
        nint wParam, nint lParam, uint flags, uint timeout, out nint result);
}
