using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace Daybreak;

internal static class ControlDevicesChecks
{
    // No native devices are constructed or contacted by the checks.
    private sealed class Fake : ControlDevices.IDevices
    {
        internal AudioState? Audio = new("speakers", 40, true);
        internal BrightnessState? Display = Panel();
        internal bool FailRead, FailWrite, NoEffect, ChangeBefore, ChangeAfter;
        internal int Reads, Attempts, Writes;
        internal int? LastVolume, LastBrightness;
        internal bool? LastMute;

        public AudioState? ReadAudio()
        {
            Reads++;
            if (FailRead) throw new COMException();
            return Audio;
        }

        public BrightnessState? ReadBrightness()
        {
            Reads++;
            if (FailRead) throw new UnauthorizedAccessException();
            return Display;
        }

        public bool WriteAudio(string expected, int? volume, bool? muted)
        {
            Attempts++;
            if (FailWrite) throw new COMException();
            if (ChangeBefore && Audio != null) Audio = Audio with { DeviceId = "headset" };
            if (Audio == null || Audio.DeviceId != expected) return false;
            Writes++;
            LastVolume = volume;
            LastMute = muted;
            if (!NoEffect) Audio = Audio with { Volume = volume ?? Audio.Volume, Muted = muted ?? Audio.Muted };
            if (ChangeAfter) Audio = Audio with { DeviceId = "headset" };
            return true;
        }

        public bool WriteBrightness(string expected, int level)
        {
            Attempts++;
            if (FailWrite) throw new COMException();
            if (ChangeBefore && Display != null) Display = Display with { DeviceId = "other" };
            if (Display == null || Display.DeviceId != expected) return false;
            Writes++;
            LastBrightness = level;
            if (!NoEffect) Display = Display with { Brightness = level };
            if (ChangeAfter) Display = Display with { DeviceId = "other" };
            return true;
        }
    }

    private static BrightnessState Panel() => new("panel", 50) { Levels = [0, 25, 50, 75, 100] };

