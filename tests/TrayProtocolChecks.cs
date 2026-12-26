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

        var settings = new Profile { CommandCentre = true, ShowTaskbar = true };
        var only = settings with { DaybreakOnly = true, AutoHideWindowsTaskbar = true };
        expect(!settings.PrepareLayout().DaybreakOnly && only.PrepareLayout() is { DaybreakOnly: true, AutoHideWindowsTaskbar: false },
            "Companion remains the default and only one owner can change auto-hide");
        expect(!(only with { CommandCentre = false }).PrepareLayout().DaybreakOnly &&
            !(only with { ShowTaskbar = false }).PrepareLayout().DaybreakOnly,
            "Classic and a missing bottom bar always release Windows");
    }
}
