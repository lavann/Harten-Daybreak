using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Daybreak;

internal static class FilesSessionChecks
{
    internal static void Run(string folder, Action<bool,string> expect)
    {
        var first = new FilesPane(@"C:\");
        var second = new FilesPane(@"D:\", "Modified", true);
        var pair = new FilesTab(first,second,true);
        var sample = new FilesSession([new(second), pair], 1, true);
        expect(sample.Valid && sample.StartFolder == second.Folder, "local roots can be saved offline");
        expect(FilesSession.WithinBudget(100000,1024) && !FilesSession.WithinBudget(100001,1024) &&
            !FilesSession.WithinBudget(100,32*1024*1024), "bound metadata across all restored tabs");
        expect(!new FilesPane(null!).Valid && !new FilesPane(@"C:\",null!).Valid,
            "reject missing pane values even when loaded from JSON");
        expect(FilesTab.Available(null,second,true) == new FilesTab(second) &&
            FilesTab.Available(first,null,true) == new FilesTab(first) && FilesTab.Available(null,null,false) == null,
            "preserve surviving local panes without retaining a share");
        var json = JsonSerializer.Serialize(sample);
        var restored = JsonSerializer.Deserialize<FilesSession>(json)!;
        expect(restored.Valid && sample.Tabs.SequenceEqual(restored.Tabs) && restored.ActiveTab == 1 &&
            restored.LargeThumbnails && !json.Contains("StartFolder"), "restore selected split tab and display preferences");
        foreach (var bad in new[] { "", "relative", "C:local", @"..\parent", @"C:\..\root", @"\\host\folder", "//a/b",
            @"\\?\C:\photo", @"C:\File:stream", @"C:\NUL", @"C:\Other\.", @"C:\Temp\ ", @"C:\Folder\demo" + '\0' })
            expect(!new FilesPane(bad).Valid, "refuse unsafe saved paths");
        expect(!new FilesSession([]).Valid && !new FilesSession(null!).Valid &&
            !new FilesSession([null!]).Valid && !new FilesSession([new(null!)]).Valid &&
            !new FilesSession([new(first, null, true)]).Valid &&
            !new FilesSession([new(first, new FilesPane(@"D:\","Title"))]).Valid,
            "reject incomplete or invalid tab records");
        expect(!(sample with { ActiveTab = -1 }).Valid && !(sample with { ActiveTab = sample.Tabs.Length }).Valid &&
            new FilesSession(Enumerable.Repeat(pair,16).ToArray()).Valid &&
            !new FilesSession(Enumerable.Repeat(pair,17).ToArray()).Valid, "bounded tab count and active index");
        string root = Directory.CreateDirectory(Path.Combine(folder,"View fixture")).FullName;
        string missing = Path.Join(root,"Unavailable");
        string one = Path.Join(root,"1.txt"), two = Path.Join(root,"2.txt");
        try
        {
            File.WriteAllText(one,"One");
            File.WriteAllText(two,"A larger sample");
            var home = new FilesPane(root,"Size",true);
            var absent = new FilesPane(missing);
            var tabs = new FilesSession([new(absent),new(absent,home,true),new(home,absent,true),new(home,home,true)],3);
            var result = tabs.Prepare(default);
            expect(result.Count == 3 && result[0].Index == 1 && result[0].Left.View == home && !result[0].RightActive &&
                result[0].Right == null && result[1].Right == null && result[2].RightActive,
                "unavailable folders skipped while preserving usable halves and the original tab indices");
            expect(result[0].Left.Items.Select(i=>i.Path).SequenceEqual([two,one]) &&
                ReferenceEquals(result[0].Left,result[2].Right),"pre-sort by size and share identical folder readings");
            expect(!Directory.Exists(missing), "never create a missing session folder");
            bool cancelled = false;
            try { tabs.Prepare(new CancellationToken(true)); } catch (OperationCanceledException) { cancelled = true; }
            expect(cancelled, "cancel session folder reads before touching storage");
        }
        finally
        {
            File.Delete(one);
            File.Delete(two);
            Directory.Delete(root);
        }
    }
}
