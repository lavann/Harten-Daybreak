using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal static partial class FileRecycle
{
    private const int Abort = unchecked((int)0x80004004);
    private const uint RecycleFlag = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE

    internal static bool MayRecycle(uint flags) => (flags & RecycleFlag) != 0;

    private static string? Perform(FileItem source, RecycledItem? restore, CancellationToken token)
    {
        // IFileOperation must run on an STA. No COM references leave this thread.
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(Operate(source, restore, token)); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true, Name = "Daybreak Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { return result.Task.GetAwaiter().GetResult(); }
        catch (COMException error)
        {
            token.ThrowIfCancellationRequested();
            throw new IOException(restore == null
                ? "Windows could not recycle this item safely. Daybreak won’t request permanent deletion."
                : "Windows could not restore this item. Check its original location and the Recycle Bin.", error);
        }
    }

    private static string? Operate(FileItem source, RecycledItem? restore, CancellationToken token)
    {
        var operation = (IOperation)new ShellOperation();
        IShellItem? item = null, parent = null;
        try
        {
            var sink = new Progress(source, restore, token);
            // Silent, no connected siblings, no UI on errors, stop on failure.
            const uint common = 0x0004 | 0x2000 | 0x0400 | 0x00100000;
            if (restore == null)
            {
                // Recycle on delete. The progress sink vetoes permanent fallback.
                operation.SetOperationFlags(common | 0x00080000 | 0x0040 | 0x0010);
                item = ShellItem(source.Path);
                operation.DeleteItem(item, sink);
            }
            else
            {
                Verify(restore);
                // An unexpected collision must never overwrite an existing item.
                operation.SetOperationFlags(common | 0x0008);
                item = BinItem(restore);
                parent = ShellItem(Path.GetDirectoryName(restore.Path)!);
                operation.MoveItem(item, parent, restore.Name, sink);
            }
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (!sink.Completed) token.ThrowIfCancellationRequested();
            if (!sink.Completed || aborted)
                throw new IOException(restore == null ? "Recycle Bin unavailable or operation cancelled." :
                    "Restoration did not complete. Check the Recycle Bin.");
            return sink.Created;
        }
        finally
        {
            if (parent != null) Marshal.ReleaseComObject(parent);
            if (item != null) Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(operation);
        }
    }

    private static IShellItem ShellItem(string path)
    {
        SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item);
        return item;
    }

    private static string? NameOf(IShellItem item) =>
        item.GetDisplayName(0x80058000, out string name) >= 0 ? name : null; // SIGDN_FILESYSPATH

    private static string? NameOf(nint pointer)
    {
        if (pointer == 0) return null;
        var item = (IShellItem)Marshal.GetObjectForIUnknown(pointer);
        try { return NameOf(item); }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static IShellItem BinItem(RecycledItem restore)
    {
        // Bind through the Recycle Bin namespace. A plain move of the backing
        // file would leave orphan metadata and a stale Explorer entry behind.
        var folder = ShellItem("shell:RecycleBinFolder");
        IEnumShellItems? contents = null;
        try
        {
            folder.BindToHandler(0, new Guid("94f60519-2850-4924-aa5a-d15e84868039"),
                typeof(IEnumShellItems).GUID, out contents);
            while (contents.Next(1, out var item, out uint count) == 0 && count == 1)
            {
                if (string.Equals(NameOf(item), restore.BinPath, StringComparison.OrdinalIgnoreCase)) return item;
                Marshal.ReleaseComObject(item);
            }
        }
        finally
        {
            if (contents != null) Marshal.ReleaseComObject(contents);
            Marshal.ReleaseComObject(folder);
        }
        throw new IOException("Windows could not find this item in the Recycle Bin. Refresh and try again.");
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Progress(FileItem source, RecycledItem? restore, CancellationToken token) : IRecycleProgressSink
    {
        internal bool Completed;
        internal string? Created;
        public int PreDeleteItem(uint flags, nint item)
        {
            try
            {
                return restore == null && MayRecycle(flags) && !token.IsCancellationRequested &&
                    source.Path.Equals(NameOf(item), StringComparison.OrdinalIgnoreCase) &&
                    FileBrowser.IsCurrent(source) ? 0 : Abort;
            }
            catch (Exception) { return Abort; }
        }
        public int PostDeleteItem(uint flags, nint item, int status, nint created)
        {
            if (created == 0 || status < 0) return Abort;
            Completed = true;
            try { Created = NameOf(created); }
            catch (Exception) { /* The physical file identity is checked independently. */ }
            return 0;
        }
        public int PreMoveItem(uint flags, nint item, nint parent, nint name)
        {
            try
            {
                if (restore == null || !source.Path.Equals(NameOf(item), StringComparison.OrdinalIgnoreCase)) return Abort;
                Verify(restore);
                return 0;
            }
            catch (Exception) { return Abort; }
        }
        public int PostMoveItem(uint flags, nint item, nint parent, nint name, int status, nint created)
        {
            Completed = restore != null && status >= 0;
            return Completed ? 0 : Abort;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint f, nint item, nint name) => Abort;
        public int PostRenameItem(uint f, nint item, nint name, int status, nint created) => 0;
        public int PreCopyItem(uint f, nint item, nint parent, nint name) => Abort;
        public int PostCopyItem(uint f, nint item, nint parent, nint name, int status, nint created) => 0;
        public int PreNewItem(uint f, nint parent, nint name) => Abort;
        public int PostNewItem(uint f, nint parent, nint name, nint template, uint attrs, int status, nint created) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class ShellOperation { }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOperation
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint hwnd);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item, nint name, nint sink);
        void RenameItems(nint items, nint name);
        void MoveItem(IShellItem item, IShellItem parent, [MarshalAs(UnmanagedType.LPWStr)] string name, IRecycleProgressSink sink);
        void MoveItems(nint items, nint parent);
        void CopyItem(nint item, nint parent, nint name, nint sink);
        void CopyItems(nint items, nint parent);
        void DeleteItem(IShellItem item, IRecycleProgressSink sink);
        void DeleteItems(nint items);
        void NewItem(nint parent, uint attrs, nint name, nint template, nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint ctx, in Guid handler, in Guid iid, out IEnumShellItems result);
        void GetParent(out IShellItem result);
        [PreserveSig] int GetDisplayName(uint flags, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem result, out uint fetched);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint ctx, in Guid iid, out IShellItem result);
}

// COM requires the callback interface to be publicly visible.
[ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IRecycleProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint f, nint item, nint name);
    [PreserveSig] int PostRenameItem(uint f, nint item, nint name, int status, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint parent, nint name);
    [PreserveSig] int PostMoveItem(uint flags, nint item, nint parent, nint name, int status, nint created);
    [PreserveSig] int PreCopyItem(uint f, nint item, nint parent, nint name);
    [PreserveSig] int PostCopyItem(uint f, nint item, nint parent, nint name, int status, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int status, nint created);
    [PreserveSig] int PreNewItem(uint f, nint parent, nint name);
    [PreserveSig] int PostNewItem(uint f, nint parent, nint name, nint template, uint attrs, int status, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint done);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}
