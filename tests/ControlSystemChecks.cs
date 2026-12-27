using System;
using System.Globalization;
using System.Net.NetworkInformation;
using Level = Daybreak.ControlSystem.Connectivity;
using Link = Daybreak.ControlSystem.Link;

namespace Daybreak;

// Test only the aggregate presentation and allowlist. Never query hardware or open Settings.
internal static class ControlSystemChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var wifi = new RadioReading(1, "Wireless", 1);
        var headset = new RadioReading(3, "Bluetooth", 2);
        var radios = new[] { wifi,headset };
        expect(ControlSystem.MayChange(wifi,radios) && wifi.Other == 2 &&
            ControlSystem.MayChange(headset,radios) && headset.Other == 1, "offer only opposite states for each radio");
        expect(!ControlSystem.MayChange(wifi,[wifi,wifi with { Device="Secondary" }]) &&
            !ControlSystem.MayChange(wifi,[wifi with { Device="Replacement" }]) &&
            !ControlSystem.MayChange(wifi,[wifi with { State=2 }]), "decline replaced, changed or ambiguous radios");
        foreach (var invalid in new[] { wifi with { Device="" },wifi with { State=3 },wifi with { State=0 },wifi with { Kind=2 } })
            expect(!ControlSystem.MayChange(invalid,[invalid]),"reject unknown, disabled and unsupported radios");
        expect(ControlSystem.UniqueRadio([],1)==null && ControlSystem.UniqueRadio(radios,3)==headset,
            "radio state remains per device kind");
        foreach (var (key, destination) in new[]
        {
            ("network", "network-status"), ("bluetooth", "bluetooth"), ("displays", "display"),
            ("power", "powersleep"), ("battery", "powersleep"), ("audio", "sound"), ("mixer", "apps-volume")
        })
            expect(ControlSystem.SettingsUri(key) == "ms-settings:" + destination, $"allow only the intended {key} page");
        foreach (string key in new[] { "", "network ", "AUDIO", "wifi", "ms-settings:sound", "file:///example",
            "https://example.invalid", "power?extra", "mixer\n", "audio/other" })
            expect(ControlSystem.SettingsUri(key) == null, "arbitrary values cannot become launch targets");

        expect(ControlSystem.BatteryLabel(1, 128, 255) == "Plugged in · No battery" &&
            ControlSystem.BatteryLabel(255, 128, 255) == "No battery", "desktop power with no battery");
        expect(ControlSystem.BatteryLabel(255, 255, 255) == "Unavailable" &&
            ControlSystem.BatteryLabel(1, 255, 255) == "Plugged in",
            "unknown battery flags cannot imply a missing or charging battery");
        expect(ControlSystem.BatteryLabel(1, 9, 76) == "76% · Charging" &&
            ControlSystem.BatteryLabel(1, 1, 100) == "100% · Plugged in",
            "distinguish charging from plugged in");
        expect(ControlSystem.BatteryLabel(0, 4, 0) == "0% · On battery" &&
            ControlSystem.BatteryLabel(0, 2, 101) == "On battery" &&
            ControlSystem.BatteryLabel(255, 0, 64) == "64%", "preserve zero and discard invalid percentages");
        expect(ControlSystem.PlanLabel(new Guid("381b4222-f694-41f0-9685-ff5bb260df2e")) == "Balanced" &&
            ControlSystem.PlanLabel(new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")) == "High performance" &&
            ControlSystem.PlanLabel(new Guid("a1841308-3541-4fab-bc81-f71556f20b4a")) == "Power saver",
            "recognized built-in power plans");
        expect(ControlSystem.PlanLabel(new Guid("aaaaaaaa-0000-4000-8000-000000000001")) == "Custom plan" &&
            ControlSystem.PlanLabel(Guid.Empty) == "Unavailable", "custom plan names remain private");
        expect(ControlSystem.DisplayLabel(1, 1920, 1080) == "1 display · 1920 × 1080" &&
            ControlSystem.DisplayLabel(2, 2560, 1440) == "2 displays · 2560 × 1440",
            "display count and primary resolution");
        expect(ControlSystem.DisplayLabel(0, 0, 0) == "Unavailable" &&
            ControlSystem.DisplayLabel(2, 0, 1080) == "2 displays", "missing display geometry");
        expect(ControlSystem.RadioLabel(1) == "On" && ControlSystem.RadioLabel(2) == "Off" &&
            ControlSystem.RadioLabel(3) == "Disabled" && ControlSystem.RadioLabel(0) == "Unavailable",
            "distinguish unknown radio state from off and disabled");

        var wireless = new Link(NetworkInterfaceType.Wireless80211, 866_000_000, Level.Internet);
        var cable = new Link(NetworkInterfaceType.Ethernet, 2_500_000_000, Level.Local);
        var virtualLink = new Link(NetworkInterfaceType.Unknown, 100_000_000_000, Level.Internet);
        expect(wireless.Rank > virtualLink.Rank && virtualLink.Label == "Network · Online" &&
            (wireless with { HasGateway = true }).Rank > wireless.Rank, "avoid reporting a tunnel's synthetic line rate");
        expect(wireless.Rank > cable.Rank && wireless.Label == "Wi-Fi · 866 Mbps" &&
            cable.Label == "Ethernet · Local only", "prefer Internet connectivity over local link speed");
        expect((cable with { Level = Level.Internet }).Label ==
            "Ethernet · " + 2.5.ToString(CultureInfo.CurrentCulture) + " Gbps", "format multi-gigabit link speeds");
        expect((wireless with { Level = Level.Constrained }).Label == "Wi-Fi · Limited" &&
            (wireless with { Level = Level.None }).Label == "Offline" &&
            (wireless with { Level = Level.Hidden }).Label == "Unavailable", "handle restricted and disconnected links");
        expect((wireless with { Speed = -1 }).Label == "Wi-Fi · Online" &&
            (wireless with { Speed = long.MaxValue, Level = Level.Unknown }).Label == "Wi-Fi",
            "unknown link speed never becomes an invented measurement");
    }
}
