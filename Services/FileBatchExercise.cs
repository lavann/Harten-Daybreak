using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal sealed partial class FileBatch
{
    // Hosted VM only. Never exercise Shell deletion against a personal bin.
    internal static void ExerciseRecycle(string folder)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" ||
            FileBrowser.Normalize(folder) != folder || !WorkspaceTarget.AvailableFolder(folder) ||
            Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException("Use an empty scratch folder on a disposable hosted Windows VM.");
        string path = Path.Join(folder, $"daybreak-{Guid.NewGuid():N}.txt");
        const string text = "Fictional Daybreak recovery check.";
        using (var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write))) output.Write(text);
        var original = Pick(path);
        bool Verified() => File.Exists(path) && Pick(path).FileId == original.FileId && File.ReadAllText(path) == text;
        var batch = new FileBatch();
        string step = "send to bin";
        try
        {
            batch.Delete([original]);
            step = "check recycled";
            if (File.Exists(path) || !batch.CanUndo) throw new InvalidOperationException();
            step = "undo recycle";
            batch.Undo();
            if (!Verified() || !batch.CanRedo) throw new InvalidOperationException();
            step = "redo recycle";
            batch.Redo();
            if (File.Exists(path)) throw new InvalidOperationException();
            step = "find recycled";
            var row = FileRecycle.List().Single(item => item.Path == path && item.Stored.FileId == original.FileId);
            step = "restore selection";
            batch.Restore([row]);
            if (!Verified()) throw new InvalidOperationException();
            // Remove this one verified fixture so the owner can remove its empty folder.
            File.Delete(path);
            step = "recycle and restore a nonempty folder";
            string tree = batch.CreateFolder(folder, "Sample project").Single();
            string child = Path.Join(tree, "Details.txt");
            using (var output = new StreamWriter(new FileStream(child, FileMode.CreateNew, FileAccess.Write))) output.Write(text);
            var savedChild = Pick(child);
            batch.Delete([Pick(tree)]);
            if (Directory.Exists(tree)) throw new InvalidOperationException();
            batch.Undo();
            if (Pick(child).FileId != savedChild.FileId || File.ReadAllText(child) != text)
                throw new InvalidOperationException();
            File.Delete(child);
            Directory.Delete(tree);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"Recycle Bin test failed at {step}: {e.Message} (0x{e.InnerException?.HResult:X}).", e);
        }
    }
}
