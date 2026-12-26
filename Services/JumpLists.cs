using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record JumpDestinations(string Title, IReadOnlyList<FileItem> Items)
{
    internal static readonly JumpDestinations Empty = new("Recent", []);
}

// Only automatic Windows lists are public. Never parse Jump List cache files,
// follow .lnk destinations, replay app tasks or read browser history.
internal static class JumpLists
{
    internal const int Limit = 6;
    private const int ScanLimit = 20;
    private static int _reading;

    internal static bool SameWindow(LiveWindow target, LiveWindow current) =>
        current.Handle == target.Handle && current.ProcessId == target.ProcessId &&
        current.ProcessStarted == target.ProcessStarted && current.Info.AppKey == target.Info.AppKey &&
        current.Info.SessionKey == target.Info.SessionKey;

    internal static bool Matches(string key, string? model) => model is { Length: > 0 and <= 128 } &&
        !model.Any(char.IsControl) && !string.IsNullOrWhiteSpace(model) &&
        key == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("id:" + model.ToUpperInvariant())));

    internal static Task<JumpDestinations> Read(string key, string? model, byte[]? pidl, CancellationToken token)
    {
        if (token.IsCancellationRequested || (model == null && pidl == null) ||
            Interlocked.CompareExchange(ref _reading, 1, 0) != 0) return Task.FromResult(JumpDestinations.Empty);
        // A slow shell extension must not block the taskbar or allow an
        // unbounded number of apartment threads on repeated menu opens.
        var result = new TaskCompletionSource<JumpDestinations>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            var rows = JumpDestinations.Empty;
            try
            {
                if (token.IsCancellationRequested || CoInitializeEx(0, 2) < 0) return;
                try
                {
                    if (model == null && pidl != null &&
                        SHGetNameFromIDList(pidl, 0x80018001 /* SIGDN_PARENTRELATIVEPARSING */, out string parsed) == 0)
                        model = parsed;
                    if (!token.IsCancellationRequested && Matches(key, model)) rows = Query(model!, token);
                }
                finally { CoUninitialize(); }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { /* No usable Windows list. */ }
            finally
            {
                Interlocked.Exchange(ref _reading, 0);
                result.TrySetResult(rows);
            }
        }) { Name = "Daybreak jump list", IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    private static JumpDestinations Query(string model, CancellationToken token)
    {
        var source = (IDocumentLists)new ApplicationDocumentLists();
        try
        {
            if (source.SetAppID(model) != 0) return JumpDestinations.Empty;
            for (uint list = 0; list < 2; list++)
            {
                if (token.IsCancellationRequested || source.GetList(list, ScanLimit, typeof(IObjectArray).GUID,
                        out var array) != 0 || array == null) continue;
                try
                {
                    if (array.GetCount(out uint count) != 0) continue;
                    var rows = new List<FileItem>();
                    for (uint i = 0; i < Math.Min(ScanLimit, count) && rows.Count < Limit; i++)
                    {
                        if (token.IsCancellationRequested) return JumpDestinations.Empty;
                        if (array.GetAt(i, typeof(IShellItem).GUID, out var item) != 0 || item == null) continue;
                        try
                        {
                            if (item.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out string path) == 0)
                                Add(rows, path);
                        }
                        finally { Marshal.ReleaseComObject(item); }
                    }
                    if (rows.Count != 0) return new(list == 0 ? "Recent" : "Frequent", rows);
                }
                finally { Marshal.ReleaseComObject(array); }
            }
            return JumpDestinations.Empty;
        }
        finally { Marshal.ReleaseComObject(source); }
    }

    internal static void Add(List<FileItem> rows, string path)
    {
        if (rows.Count >= Limit || rows.Any(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        if (FileInventory.JumpTarget(path) is { } row) rows.Add(row);
    }

    [ComImport, Guid("86BEC222-30F2-47E0-9F25-60D11CD75C28")]
    private class ApplicationDocumentLists { }

    [ComImport, Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDocumentLists
    {
        [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string model);
        [PreserveSig] int GetList(uint list, uint requested, in Guid iid, out IObjectArray array);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, in Guid iid, out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid iid, out nint items);
        [PreserveSig] int GetParent(out IShellItem item);
        [PreserveSig] int GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll", ExactSpelling = true)] private static extern int SHGetNameFromIDList(
        [In] byte[] pidl, uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
}

internal static partial class FileInventory
{
    // Validate one local item using the same identity and extension rules
    // as Daybreak Files. Recheck this identity on the user's click.
    internal static FileItem? JumpTarget(string path)
    {
        try
        {
            if (Normalise(path) is not { } full || !full.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                full.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
                Path.GetDirectoryName(full) is not { } folder || !WorkspaceTarget.AvailableFolder(folder)) return null;
            var attr = File.GetAttributes(full);
            bool directory = attr.HasFlag(FileAttributes.Directory);
            if (ExcludedAttributes(attr) || (!directory && !FileResults.CanOpen(new(folder, full, default, 0)))) return null;
            using var handle = Open(full, directory);
            if (!Identify(handle, full, new char[full.Length + 5], out var identity, out var basic) ||
                basic.Attributes.HasFlag(FileAttributes.Directory) != directory ||
                !ReadStandard(handle, 1, out var info, Marshal.SizeOf<StandardInfo>()) || info.DeletePending != 0 ||
                (!directory && info.Links != 1)) return null;
            return new(full, Path.GetFileName(full), directory, info.Size, DateTime.FromFileTimeUtc(basic.Modified))
                { Volume = identity.Volume, FileId = identity.Id };
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }
}
