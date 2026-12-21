using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Daybreak;

internal static class Wallpaper
{
    private const string StateFile = "wallpaper-restore.json";
    private sealed record Backup(string Monitor, string Original, string Applied);

    // This is just the presence of an undo record. Restore rechecks the live desktop.
    internal static bool CanRestore(string stateFolder) =>
        !string.IsNullOrWhiteSpace(stateFolder) && File.Exists(Path.Combine(stateFolder, StateFile));

    internal static string? Apply(string stateFolder, string absolutePngPath)
    {
        if (string.IsNullOrWhiteSpace(absolutePngPath)) return "The Daybreak picture is missing.";
        return Change(stateFolder, absolutePngPath);
    }

    internal static string? Restore(string stateFolder) => Change(stateFolder, null);

    private static string? Change(string folder, string? picture)
    {
        try
        {
            if (!Path.IsPathFullyQualified(folder)) return "The settings folder is unavailable.";
            if (picture != null && (!LocalPicture(picture) || !File.Exists(picture)))
                return "The Daybreak picture is unavailable.";

            var desktop = (IDesktopWallpaper)new DesktopWallpaper();
            try
            {
                return Update(desktop, folder, picture);
            }
            finally
            {
                Marshal.ReleaseComObject(desktop);
            }
        }
        catch (JsonException) { return "The wallpaper restore record is unreadable."; }
        catch (IOException) { return "Check access to the wallpaper restore file and try again."; }
        catch (UnauthorizedAccessException) { return "Windows denied access to the wallpaper or restore file."; }
        catch (Exception) { return "Windows could not complete the wallpaper change."; }
    }

    private static string? Update(IDesktopWallpaper desktop, string folder, string? picture)
    {
        // DSS_SLIDESHOW and DSS_DISABLED_BY_REMOTE_SESSION can both indicate a
        // temporarily suspended slideshow. DWPOS_SPAN is shared across displays.
        if (desktop.GetStatus(out uint state) != 0 || (state & 6) != 0 ||
            desktop.GetPosition(out uint position) != 0 || position == 5)
            return "Choose a static, non-spanning picture in Windows Background settings first.";

        var monitor = PrimaryMonitor(desktop);
        if (monitor == null || desktop.GetWallpaper(monitor, out string current) != 0)
            return "Windows could not identify the main display and its wallpaper.";
        if (!LocalPicture(current))
            return "Choose a local picture as your Windows background first.";

        string file = Path.Combine(folder, StateFile);
        Backup? saved = null;
        if (File.Exists(file))
        {
            saved = JsonSerializer.Deserialize<Backup>(File.ReadAllText(file));
            if (saved == null || !LocalPicture(saved.Original) || !LocalPicture(saved.Applied))
                return "The wallpaper restore record is invalid.";
            if (!Same(monitor, saved.Monitor)) return "The original display is no longer the main display.";
        }

        if (picture == null)
        {
            if (saved == null) return "There is no wallpaper to restore.";
            if (!Same(current, saved.Original))
            {
                if (!Same(current, saved.Applied)) return "Your wallpaper changed. Daybreak left it alone.";
                if (!File.Exists(saved.Original)) return "The previous picture is missing. Choose it in Windows settings.";
                if (desktop.SetWallpaper(monitor, saved.Original) != 0 ||
                    desktop.GetWallpaper(monitor, out string restored) != 0 || !Same(restored, saved.Original))
                    return "Windows could not confirm the restore. The restore record was kept.";
            }
            File.Delete(file);
            return null;
        }

        if (Same(current, picture)) return null;
        if (!File.Exists(current)) return "The current picture is missing, so it could not be restored later.";
        if (saved == null)
        {
            // Persist the original before changing Windows. Move without overwriting,
            // so even a second instance cannot replace an existing undo record.
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, new Backup(monitor, current, picture));
                stream.Flush(flushToDisk: true);
            }
            try { File.Move(temp, file); }
            finally { File.Delete(temp); }
        }
        else if (!Same(current, saved.Original) || !Same(picture, saved.Applied))
            return "An earlier wallpaper restore record exists. Daybreak left it in place.";

        if (desktop.SetWallpaper(monitor, picture) != 0 ||
            desktop.GetWallpaper(monitor, out string applied) != 0 || !Same(applied, picture))
            return "Windows could not confirm the change. The restore record was kept.";
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool LocalPicture(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        path[1] == ':' && !path.Contains(@"\Spotlight\", StringComparison.OrdinalIgnoreCase) &&
        !path.Contains(@"\MicrosoftWindows.Client.CBS_", StringComparison.OrdinalIgnoreCase) &&
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".jfif";

    private static string? PrimaryMonitor(IDesktopWallpaper desktop)
    {
        if (desktop.GetMonitorDevicePathCount(out uint count) != 0) return null;
        string? primary = null;
        for (uint i = 0; i < count; i++)
        {
            if (desktop.GetMonitorDevicePathAt(i, out string id) != 0 || string.IsNullOrEmpty(id)) return null;
            int result = desktop.GetMonitorRECT(id, out Rect bounds);
            if (result == 1) continue; // S_FALSE indicates a detached monitor.
            if (result != 0) return null;
            if (bounds.Left != 0 || bounds.Top != 0 || bounds.Right <= 0 || bounds.Bottom <= 0) continue;
            if (primary != null) return null; // Ambiguous mirrored displays.
            primary = id;
        }
        return primary;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaper { }

    // ShObjIdl_core.h vtable order through GetStatus. Preserve S_FALSE for detached displays.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string id, out Rect bounds);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(uint position);
        [PreserveSig] int GetPosition(out uint position);
        [PreserveSig] int SetSlideshow(nint items);
        [PreserveSig] int GetSlideshow(out nint items);
        [PreserveSig] int SetSlideshowOptions(uint options, uint tick);
        [PreserveSig] int GetSlideshowOptions(out uint options, out uint tick);
        [PreserveSig] int AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string id, uint direction);
        [PreserveSig] int GetStatus(out uint state);
    }
}
