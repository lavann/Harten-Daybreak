using System;
using System.Buffers.Binary;
using System.Linq;

namespace Daybreak;

internal static class StartupAppsChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var now = new DateTime(2026, 5, 20, 12, 34, 56, DateTimeKind.Utc);
        byte[] enabled = StartupCatalog.ApprovalValue(true, now);
        byte[] disabled = StartupCatalog.ApprovalValue(false, now);
        expect(enabled is [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], "enabled startup format");
        expect(disabled.Length == 12 && BinaryPrimitives.ReadUInt32LittleEndian(disabled) == 3 &&
            BinaryPrimitives.ReadInt64LittleEndian(disabled.AsSpan(4)) == now.ToFileTimeUtc(), "disabled startup timestamp");
        StartupItem Item(byte[]? state, string name = "Demo", string source = "Run", bool mine = true, string identity = "demo") =>
            StartupCatalog.Describe(name, source, mine, identity, state);
        var first = Item(null);
        var on = Item(enabled);
        var off = Item(disabled);
        expect(first is { CanChange: true, Enabled: true, Scope: "This user" }, "absent approval defaults to enabled");
        expect(off is { CanChange: true, Enabled: false } && on.Enabled == true, "known user approvals are manageable");
        expect(StartupCatalog.Matches(on, Item(enabled), false) && StartupCatalog.Matches(off, Item(disabled), true),
            "a confirmed toggle requires the same live registration");
        expect(!StartupCatalog.Matches(on, on, true) && !StartupCatalog.Matches(off, off, false), "no redundant writes");
        foreach (var changed in new[] { null, first, off, Item(enabled, "Renamed"), Item(enabled, identity: "replaced"),
                     Item(enabled, source: "Startup folder"), Item(enabled, mine: false), on with { Stamp = "" } })
            expect(!StartupCatalog.Matches(on, changed, false), "reject stale, moved or replaced startup item");
        expect(!StartupCatalog.Matches(off, Item(StartupCatalog.ApprovalValue(false, now.AddMinutes(1))), true),
            "external toggle detected even if final state matches");
        var shortcut = Item(enabled, "Demo.lnk", "Startup folder");
        expect(shortcut.CanChange && shortcut.Id != on.Id, "separate Startup folder slot");
        expect(Item(enabled, mine: false) is { CanChange: false, Scope: "All users" } &&
            !Item(enabled, source: "Run (32-bit)", mine: false).CanChange, "machine entries never writable");
        foreach (var flag in new byte[] { 0, 1, 4, 5, 6, 7, 9, 255 })
        {
            byte[] unusual = enabled.ToArray();
            unusual[0] = flag;
            expect(!Item(unusual).CanChange, "unsupported Windows approval cannot be overwritten");
        }
        expect(!Item([]).CanChange && !Item([2,0,0,0]).CanChange && !Item(new byte[13]).CanChange &&
            !Item([2,0,0,0,1,0,0,0,0,0,0,0]).CanChange && !Item(enabled, identity: "").CanChange,
            "malformed approvals and missing registrations are never writable");
        foreach (string unsafeName in new[] { "", "Demo\nApp", @"C:\Example\Tool.exe", "Demo\u202Eapp", "Demo.exe --option", "  " })
        {
            var hidden = Item(enabled, unsafeName);
            expect(!hidden.CanChange && hidden.Name == "Unrecognised startup item",
                "keep command-like and deceptive labels out of the display");
        }
    }
}
