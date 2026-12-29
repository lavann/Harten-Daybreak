using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Daybreak;

// Opt-in test executable only. No Daybreak profile, shell registration or input.
// A second process toggles one off-screen window without activating it.
internal static class WindowBenchmark
{
    [STAThread]
    public static int Main(string[] args)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        int code = 1;
        _ = dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (args is ["--fixture"]) await Fixture();
                else if (args is [] or ["--ten-minutes"]) await Measure(args.Length == 0 ? 60 : 600);
                else throw new ArgumentException("Use --ten-minutes for the longer sample.");
                code = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { dispatcher.InvokeShutdown(); }
        });
        Dispatcher.Run();
        return code;
    }

    private static async Task Fixture()
    {
        var win = new Window
        {
            Title = "Daybreak test fixture", ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 180, Height = 90, Left = -20000, Top = -20000, Opacity = 0
        };
        Console.WriteLine("ready");
        while (true)
        {
            string? next = await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(15));
            if (next == "show") win.Show();
            else if (next == "hide") win.Hide();
            else break;
        }
        win.Close();
    }

    private sealed class Probe : IDisposable
    {
        internal readonly WindowWatch Watch;
        private readonly bool _shell;
        private IReadOnlyList<SwitchGroup> _groups = [];
        private SwitchIcons _icons = new();
        private bool _busy;
        internal int Target;
        internal bool Found;
        internal long Start;
        internal readonly List<double> Times = [];

        internal Probe(bool shell)
        {
            _shell = shell;
            Watch = new(Refresh);
            if (!Watch.Listening) throw new InvalidOperationException("Required window hooks were unavailable.");
        }

        internal async void Refresh()
        {
            if (_busy) { Watch.Request(); return; }
            _busy = true;
            Watch.Begin(privacy: true);
            bool changed = false;
            try
            {
                var (next,icons) = await Task.Run(() =>
                {
                    var rows = _shell ? WorkspaceWindows.CaptureInstalled(true) : WorkspaceWindows.CaptureForSwitching(true);
                    var groups = SwitchList.Build(rows, WorkspaceWindows.Foreground, true, _groups);
                    return (groups, SwitchList.Same(_groups,groups) ? _icons : SwitchIcons.Capture(groups,_icons));
                });
                changed = !SwitchList.Same(next,_groups);
                _groups = next;
                _icons = icons;
                bool found = next.Any(g => g.Windows.Any(w => w.ProcessId == Target));
                if (found != Found)
                {
                    Found = found;
                    Times.Add(Stopwatch.GetElapsedTime(Start).TotalMilliseconds);
                }
            }
            finally
            {
                Watch.End(_groups,changed);
                _busy = false;
            }
        }
        internal void Report()
        {
            var values = Times.Order().ToArray();
            Console.WriteLine(FormattableString.Invariant(
                $"{(_shell ? "Independent capture" : "Command Centre")} | changes {values.Length} | median {(values[(values.Length-1)/2]+values[values.Length/2])/2:F2} ms | p95 {values[(int)Math.Ceiling(values.Length*.95)-1]:F2} ms | max {values.Last():F2} ms | first {Times[0]:F2} ms"));
        }
        public void Dispose() => Watch.Dispose();
    }

    private static async Task Measure(int seconds)
    {
        using var command = new Probe(false);
        using var shell = new Probe(true);
        command.Refresh();
        shell.Refresh();
        await Task.Delay(1500);
        long start = command.Watch.Scans, second = shell.Watch.Scans;
        for (int elapsed = 60; elapsed <= seconds; elapsed += 60)
        {
            await Task.Delay(60000);
            Console.WriteLine($"{elapsed} seconds without synthetic activity | Command Centre {command.Watch.Scans-start} scans | independent capture {shell.Watch.Scans-second} scans");
        }
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--fixture")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        }) ?? throw new InvalidOperationException();
        try
        {
            if (await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) != "ready")
                throw new InvalidOperationException("No test fixture.");
            command.Target = shell.Target = fixture.Id;
            for (int i=0; i<40; i++)
            {
                bool show = i%2 == 0;
                command.Start = shell.Start = Stopwatch.GetTimestamp();
                await fixture.StandardInput.WriteLineAsync(show ? "show" : "hide");
                for (int t=0; t<200 && (command.Found!=show || shell.Found!=show); t++) await Task.Delay(10);
                if (command.Found!=show || shell.Found!=show) throw new InvalidOperationException($"Missed transition {i}.");
                if (command.Times.Count != i+1 || shell.Times.Count != i+1)
                    throw new InvalidOperationException("Unexpected duplicate window transition.");
                await Task.Delay(100);
            }
            command.Report();
            shell.Report();
        }
        finally
        {
            fixture.StandardInput.Close();
            await fixture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        }
    }
}
