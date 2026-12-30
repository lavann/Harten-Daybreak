using System;
using System.IO;
using System.Security.Cryptography;

namespace Daybreak;

// The installed EXE remains portable. Keep the verified file open until
// CreateProcess has mapped it. Never execute a pre-existing unverified copy.
internal static class TaskbarGuardNative
{
    internal const string Resource = "Daybreak.Guard.exe";
    internal static FileStream? Open(string desktop, string folder)
    {
        string name = Path.GetFileName(desktop);
        if (!Environment.Is64BitProcess || !(name.Equals("Harten.Daybreak.exe", StringComparison.OrdinalIgnoreCase) ||
            (name.StartsWith("Harten.Daybreak-v", StringComparison.OrdinalIgnoreCase) &&
             name.EndsWith("-win-x64.exe", StringComparison.OrdinalIgnoreCase)))) return null;
        using var bytes = typeof(TaskbarGuardNative).Assembly.GetManifestResourceStream(Resource);
        if (bytes == null || bytes.Length is <4096 or >1048576) return null;
        return OpenVerified(folder, bytes);
    }

    internal static FileStream? OpenVerified(string folder, Stream bytes)
    {
        if (!WorkspaceTarget.AvailableFolder(folder)) return null;
        byte[] hash = SHA256.HashData(bytes);
        string cache = Path.Combine(folder, "native");
        Directory.CreateDirectory(cache);
        if (!WorkspaceTarget.AvailableFolder(cache)) return null;
        string directory = Path.Combine(cache, Convert.ToHexString(hash));
        Directory.CreateDirectory(directory);
        if (!WorkspaceTarget.AvailableFolder(directory)) return null;
        string path = Path.Combine(directory, Resource);
        if (!File.Exists(path))
        {
            string stage = Path.Combine(directory, Path.GetRandomFileName());
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                bytes.Position = 0;
                bytes.CopyTo(output);
            }
            try { File.Move(stage, path); }
            catch (IOException) when (File.Exists(path)) { File.Delete(stage); }
        }
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (held.Length == bytes.Length && SHA256.HashData(held).AsSpan().SequenceEqual(hash)) return held;
        }
        catch { held.Dispose(); throw; }
        held.Dispose();
        return null;
    }
}
