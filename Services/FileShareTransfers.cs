using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    // Explicit copies only. A server/share cannot promise recoverable
    // deletion, so moving and overwriting are deliberately unavailable.
    internal static string[] Copy(IReadOnlyList<FileItem> items, string destination, CancellationToken token,
        IProgress<string>? progress)
    {
        token.ThrowIfCancellationRequested();
        if (items.Count is 0 or > FileBrowser.Limit) throw new ArgumentException("Choose the items to copy.");
        string folder = Normalize(destination);
        using var destinationLock = Pin(folder, token);
        var plan = new List<(FileItem Row, string Target)>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new string[items.Count];
        int chars = 0;

        string Plan(FileItem item, string parent, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 32 || plan.Count >= FileBrowser.Limit ||
                (chars += parent.Length + item.Path.Length + item.Name.Length) > MaxPathChars)
                throw new IOException("The selection is too large or too deep. Copy fewer folders at a time.");
            if (item.FileId == Guid.Empty || item.Name.Length == 0 || Normalize(item.Path) != item.Path ||
                Path.GetDirectoryName(item.Path) == null || Path.GetFileName(item.Path) != item.Name)
                throw new IOException(Changed);
            string target = Normalize(Path.Join(parent, item.Name));
            if (!reserved.Add(target) || target.Equals(item.Path, StringComparison.OrdinalIgnoreCase) ||
                (item.IsFolder && target.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose distinct names and a destination outside the source folder.");
            if (depth == 0 && (File.Exists(target) || Directory.Exists(target)))
                throw new IOException("That name already exists in the destination.");
            if (item.IsFolder)
            {
                // Directory enumeration can lag changes to children. Require
                // the exact object, then use its fresh timestamp for the plan.
                var current = item.OnShare ? Pick(item.Path) : FileOperations.Pick(item.Path);
                if (item with { ModifiedUtc = current.ModifiedUtc } != current) throw new IOException(Changed);
                item = current;
            }
            plan.Add((item, target));
            if (item.IsFolder)
            {
                var children = item.OnShare ? List(item.Path, token) : FileBrowser.Read(item.Path, token);
                if (children.Truncated || children.Skipped != 0)
                    throw new IOException("Folder contains hidden, linked or unavailable items. Copy visible items individually.");
                foreach (var child in children.Items) Plan(child, target, depth + 1);
            }
            return target;
        }

        progress?.Report("Checking the selection…");
        for (int i = 0; i < items.Count; i++) results[i] = Plan(items[i], folder, 0);

        int completed = 0;
        try
        {
            foreach (var (source, target) in plan)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Copying {completed + 1:N0} of {plan.Count:N0}");
                CopyOne(source, target, token);
                completed++;
            }
            return results;
        }
        catch (Exception e) when (completed > 0 && e is IOException or UnauthorizedAccessException or
            OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            throw new IOException($"Copy stopped after {completed:N0} of {plan.Count:N0} items. " +
                "Already copied items remain at the destination. Source items were left in place.", e);
        }
    }

    private static IDisposable Pin(string folder, CancellationToken token)
    {
        if (IsShare(folder))
        {
            var pins = new SharePins();
            try { pins.Add(folder, token); return pins; }
            catch { pins.Dispose(); throw; }
        }
        var local = new FileOperations.DirectoryPins();
        try { local.Add(folder); return local; }
        catch { local.Dispose(); throw; }
    }

    private static void CopyOne(FileItem source, string target, CancellationToken token)
    {
        using var parents = Pin(Path.GetDirectoryName(source.Path)!, token);
        using var destination = Pin(Path.GetDirectoryName(target)!, token);
        using var file = OpenChecked(source.Path, 1, FileShare.Read, out var info);
        if ((source.OnShare ? Inspect(source.Path, info) : FileOperations.Pick(source.Path)) != source)
            throw new IOException(Changed);
        token.ThrowIfCancellationRequested();
        if (source.IsFolder)
        {
            if (!CreateDirectoryW(Native(target), 0)) throw Error();
            return;
        }

        // Windows copies file streams and metadata and cancels only the
        // in-progress new file. No overwrite or follow-link fallback.
        const uint failIfExists = 1, copyLink = 0x800;
        if (CopyFileExW(Native(source.Path), Native(target),
            (_, _, _, _, _, _, _, _, _) => token.IsCancellationRequested ? 1u : 0u, 0, 0, failIfExists | copyLink))
            return;
        var error = Error();
        token.ThrowIfCancellationRequested();
        throw error;
    }

    private delegate uint ProgressCallback(long total, long copied, long stream, long transferred,
        uint number, uint reason, nint source, nint target, nint data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, nint security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CopyFileExW(string source, string target, ProgressCallback callback, nint data,
        nint cancel, uint flags);
}
