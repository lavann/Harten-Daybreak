using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static class JumpListChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        const string model = "Example.Editor";
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("id:" + model.ToUpperInvariant())));
        expect(JumpLists.Matches(key, model) && JumpLists.Matches(key, model.ToUpperInvariant()) &&
            !JumpLists.Matches(key, model + ".Other") && !JumpLists.Matches(key, null),
            "automatic destinations require an exact application identity");
        expect(JumpLists.Read(key, model, null, new CancellationToken(true)).Result.Items.Count == 0,
            "a closed jump list never starts a shell lookup");

        var area = new WorkspaceBounds(0, 0, 640, 480);
        var row = new LiveWindow(100, 30, "Example", new(key, "Editor", "session", "", "screen", area, area, "Normal"))
            { ProcessStarted = 35 };
        expect(JumpLists.SameWindow(row, row with { Title = "New title" }) &&
            !JumpLists.SameWindow(row, row with { ProcessStarted = 45 }) &&
            !JumpLists.SameWindow(row, row with { Info = row.Info with { SessionKey = "reused" } }) &&
            !JumpLists.SameWindow(row, row with { Info = row.Info with { AppKey = "other" } }),
            "a menu row never switches to a different session or a reused window handle");

        var root = Directory.CreateDirectory(Path.Combine(folder, "jump-" + Guid.NewGuid().ToString("N"))).FullName;
        var files = new List<string>();
        string Create(string name)
        {
            string path = Path.Combine(root, name);
            File.WriteAllText(path, "Example");
            files.Add(path);
            return path;
        }
        try
        {
            var items = new List<FileItem>();
            foreach (var bad in new[] { "run.exe", "run.bat", "link.lnk", "hidden.url", "code.ps1", "report\u202e.txt" })
                JumpLists.Add(items, Create(bad));
            foreach (var bad in new[] { "https://example.test", @"\\server\dir\foo.txt", @"C:\TEMP\..\foo.txt",
                @"C:\example.txt:other.txt", "file.txt", Path.Combine(root, "missing.txt") })
                JumpLists.Add(items, bad);
            expect(items.Count == 0, "recent items exclude untrusted launchers, links, deceptive names and remote or missing files");
            string text = Create("Example.txt");
            JumpLists.Add(items, text);
            JumpLists.Add(items, text.ToUpperInvariant());
            JumpLists.Add(items, root);
            expect(items is [{ IsFolder: false }, { IsFolder: true }] && items.All(FileBrowser.IsCurrent),
                "Windows order is retained for distinct local documents and directories");
            string replacement = Create("Replacement.txt");
            File.Move(replacement, text, overwrite: true);
            expect(!FileBrowser.IsCurrent(items[0]), "a replacement at the original path invalidates a recent item");
            for (int n = 0; n <= JumpLists.Limit; n++) JumpLists.Add(items, Create($"Example {n}.txt"));
            expect(items.Count == JumpLists.Limit && items[2].Name == "Example 0.txt", "the document list is bounded");
        }
        finally
        {
            foreach (string file in files) File.Delete(file);
            Directory.Delete(root);
        }
    }
}
