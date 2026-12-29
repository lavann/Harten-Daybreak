using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal static class ShellIcon
{
    private static BitmapSource Copy(nint handle)
    {
        var result = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        result.Freeze();
        return result;
    }

    internal static BitmapSource? Program(string path)
    {
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        return icon == null ? null : Copy(icon.Handle);
    }

    internal static BitmapSource? Item(byte[] id)
    {
        var data = GCHandle.Alloc(id, GCHandleType.Pinned);
        try
        {
            // SHGFI_PIDL | SHGFI_ICON. The caller owns the returned icon.
            if (SHGetFileInfoW(data.AddrOfPinnedObject(), 0, out var info,
                (uint)Marshal.SizeOf<FileInfoNative>(), 0x108) == 0 || info.Icon == 0) return null;
            try { return Copy(info.Icon); }
            finally { DestroyIcon(info.Icon); }
        }
        finally { data.Free(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoNative
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint SHGetFileInfoW(nint item, uint attributes, out FileInfoNative info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
