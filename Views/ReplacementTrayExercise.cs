using System;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // A second packaged process calls Shell_NotifyIcon on the VM's default
    // desktop. The windowed preview and isolated trials never run this test.
    internal async Task ExerciseReplacementTrayAsync()
    {
        if (!ShellTrial.Hosted || !_replacement || !ReplacementActive || !TrialDesktop.ConsoleAvailable() ||
            WindowsTaskbar.ShellTaskbar() != 0 || _traySession?.NativeIcons is not { Running: true } host)
            throw new InvalidOperationException("Expected an independent tray in the hosted VM.");
        async Task WaitFor(string step, Func<bool> test)
        {
            for (int n = 0; n < 85 && ReplacementActive && host.Running; n++)
            {
                if (test()) return;
                await Task.Delay(60);
            }
            throw new InvalidOperationException($"Independent tray failed at {step}. " +
                $"Registered {host.Snapshot().Length}, packet {host.LastPacketSize}, {host.OrderStatus}, {host.SampleResult}.");
        }
        _traySession.Close();
        await CommandBar.ExerciseTrayClient(_traySession, host, WaitFor);
    }
}
