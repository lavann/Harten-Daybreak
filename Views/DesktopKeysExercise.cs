using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class CommandBar
{
    // This input test is restricted to an interactive GitHub-hosted runner,
    // after the replacement bar, private fixture windows and guard are ready.
    private async Task ExerciseDesktopKeys(TaskbarGuard guard, NativeTrayHost tray)
    {
        static bool InVm() => ShellTrial.Hosted && TrialDesktop.On(TrialDesktop.Home) && TrialDesktop.Active(TrialDesktop.Home);
        if (!InVm() || _taskbar == null || _source == null || _keys != null || _profile.ShowRunningApps)
            throw new InvalidOperationException("Expected isolated keyboard check.");
        var saved = _profile;
        Window Sample(string name) => new()
        {
            Width = 400, Height = 230, Title = name, Content = name,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var one = Sample("Daybreak design");
        var two = Sample("Release notes");
        var three = Sample("Example editor");
        var held = new HashSet<ushort>();
        const ushort win = 0x5b, right = 0x5c, alt = 0xa4, tab = 9, shift = 0xa0, esc = 0x1b, f9 = 0x78;
        const int testChord = 0x4526;
        bool chord = false, bound = false;
        int opens = 0;
        Window? menu = null;
        FilesWindow? files = null;
        TaskManagerWindow? tasks = null;
        void OpenTasks()
        {
            tasks ??= new TaskManagerWindow();
            tasks.Show();
            tasks.Activate();
        }
        int fileOpens = 0;
        var fixture = Directory.CreateTempSubdirectory("Daybreak-WinE-");
        void OpenFiles()
        {
            fileOpens++;
            files ??= new FilesWindow(true, fixture.FullName);
            files.Show();
            files.Activate();
        }
        var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        heartbeat.Tick += (_, _) => { ShortcutHeartbeat(); guard.Pulse(ReplacementBars()); };
        nint Chord(nint hwnd, int msg, nint w, nint l, ref bool handled)
        {
            if (msg == 0x312 && w == testChord) chord = handled = true;
            return 0;
        }
        void Start()
        {
            opens++;
            if (menu != null) { menu.Close(); return; }
            var launch = new Launcher(_profile, _snapshot, _ => { }, "Win", () => false);
            menu = launch;
            launch.AnchorTo(_taskbar);
            launch.Closed += (_, _) => menu = null;
            launch.Show();
            launch.Activate();
        }
        async Task Wait(string stage, Func<bool> predicate)
        {
            for (int i = 0; i < 40; i++)
            {
                if (!InVm() || guard.Releasing || !tray.Running) break;
                if (predicate()) return;
                await Task.Delay(50);
            }
            throw new InvalidOperationException($"Shortcut test failed at {stage}, starts={opens}, " +
                $"panel={_cycle?.Count}, index={_cycle?.Selected}, keys={_keys?.Running}, chord={chord}, " +
                $"active={menu?.IsActive}, visible={menu?.IsVisible}, guard releasing={guard.Releasing}, " +
                $"host={tray.Running}, bars={ReplacementBars().Length}, order={tray.OrderStatus}.");
        }
        async Task Key(ushort vk, bool down)
        {
            if (!InVm() || guard.Releasing || !SendTestKey(vk, down)) throw new InvalidOperationException("Shortcut input unavailable.");
            if (down) held.Add(vk); else held.Remove(vk);
            await Task.Delay(150);
        }
        async Task Tap(ushort vk) { await Key(vk, true); await Key(vk, false); }
        try
        {
            _source.AddHook(Chord);
            bound = RegisterHotKey(_source.Handle, testChord, 0x4008, f9);
            if (!bound) throw new InvalidOperationException("Expected a free Win+F9 on the VM.");
            _profile = saved with { DaybreakOnly = true, WindowsKeyStart = true, WindowsKeyFiles = true, ShowRunningApps = true,
                AltTabSwitcher = true, TaskbarPreviews = true, TaskManagerOverride = true };
            one.Show();
            two.Show();
            three.Show();
            three.Activate();
            _cycleReady = true;
            heartbeat.Start();
            if (!StartDesktopKeys(guard, tray, () => true, Start, OpenFiles, OpenTasks)) throw new InvalidOperationException("Could not enable desktop shortcuts.");
            for (int round = 0; round < 2; round++)
            {
                await Tap(win);
                await Wait("left Windows key opens Start", () =>
                    opens == 2 * round + 1 && menu is Launcher { IsVisible: true, IsActive: true });
                await Tap(right);
                await Wait("right Windows key closes Start", () => opens == 2 * round + 2 && menu == null);
            }
            await Wait("tray still active after Start", () => HostsTray(Environment.ProcessId));
            await Key(win, true);
            await Tap(f9);
            await Key(win, false);
            await Wait("Windows chord", () => chord && opens == 4);
            await Key(win, true);
            await Tap(0x45);
            await Key(win, false);
            await Wait("Win+E opens Daybreak Files", () => files is { IsVisible: true, IsActive: true } &&
                fileOpens == 1 && opens == 4 && menu == null);
            var filesButton = TaskbarProbe.Find(_taskbar, "Daybreak Files") ??
                throw new InvalidOperationException("Missing Files button.");
            CurrentFiles = () => files;
            try
            {
                if (!TaskbarProbe.ClickGuestButton(filesButton, _taskbar, () => InVm() && !guard.Releasing && files!.IsActive))
                    throw new InvalidOperationException("Files minimise click unavailable.");
                await Wait("Files taskbar minimise", () => files!.WindowState == WindowState.Minimized);
                if (!TaskbarProbe.ClickGuestButton(filesButton, _taskbar, () => InVm() && !guard.Releasing &&
                    files!.WindowState == WindowState.Minimized))
                    throw new InvalidOperationException("Files restore click unavailable.");
                await Wait("Files taskbar restore", () => files is { IsActive: true, WindowState: WindowState.Normal });
            }
            finally { CurrentFiles = null; }
            files!.Close();
            files = null;
            await Key(0xa2, true);
            await Key(shift, true);
            await Tap(esc);
            await Key(shift, false);
            await Key(0xa2, false);
            await Wait("Ctrl+Shift+Esc opens Daybreak Task Manager", () => tasks is { IsVisible: true, IsActive: true });
            await tasks!.ExerciseResourcesAsync(readOnly:false);
            tasks.Close();
            tasks = null;
            three.Activate();
            await Wait("original window focus", () => three.IsActive);
            await Key(alt, true);
            await Tap(tab);
            await Wait("first Alt+Tab", () => _cycle is { IsVisible: true, Count: >= 3, Selected: 1 });
            var target = _cycle!.Target.Handle;
            await Tap(tab);
            await Wait("repeat", () => _cycle is { Selected: 2 });
            await Key(shift, true);
            await Tap(tab);
            await Key(shift, false);
            await Wait("reverse", () => _cycle?.Target.Handle == target);
            await Tap(esc);
            await Key(alt, false);
            await Wait("cancel", () => _cycle == null && three.IsActive);
            await Key(alt, true);
            await Tap(tab);
            await Wait("reopen", () => _cycle?.Target.Handle == target);
            await Key(alt, false);
            await Wait("switch on Alt release", () => _cycle == null && WorkspaceWindows.Foreground == target);

            // Confirm the real switcher path across process boundaries. Only
            // the fresh VM's empty classic Notepad is eligible for this step.
            using var editor = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
                { UseShellExecute = false }) ?? throw new InvalidOperationException("Notepad is unavailable.");
            try
            {
                LiveWindow? window = null;
                await Wait("external test window", () =>
                {
                    window = WorkspaceWindows.CaptureForSwitching(privacy: true).FirstOrDefault(w => w.ProcessId == editor.Id);
                    return window != null;
                });
                _groups = SwitchList.Build([window!], window!.Handle, privacy: true);
                three.Activate();
                await Wait("focus before external switch", () => three.IsActive);
                await Key(alt, true);
                await Tap(tab);
                await Wait("external cycle", () => _cycle?.IsVisible == true);
                int count = _cycle!.Count;
                for (int i = 0; i < count && _cycle?.Target.Handle != window.Handle; i++) await Tap(tab);
                await Wait("external selection", () => _cycle?.Target.Handle == window.Handle);
                await Key(alt, false);
                await Wait("external activation", () => _cycle == null && WorkspaceWindows.Foreground == window.Handle);
                ResumeSwitching();
                if (_windows is not { Listening: true }) throw new InvalidOperationException("Missing window events.");
                await Task.Delay(350);

                // A routed Click alone skips Windows' mouse activation. Send
                // real clicks only over this guest's own live Notepad button.
                var bar = _taskbar ?? throw new InvalidOperationException("Missing guest taskbar.");
                bool Current(bool minimised) => InVm() && !guard.Releasing && tray.Running &&
                    !editor.HasExited && window.ProcessStarted == editor.StartTime.ToFileTimeUtc() &&
                    TestOwner(window.Handle, out int pid) != 0 && pid == editor.Id &&
                    IsTestIconic(window.Handle) == minimised &&
                    (WorkspaceWindows.Foreground == window.Handle) != minimised;
                BarItem? Target(bool minimised)
                {
                    if (_activating || _capturing || !Current(minimised) || _taskbar != bar) return null;
                    var group = _groups.FirstOrDefault(g => g.Key == window.Info.AppKey);
                    if (group == null || group.Windows is not [var row] ||
                        row.Handle != window.Handle || row.ProcessId != editor.Id ||
                        row.Info.SessionKey != window.Info.SessionKey ||
                        (row.Info.State == "Minimized") != minimised) return null;
                    string action = minimised ? "Restore window" : "Minimise window";
                    string title = row.Title == group.Name ? "" : "\n" + row.Title;
                    return TaskbarProbe.Find(bar, $"{group.Name} · {action}{title}");
                }
                async Task Click(bool minimised)
                {
                    await Wait(minimised ? "taskbar Restore button" : "taskbar Minimise button",
                        () => Target(minimised) is { } b && TaskbarProbe.Reachable(b, bar));
                    var button = Target(minimised) ?? throw new InvalidOperationException("Taskbar target changed.");
                    bool clicked = false;
                    void Invoked(object sender, RoutedEventArgs args) => clicked = true;
                    button.Click += Invoked;
                    try
                    {
                        if (!TaskbarProbe.ClickGuestButton(button, bar, () => Target(minimised) == button))
                            throw new InvalidOperationException("The guest taskbar did not receive a click.");
                        await Wait("taskbar click delivery", () => clicked);
                    }
                    finally { button.Click -= Invoked; }
                }
                await Click(false);
                await Wait("taskbar click minimises the active window", () => Current(true) && !_activating && !_capturing);
                await Click(true);
                await Wait("taskbar click restores the same window", () => Target(false) != null);
            }
            finally
            {
                if (!editor.HasExited) editor.CloseMainWindow();
                await editor.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                await Wait("closed window removed by event", () =>
                    _groups.All(group => group.Windows.All(row => row.ProcessId != editor.Id)));
            }
        }
        finally
        {
            heartbeat.Stop();
            StopSwitching();
            ReleaseDesktopKeys();
            if (InVm()) foreach (ushort vk in held) SendTestKey(vk, false);
            if (bound) UnregisterHotKey(_source.Handle, testChord);
            _source.RemoveHook(Chord);
            menu?.Close();
            files?.Close();
            tasks?.Close();
            fixture.Delete();
            one.Close(); two.Close(); three.Close();
            _profile = saved;
            _cycleReady = false;
        }
    }

    // Win-x64 input record. Explicit union size also covers native mouse input.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct TestKey
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Code;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(20)] public uint MouseFlags;
    }

    private static bool SendTestKey(ushort key, bool down)
    {
        uint flags = (down ? 0u : 2u) | (key is 0x5b or 0x5c ? 1u : 0);
        return SendTestInput(1, [new() { Type = 1, Code = key, Flags = flags }], Marshal.SizeOf<TestKey>()) == 1;
    }

    [DllImport("user32.dll", EntryPoint = "SendInput")]
    private static extern uint SendTestInput(uint count, [In] TestKey[] input, int size);
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
    private static extern bool SetTestCursor(int x, int y);
    [DllImport("user32.dll", EntryPoint = "IsIconic")]
    private static extern bool IsTestIconic(nint window);
}
