using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Daybreak;

internal sealed partial class ShellHome
{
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
