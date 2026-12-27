using System;
using System.Buffers.Binary;
using System.Text;

namespace Daybreak;

internal static class TrayProtocolChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var bytes = new byte[TrayPacket.Size];
        void Put(int offset, uint n) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), n);
        expect(!TrayPacket.TryRead(bytes.AsSpan(0, 32), out _) && !TrayPacket.TryRead(bytes, out _),
            "ignore malformed or incomplete notification packets");
        Put(8, 956); Put(12, 0x1842); Put(16, 91); Put(20, 7); Put(24, 0x8012); Put(28, 23);
        Encoding.Unicode.GetBytes("Example app\0unused").CopyTo(bytes, 32);
        expect(TrayPacket.TryRead(bytes, out var add) && add is { Operation: 0, HasCallback: true, Callback: 0x8012,
            HasIcon: true, HasTip: true, Tip: "Example app", Id: 91, Hidden: null } && add.Owner == 0x1842 && add.Icon == 23,
            "decode an app icon without retaining unrequested text");
        Put(4, 1); Put(20, 8); Put(288, 1); Put(292, 1);
        expect(TrayPacket.TryRead(bytes, out var modify) && modify.Hidden == true && modify.Tip == "" && !modify.HasIcon,
            "icon updates respect the value and field masks");
        Put(4, 4); Put(20, 32); Put(808, 4);
        var guid = Guid.NewGuid();
        guid.TryWriteBytes(bytes.AsSpan(944));
        expect(TrayPacket.TryRead(bytes, out var version) && version.Guid == guid && version.Version == 4,
            "match version and GUID on an updated icon");
        Put(4, 8);
        expect(!TrayPacket.TryRead(bytes, out _), "unsupported tray operations ignored");
        expect(TrayPacket.CallbackArgs(0, 91, 0x205, -200, 40) == (91, 0x205) &&
            TrayPacket.CallbackArgs(4, 91, 0x7b, -200, 40) == (0x28ff38, 0x5b007b),
            "legacy and version 4 menu callbacks use the correct identity and signed monitor coordinates");
        expect(TrayPacket.CallbackArgs(4, 91, 0x401, 64, -20) ==
            (unchecked((int)0xffec0040), 0x5b0401), "version 4 keyboard selection on a display above the main screen");

        Put(4, 0); Put(20, 7); Put(8, 152);
        string label = new string('x', 64);
        Encoding.Unicode.GetBytes(label + "ignore").CopyTo(bytes, 32);
        expect(TrayPacket.TryRead(bytes.AsSpan(0, 160), out var v1) &&
            v1.Tip == label && v1.Hidden == null && v1.Guid == Guid.Empty && v1.Version == 0,
            "older short Unicode icons only read the short tooltip");
        Put(20, 8);
        expect(!TrayPacket.TryRead(bytes.AsSpan(0,160), out _), "short layout cannot supply an icon state");
        Put(4, 4); Put(20, 0);
        expect(!TrayPacket.TryRead(bytes.AsSpan(0,160), out _), "short layout cannot set a version");
        Put(8, 936); Put(20, 8);
        expect(TrayPacket.TryRead(bytes.AsSpan(0,944), out var v2) && v2.Version == 4 && v2.Hidden == true,
            "second Unicode layout carries state and version");
        Put(20, 32);
        expect(!TrayPacket.TryRead(bytes.AsSpan(0,944), out _), "reject missing GUID payload");
        Put(8, 952);
        expect(TrayPacket.TryRead(bytes.AsSpan(0,960), out var v3) && v3.Guid == guid,
            "third Unicode layout supports GUID identities");
        bool truncated = false;
        Put(8, 956);
        for (int i = 0; i < bytes.Length; i++)
            truncated |= TrayPacket.TryRead(bytes.AsSpan(0,i), out _);
        expect(!truncated, "truncating modern packets never selects a shorter layout");
        Put(12, 0); Put(4, 1);
        expect(TrayPacket.TryRead(bytes, out var update) && update.Guid == guid && update.Owner == 0,
            "an existing GUID may be updated without a window");
        Put(4, 0);
        expect(!TrayPacket.TryRead(bytes, out _), "a new registration always requires a window");
        Put(12, 45); Put(8, uint.MaxValue);
        expect(!TrayPacket.TryRead(bytes, out _), "reject implausible declared sizes");

        Put(8, 936); Put(20, 16); Put(4, 1);
        Encoding.Unicode.GetBytes("Example update\0").CopyTo(bytes, 296);
        expect(TrayPacket.TryRead(bytes.AsSpan(0, 944), out var notice) && notice.HasBalloon &&
            !notice.ToString().Contains("Example update"), "a legacy notification is a signal only");
        Put(4, 2);
        expect(TrayPacket.TryRead(bytes, out var removed) && !removed.HasBalloon,
            "deletion cannot post old notification data");
        Put(4, 0); Put(20, 0);
        expect(TrayPacket.TryRead(bytes, out var absent) && !absent.HasBalloon, "unrequested balloon is ignored");
        Put(8, 152); Put(20, 16);
        expect(TrayPacket.TryRead(bytes.AsSpan(0, 160), out var compact) && !compact.HasBalloon,
            "a short legacy packet never reads the balloon field");
        Put(8, 956); Put(296, 0);
        expect(TrayPacket.TryRead(bytes, out var cancelled) && !cancelled.HasBalloon, "balloon cancellation is silent");

        expect(ReplacementTray.CanHost(true, 0, 0, 0, 0) && ReplacementTray.CanHost(true, 0, 9, 0, 9),
            "a replacement can start on a vacant desktop and retain its sole tray");
        expect(!ReplacementTray.CanHost(false, 0, 0, 0, 0) && !ReplacementTray.CanHost(true, 1, 0, 0, 0) &&
            !ReplacementTray.CanHost(true, 0, 1, 0, 0), "reject another desktop, shell or taskbar at start");
        expect(!ReplacementTray.CanHost(true, 1, 9, 0, 9) && !ReplacementTray.CanHost(true, 0, 9, 7, 9) &&
            !ReplacementTray.CanHost(true, 0, 7, 9, 9) && !ReplacementTray.CanHost(true, 0, 0, 0, 9),
            "relinquish on Explorer return, another tray in either order or our own missing window");

        var handoff = new TrayHandoff();
        handoff.Begin(80);
        expect(handoff.Due(100) && !handoff.Due(100) && !handoff.Due(349) && handoff.Due(350),
            "duplicate timer messages do not speed up shell handover");
        expect(handoff.Due(5000) && !handoff.Due(5999) && handoff.Due(6000),
            "steady tray enumeration runs at most once per second");
        expect(handoff.Retry(6000) && handoff.Due(6250) && handoff.Retry(6250) &&
            handoff.Retry(7999) && !handoff.Retry(8000), "unresolved Explorer contention ends after two seconds");
        handoff.Begin(9000);
        handoff.Request(9000);
        handoff.Request(9001);
        expect(handoff.Stable(9200) && !handoff.Stable(9201), "coalesce requests until the tray is stable");
        handoff.Request(9550);
        expect(!handoff.Stable(10000) && !handoff.Stable(20100), "do not replay rate limited refreshes");
        handoff.Request(21000);
        expect(handoff.Stable(21500) && handoff.Retry(21550), "a later refresh can run after settling");
        handoff.Begin(60000);
        expect(handoff.Due(60000) && handoff.Due(60250), "resume rechecks the tray promptly");

        var settings = new Profile { CommandCentre = true, ShowTaskbar = true };
        var only = settings with { DaybreakOnly = true, AutoHideWindowsTaskbar = true };
        expect(!settings.PrepareLayout().DaybreakOnly && only.PrepareLayout() is { DaybreakOnly: true, AutoHideWindowsTaskbar: false },
            "Companion remains the default and only one owner can change auto-hide");
        expect(!(only with { CommandCentre = false }).PrepareLayout().DaybreakOnly &&
            !(only with { ShowTaskbar = false }).PrepareLayout().DaybreakOnly,
            "Classic and a missing bottom bar always release Windows");
    }
}
