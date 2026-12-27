using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Daybreak;

internal static class WidgetCatalogueChecks
{
    private const string Sample = """
        {"version":1,"title":"Studio checklist","value":"6 of 8","detail":"Proofs ready for review","percent":75}
        """;

    private static bool Reject(Action test)
    {
        try { test(); return false; }
        catch (Exception ex) when (WidgetCatalogue.Expected(ex)) { return true; }
    }

    internal static void Run(string folder, Action<bool, string> expect)
    {
        var progress = WidgetCard.Parse(Sample);
        var date = WidgetCard.Parse("""{"version":1,"title":"Launch","date":"2028-02-29","detail":"Review the final artwork"}""");
        expect(progress.Percent == 75 && progress.Display(default) == "6 of 8", "import a bounded progress card");
        expect(date.Display(new(2028, 2, 27)) == "2 days left" && date.Display(new(2028, 2, 29)) == "Today" &&
            date.Display(new(2028, 3, 1)) == "Yesterday", "count down by calendar date across leap days");
        foreach (string text in new[] { "[]", "{", "{}", Sample.Replace("75", "101"),
            Sample.Replace("75", "-1"), Sample.Replace("6 of 8", " "), Sample.Replace("6 of 8", @"six\u202E"),
            Sample.Replace("75", "75,\"percent\":14"), Sample.Replace("75", "75,\"command\":\"launch\""),
            Sample.Replace("75", "75,\"date\":\"2031-01-01\""), Sample.Replace("75", "75,\"source\":\"file.json\""),
            Sample.Replace("1,", "2,"), Sample.Replace("6 of 8", new string('a', 25)),
            Sample.Replace("Studio", @"\uD800"), Sample + new string(' ', WidgetCard.Limit) })
            expect(Reject(() => WidgetCard.Parse(text)), "reject malformed, oversized or unrecognised card fields");

        var timer = new FocusCycle();
        timer.Toggle(10);
        timer.Toggle(1010);
        expect(!timer.Running(3000) && timer.Left(3000) == FocusCycle.Duration - 1000, "pause a running focus cycle");
        timer.Toggle(4000);
        expect(timer.Running(4000) && timer.Left(4000 + FocusCycle.Duration) == 0, "delayed focus tick accounts for elapsed time");
        timer.Toggle(FocusCycle.Duration + 6000);
        expect(timer.Running(FocusCycle.Duration + 6000), "restart a finished focus cycle");
        timer.Reset();
        expect(!timer.Running(0) && timer.Left(0) == FocusCycle.Duration, "reset focus cycle");

        string root = Directory.CreateDirectory(Path.Combine(folder, "gallery-" + Guid.NewGuid().ToString("N"))).FullName;
        string file = Path.Combine(root, WidgetCatalogue.FileName);
        string chosen = Path.Combine(root, "preview.json");
        try
        {
            var model = new WidgetCatalogue(root);
            expect(!File.Exists(file) && model.Slots.All(s => !s.Visible), "gallery starts empty with no profile write");
            File.WriteAllText(chosen, Sample, Encoding.UTF8);
            model.Add(WidgetCard.Parse(WidgetCard.ReadLocal(chosen)));
            string key = model.Slots.Last().Key;
            File.WriteAllText(chosen, new string('x', WidgetCard.Limit + 1));
            expect(Reject(() => WidgetCard.ReadLocal(chosen)) && Reject(() => WidgetCard.ReadLocal(@"\\server\share\card.json")),
                "reject oversized files and network paths");
            File.Delete(chosen);
            expect(Reject(() => model.Add(progress)) && model.Slots.Count == 4, "duplicate widgets stay out of the gallery");
            model.SetVisible("focus", true);
            model.Move(key, .25, .8);
            var fresh = new WidgetCatalogue(root);
            expect(fresh.Slots.SequenceEqual(model.Slots) && fresh.Slots.Last().Card == progress &&
                fresh.Slots.Last() is { X: .25, Y: .8 }, "restore widget positions and imported snapshot independently of original");
            expect(Reject(() => model.Move(key, double.NaN, 0)) && Reject(() => model.Move(key, 0, 1.1)),
                "reject invalid coordinates");
            model.ResetPositions();
            expect(model.Slots.All(s => s.X == null && s.Y == null) && model.Slots.Count(s => s.Visible) == 2,
                "reset positions without losing visible widgets");
            expect(Reject(() => fresh.SetVisible("week", true)), "reject a stale gallery update");
            model.SetVisible(key, false);
            model.Remove(key);
            expect(new WidgetCatalogue(root).Slots.Count == 3, "remove an imported snapshot");
            File.WriteAllText(file, """{"Version":1,"Slots":[null,null,null]}""");
            var broken = new WidgetCatalogue(root);
            expect(broken.Unavailable && Reject(() => broken.Add(progress)) && File.ReadAllText(file).Contains("null"),
                "keep corrupt widget state intact");
            string linked = Directory.CreateDirectory(Path.Combine(root,"linked")).FullName;
            var copy = Path.Combine(linked, WidgetCatalogue.FileName);
            try
            {
                expect(Reject(() => WidgetCatalogue.ForWorkspace(root,linked)) && !File.Exists(copy),
                    "never seed a workspace from a corrupt gallery");
                File.WriteAllText(copy,"not a gallery");
                expect(Reject(() => WidgetCatalogue.ForWorkspace(root,linked)) && File.ReadAllText(copy)=="not a gallery",
                    "never overwrite a malformed workspace gallery");
            }
            finally { File.Delete(copy); Directory.Delete(linked); }
            var session = new WidgetCatalogue(null);
            for (int i = 0; i < WidgetCatalogue.MaxCards; i++) session.Add(progress with { Value = $"Sample {i}" });
            expect(Reject(() => session.Add(progress)) && new WidgetCatalogue(null).Slots.Count == 3 &&
                File.ReadAllText(file).Contains("null"), "bounded gallery imports and isolated shell session");
        }
        finally
        {
            File.Delete(chosen);
            File.Delete(file);
            Directory.Delete(root);
        }
    }
}