    internal static void Run(Action<bool, string> expect)
    {
        CheckMixer(expect);
        static bool Audio(Fake devices, int? volume, bool? mute = null) =>
            ControlDevices.ChangeAudio(devices, "speakers", volume, mute);
        static bool Display(Fake devices, int value) => ControlDevices.ChangeBrightness(devices, "panel", value);

        expect(ControlDevices.AudioReading("speakers", 0.456f, true) == new AudioState("speakers", 46, true),
            "normalise the master level without losing the independent mute state");
        foreach (float invalid in new[] { -1f, 1.01f, float.NaN, float.PositiveInfinity })
            expect(ControlDevices.AudioReading("speakers", invalid, false) == null, "invalid volume unavailable");
        expect(ControlDevices.AudioReading("", 1f, false) == null, "require an endpoint identity");

        var fake = new Fake();
        expect(!Audio(fake, null) && !Audio(fake, 20, false) && !Audio(fake, -1) && !Audio(fake, 101) &&
            !Display(fake, -1) && !Display(fake, 101) && !ControlDevices.ChangeAudio(fake, " ", 40, null) &&
            !ControlDevices.ChangeBrightness(fake, "", 25) && fake.Reads == 0 && fake.Attempts == 0,
            "reject invalid and ambiguous requests before accessing a device");
        expect(Audio(fake, 40) && Audio(fake, null, true) && Display(fake, 50) && fake.Attempts == 0,
            "unchanged settings need no write");
        fake = new Fake();
        expect(Audio(fake, 64) && fake.Reads == 2 && fake.Writes == 1 && fake.LastVolume == 64 &&
            fake.LastMute == null && fake.Audio is { Volume: 64, Muted: true }, "volume readback without unmuting");
        expect(Audio(fake, null, false) && fake.Reads == 4 && fake.Writes == 2 && fake.LastVolume == null &&
            fake.LastMute == false && fake.Audio is { Volume: 64, Muted: false }, "mute action leaves volume alone");
        expect(Audio(fake, 0) && Audio(fake, 100), "accept both volume endpoints");
        fake = new Fake();
        expect(Display(fake, 71) && fake.LastBrightness == 75 && fake.Writes == 1 && fake.Reads == 2,
            "apply one supported brightness level and verify it");
        expect(Display(fake, 0) && Display(fake, 100), "accept supported brightness endpoints");

        foreach (var missing in new[]
        {
            new Fake { Audio = null, Display = null },
            new Fake { Audio = new("headset", 40, false), Display = Panel() with { DeviceId = "other" } },
            new Fake { Audio = new("speakers", 200, true), Display = Panel() with { Brightness = 200 } },
            new Fake { FailRead = true }
        })
            expect(!Audio(missing, 80) && !Audio(missing, null, false) && !Display(missing, 25) && missing.Attempts == 0,
                "inaccessible, changed or unreadable devices cannot be written");
        foreach (var failure in new[] { new Fake { FailWrite = true }, new Fake { ChangeBefore = true } })
            expect(!Audio(failure, 90) && !Display(failure, 25) && failure.Attempts == 2 && failure.Writes == 0,
                "never retry a declined action or route a pending write to a replacement device");
        foreach (var failure in new[] { new Fake { NoEffect = true }, new Fake { ChangeAfter = true } })
            expect(!Audio(failure, null, false) && !Display(failure, 75) && failure.Writes == 2 && failure.Reads == 4,
                "success requires readback from the original device");
        expect(!Audio(new Fake { NoEffect = true }, 80), "an ignored volume action remains unconfirmed");

        var panel = Panel();
        foreach (uint kind in new uint[] { 6, 11, 13, 0x80000000 })
        {
            var matched = ControlDevices.Panel([("external", 5), ("panel", kind)],
                [panel with { Levels = [100, 50, 25, 75, 0] }], ["panel"]);
            expect(matched is { Brightness: 50 } && matched.Levels.SequenceEqual(panel.Levels),
                "match exactly one built-in panel by active instance and sort its supported levels");
        }
        expect(ControlDevices.Panel([], [], []) == null &&
            ControlDevices.Panel([("panel", 5)], [panel], ["panel"]) == null &&
            ControlDevices.Panel([("panel", 11), ("second", 6)], [panel], ["panel"]) == null &&
            ControlDevices.Panel([("panel", 6)], [panel, panel], ["panel"]) == null &&
            ControlDevices.Panel([("panel", 6)], [panel], ["panel", "other"]) == null,
            "no external, duplicate or ambiguous brightness controls");
        expect(ControlDevices.Panel([("panel", 11)], [panel], ["other"]) == null &&
            ControlDevices.Panel([("other", 11)], [panel], ["panel"]) == null,
            "brightness reporting, connection and control must agree");
        foreach (var levels in new int[][] { [], [50], [0, 100], [50, 50], [-1, 50], [50, 101] })
            expect(ControlDevices.Panel([("panel", 11)], [panel with { Levels = levels }], ["panel"]) == null,
                "inconsistent panel levels are unavailable");
    }

    private static void CheckMixer(Action<bool,string> expect)
    {
        var target = new MixerTrack("default speakers","session A",34,"Example app",55,true);
        var peer = target with { Instance="session B" };
        int writes = 0, reads = 0;
        bool TryChange(MixerTrack[]? before, MixerTrack[]? after, int? level, bool? mute = null, bool allow = true)
        {
            reads = writes = 0;
            return ControlDevices.ChangeTrack(target,level,mute,() => ++reads == 1 ? before : after,
                () => { writes++; return allow; });
        }
        expect(TryChange([target,peer],[peer,target with { Level=62 }],62) && reads==2 && writes==1,
            "mixer targets the individual session among several from one process");
        expect(TryChange([target],[target with { Muted=false }],null,false) && writes==1,
            "mixer mute is independent of volume");
        expect(TryChange([target],null,55) && writes==0 && reads==1, "skip redundant level changes");
        foreach (var other in new[]{ peer, target with { Process=12 },target with { Device="USB" },target with { Level=51 } })
            expect(!TryChange([other],null,60) && writes==0,"reject mixer replacement or changed level");
        expect(!TryChange([target,target],null,60)&& writes==0, "ambiguous audio session left alone");
        expect(!TryChange([target],[peer],74)&& writes==1, "mixer confirms the original session only");
        expect(!TryChange([target],[target],70)&& writes==1, "unchanged mixer readback reports failure");
        expect(!TryChange([target],null,70,null,false)&& writes==1&&reads==1, "no silent retry on rejected write");
        expect(!TryChange(null,null,null)&&reads==0 && !TryChange(null,null,0,false)&&reads==0 &&
            !TryChange(null,null,-1)&&reads==0 && !TryChange(null,null,101)&&reads==0,
            "invalid mixer requests never touch Windows");
    }
}
