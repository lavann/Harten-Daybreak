using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // Hosted replacement exercise. The caller owns a fresh Character Map
    // process. Real taskbar clicks also exercise mouse activation and focus.
    private async Task ExerciseReplacementSwitchAsync(LiveWindow row)
    {
        if (!ShellTrial.Hosted || !ReplacementActive || !TrialDesktop.ConsoleAvailable() ||
            WindowsTaskbar.ShellTaskbar() != 0 || !CanUseShellShortcuts || _taskbar == null ||
            !StringComparer.OrdinalIgnoreCase.Equals(row.ImagePath, InstalledShell.UtilityPath("charmap")) ||
            !IsInstalledTarget(row))
            throw new InvalidOperationException("The VM app switch test requires supervised Character Map.");

        async Task WaitFor(string step, Func<bool> condition)
        {
            for (int n = 0; n < 60 && ReplacementActive; n++)
            {
                if (condition()) return;
                await Task.Delay(50);
            }
            throw new InvalidOperationException($"Replacement switch test failed at {step}.");
        }

        var bar = _windowStrips.Single(pair => pair.Value == null).Key;
        string key = InstalledKey(row);
        BarItem? FindButton() => bar.Apps.FirstOrDefault(button => (string)button.Tag == key);
        async Task Click(BarItem button, string step, Func<bool> before, Func<bool> after)
        {
            bool clicked = false;
            void Invoked(object sender, RoutedEventArgs args) => clicked = true;
            button.Click += Invoked;
            try
            {
                await WaitFor(step + " focus", before);
                if (!CommandBar.TaskbarProbe.ClickGuestButton(button, _taskbar, () =>
                    ReplacementActive && ReplacementTrayRunning && IsInstalledTarget(row) &&
                    (button == CalcButton || button == FindButton()) && before()))
                    throw new InvalidOperationException($"Replacement taskbar click blocked at {step}.");
                await WaitFor(step, () => clicked && after());
            }
            finally { button.Click -= Invoked; }
        }
        bool previous = ShellShortcuts;
        bool opened = Tool("calc") == null;
        try
        {
            ShellShortcuts = true;
            if (!ShellShortcuts) throw new InvalidOperationException("Could not register replacement shortcuts.");
            _primaryReveal?.Reveal();
            await WaitFor("taskbar hit testing", () => FindButton() is { } button &&
                CommandBar.TaskbarProbe.Reachable(button, _taskbar));
            var native = FindButton() ?? throw new InvalidOperationException("Lost Character Map button.");
            bool Reordered() => bar.Apps.IndexOf(native)+1==bar.Apps.IndexOf(CalcButton);
            if (bar.Apps.IndexOf(native)<=bar.Apps.IndexOf(CalcButton))
                throw new InvalidOperationException("Unexpected initial shell order.");
            await CommandBar.TaskbarProbe.DragGuestButtonAsync(native, CalcButton, _taskbar, () =>
                ReplacementActive && ReplacementTrayRunning && IsInstalledTarget(row) && FindButton()==native);
            RefreshWindowButtons(InstalledTargets());
            if (!Reordered() || IsIconic(row.Handle) || Tool("calc")!=null)
                throw new InvalidOperationException("Dragging an app did not preserve its visible window and new position.");
            foreach (bool pin in new[] { true, false })
            {
                var button = FindButton() ?? throw new InvalidOperationException("Lost Character Map button.");
                var menu = button.Menu()??throw new InvalidOperationException("Window menu missing.");
                menu.PlacementTarget = button.Parent;
                menu.PlacementRectangle = button.Bounds;
                try
                {
                    menu.IsOpen = true;
                    var choice = menu.Items.OfType<MenuItem>().Single(item => item.Tag as string == "pin");
                    await WaitFor("window pin context menu", () => choice.IsVisible && choice.IsEnabled);
                    choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    if (_installedPins.Contains("system:charmap") != pin || FindButton() != button || !Reordered() ||
                        _windowPins.TryGetValue("system:charmap", out var entry) && entry.Launcher.Parent != null)
                        throw new InvalidOperationException("The running app and its taskbar pin diverged.");
                }
                finally { menu.IsOpen = false; }
            }
            bool CalculatorActive() => Tool("calc") is { IsVisible: true, IsActive: true } calculator &&
                new System.Windows.Interop.WindowInteropHelper(calculator).Handle == WorkspaceWindows.Foreground;
            bool CalculatorMinimised() => Tool("calc") is { IsVisible: false, WindowState: WindowState.Minimized };
            bool CharacterMapActive() => WorkspaceWindows.Foreground == row.Handle && !IsIconic(row.Handle);
            bool CharacterMapMinimised() => IsIconic(row.Handle) && WorkspaceWindows.Foreground != row.Handle;
            // A background process cannot reliably claim foreground by calling
            // Activate. Start the test with the user's actual calculator click.
            await Click(CalcButton, "calculator launch", () => Tool("calc") == null, CalculatorActive);
            await Click(native, "taskbar activation", CalculatorActive, CharacterMapActive);
            await Click(native, "taskbar minimise", CharacterMapActive, CharacterMapMinimised);
            await Click(native, "taskbar restore", CharacterMapMinimised, CharacterMapActive);
            await Click(CalcButton, "tool activation", CharacterMapActive, CalculatorActive);
            await Click(CalcButton, "tool minimise", CalculatorActive, CalculatorMinimised);
            await Click(CalcButton, "tool restore", CalculatorMinimised, CalculatorActive);
            ShellKey(DaybreakKeyAction.Next);
            if (_switchView is not { Cycle: true, Count: >= 2 } view)
                throw new InvalidOperationException("Alt+Tab did not include the installed app and a shell tool.");
            for (int i = 0; i < view.Count && view.Target?.Key != key; i++) ShellKey(DaybreakKeyAction.Next);
            if (view.Target?.Key != key || !StillHere(view.Target))
                throw new InvalidOperationException("The Alt+Tab selection did not identify Character Map.");
            ShellKey(DaybreakKeyAction.Accept);
            await WaitFor("Alt+Tab activation", () => WorkspaceWindows.Foreground == row.Handle);

            using var session = new SnapSession(Arrangeable, ArrangeScreens, _ => { }, trial:true);
            var item = session.Windows().FirstOrDefault(item => item.Identity == key);
            if (item == null || item.Inspect() is not { State: "Normal" } before)
                throw new InvalidOperationException("Character Map missing from Arrange windows.");
            var screen = session.Screens().Single(display => display.Primary);
            // Character Map has a fixed-size dialog on some Windows builds.
            string result = await session.Apply(item, screen, "snap", before.Resizable ? SnapZone.Fill : SnapZone.Centre);
            if (!result.StartsWith("Snapped to ", StringComparison.Ordinal))
                throw new InvalidOperationException("Character Map placement failed. " + result);
            if (session.CanUndo(item)) await session.Apply(item, screen, "undo");
            if (item.Inspect() is not { } after || !WindowPlacement.Matches(after, before.Bounds, before.State))
                throw new InvalidOperationException("Character Map placement undo failed.");
        }
        finally
        {
            DismissSwitch();
            if (opened) Tool("calc")?.Close();
            ShellShortcuts = previous;
        }
    }

    // No synthetic keyboard input. The disposable worker alone verifies
    // registration, snapshot cycling and activation on its own desktop.
    internal async Task ExerciseSwitchAsync()
    {
        if (!ShellTrial.Hosted || !CanUseShellShortcuts || _apps==null || _switchButton==null)
            throw new InvalidOperationException("A supervised trial desktop is required.");
        bool original=ShellShortcuts;
        bool pinned=IsPinned("activity");
        try
        {
            TogglePin("activity");
            if (IsPinned("activity")==pinned || !_extraTools.ContainsKey("activity"))
                throw new InvalidOperationException("Taskbar pin failed.");
            OpenTool("calc");
            OpenTool("note");
            await Task.Delay(100);
            if (Targets().All(t=>t.Key!="notepad") || Tool("calc") is not { } calc ||
                Tool("note") is not { } note)
                throw new InvalidOperationException("Shell switch targets unavailable.");
            ShellShortcuts=true;
            if (!ShellShortcuts) throw new InvalidOperationException("Trial shortcuts unavailable.");
            ShellKey(DaybreakKeyAction.Next);
            if (_switchView is not { Cycle:true,Count:>=3 } chooser)
                throw new InvalidOperationException("No shell switcher.");
            int start=chooser.Selected;
            ShellKey(DaybreakKeyAction.Next);
            if (chooser.Selected==start) throw new InvalidOperationException("Shell cycle failed.");
            ShellKey(DaybreakKeyAction.Previous);
            if (chooser.Selected!=start) throw new InvalidOperationException("Reverse cycle failed.");
            ShellKey(DaybreakKeyAction.Cancel);
            if (chooser.IsVisible || _switchView!=null) throw new InvalidOperationException("Cycle didn't cancel.");
            calc.WindowState=WindowState.Minimized;
            await Task.Delay(55);
            OpenSwitcher();
            if (_switchView is not { Cycle:false } manual) throw new InvalidOperationException("Manual switcher unavailable.");
            for (int n=0;n<manual.Count && manual.Target?.Key!="calc";n++) manual.Move(false);
            if (manual.Target?.Key!="calc") throw new InvalidOperationException("Minimised calculator missing.");
            manual.Accept();
            await Task.Delay(90);
            if (!calc.IsVisible || !ReferenceEquals(calc,Tool("calc")) || calc.WindowState==WindowState.Minimized)
                throw new InvalidOperationException("Switch did not restore its target.");
            var stale=Targets().Single(t=>t.Key=="note");
            note.Close();
            SwitchTo(stale);
            if (Tool("note")!=null) throw new InvalidOperationException("Stale target reopened a tool.");
            calc.Close();
        }
        finally
        {
            DismissSwitch();
            if (IsPinned("activity")!=pinned) TogglePin("activity");
            ShellShortcuts=original;
        }
    }
}
