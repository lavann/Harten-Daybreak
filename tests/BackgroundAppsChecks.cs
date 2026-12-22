using System;
using System.Diagnostics;
using System.Linq;
using Reading = Daybreak.ProcessMonitor.Reading;

namespace Daybreak;

internal static class BackgroundAppsChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        // No enumeration or token queries. Exercise classification with fictional observations.
        int id = Environment.ProcessId == 101 ? 102 : 101;
        const string app = "Example.exe";
        expect(BackgroundApps.Candidate(id, app, 100), "a named process with a creation time can be inspected");
        expect(!BackgroundApps.Candidate(0, app, 100) && !BackgroundApps.Candidate(4, app, 100) &&
            !BackgroundApps.Candidate(Environment.ProcessId, app, 100), "never offer the system or this process");
        expect(!BackgroundApps.Candidate(id, app, null) && !BackgroundApps.Candidate(id, app, 0),
            "no background classification without a process identity");
        foreach (var name in new[] { "", "Unknown", ".exe", @"C:\Apps\Example.exe", "Explorer.EXE", "sVchost.exe",
            "services.exe", "taskmgr.exe", "csrss.exe", "Harten.Daybreak.exe", "Harten.Daybreak-v1.0.0-win-x64.exe",
            "RuntimeBroker.exe", "SearchHost.exe", "SHELLExperienceHost.exe", "dwm.exe", "winlogon.exe" })
            expect(!BackgroundApps.Candidate(id, name, 100), "exclude shell, service, Daybreak and non-app names");

        const string windows = @"C:\Windows", own = @"D:\Test\Example.exe";
        bool Supported(string image) => BackgroundApps.SupportedImage(image, app, windows, own);
        expect(Supported(@"C:\Apps\EXAMPLE.exe") && Supported(@"C:\WindowsApps\Example.exe"),
            "match the executable leaf and avoid false prefix matches");
        foreach (string image in new[] { @"C:\windows\System32\Example.exe", @"c:\WINDOWS\example.exe", own,
            @"C:\Apps\Other.exe", @"..\Example.exe", @"C:\Apps\..\Windows\Example.exe", @"\\server\Apps\Example.exe" })
            expect(!Supported(image), "reject OS images, own image, mismatches and ambiguous paths");
        expect(!BackgroundApps.SupportedImage(@"C:\Apps\Example.exe", app, "", own) &&
            !BackgroundApps.SupportedImage(@"C:\Apps\Example.exe", app, windows, null), "require known exclusion paths");

        expect(BackgroundApps.HasWindow(true, false) && BackgroundApps.HasWindow(true, true) &&
            BackgroundApps.HasWindow(false, true) && !BackgroundApps.HasWindow(false, false),
            "visible and minimised windows count independently of ownership or virtual desktop");
        var ordinary = new BackgroundApps.Access(3, SameUser: true, Interactive: true, Service: false,
            Elevated: false, UiAccess: false, Medium: true, Critical: false, Protected: false);
        expect(ordinary.Allowed(3), "same user, session and ordinary interactive token");
        foreach (var denied in new[] { ordinary with { Session = 0 }, ordinary with { Session = 4 },
            ordinary with { SameUser = false }, ordinary with { Interactive = false }, ordinary with { Service = true },
            ordinary with { Elevated = true }, ordinary with { UiAccess = true }, ordinary with { Medium = false },
            ordinary with { Critical = true }, ordinary with { Protected = true }, default(BackgroundApps.Access) })
            expect(!denied.Allowed(3), "incomplete, privileged or foreign evidence is never eligible");

        using var monitor = new ProcessMonitor(background: true);
        var worker = new Reading(id, app, 100, 0, 1024, 2, 0x20);
        var other = worker with { Id = id + 50, Started = 200, BackgroundPriority = 0x4000 };
        var desktop = worker with { Id = id + 60, BackgroundPriority = null };
        var rows = monitor.Calculate([worker, desktop, other], Stopwatch.Frequency, 4);
        var background = BackgroundApps.Select(rows);
        expect(background.Count == 2 && background[0] is { IsBackground: true, Priority: 0x20 } &&
            background[1].Priority == 0x4000 && ReferenceEquals(background[0], rows[0]),
            "select verified PIDs individually and preserve initial sample order and raw priorities");
        expect(!rows[1].IsBackground && rows[1].Priority == null && rows.Count == 3,
            "the full sample retains foreground and unverified processes");
        var changed = monitor.Calculate([worker with { Started = 500, BackgroundPriority = null },
            other with { BackgroundPriority = null }], 2 * Stopwatch.Frequency, 4);
        expect(!BackgroundApps.Select(changed).Any(), "a previous label never survives a PID change or a new window");
        expect(!BackgroundApps.Select([rows[0] with { Name = "explorer.exe" }, rows[0] with { Started = null }]).Any(),
            "never forward an invalid background row");
    }
}
