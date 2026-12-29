using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Daybreak;

internal sealed partial class CommandBar
{
    // Hosted VM only. The source belongs to this test and is never captured
    // to disk. Verify the live path, fallback, selection and disposal.
    private async Task ExercisePreviews()
    {
        if (!ShellTrial.Hosted || _taskbar is not { } bar || _profile.ShowRunningApps ||
            !TrialDesktop.Active(TrialDesktop.Home)) throw new InvalidOperationException("Expected hosted primary taskbar.");
        var source = new Window
        {
            ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = 322, Height = 206, Title = "Preview test", Content = new TextBlock { Text = "Sample project" }
        };
        bool enabled = bar.PreviewsEnabled;
        WindowPreview? popup = null;
        try
        {
            source.Show();
            await Task.Delay(100);
            var bounds = new WorkspaceBounds(10, 10, 322, 206);
            var example = new LiveWindow(new WindowInteropHelper(source).Handle, (uint)Environment.ProcessId,
                "Preview test", new("example", "Sample", "session", "", "display", bounds, bounds, "Normal"));
            var grouped = new SwitchGroup("example", "Sample", [example, example with { Title = "Minimised test",
                Info = example.Info with { State = "Minimized" } }], false);
            bar.PreviewsEnabled = true;
            popup = new WindowPreview(bar, bar.StartButton, grouped);
            LiveWindow? selected = null;
            popup.Selected += w => selected = w;
            if (!popup.Open()) throw new InvalidOperationException("Could not place preview group.");
            await Task.Delay(120);
            if (popup.IsActive || WorkspaceWindows.Foreground == new WindowInteropHelper(popup).Handle ||
                TaskbarProbe.Find(popup, "Switch to Preview test") is not { } card ||
                !TaskbarProbe.Reachable(card, popup) ||
                WindowPreviewThumbnail.Attach(card, example, privacy: true) != null ||
                WindowPreviewThumbnail.Attach(card, example with { ProcessId = 0 }, privacy: false) != null)
                throw new InvalidOperationException("Preview focus, visibility or privacy check failed.");
            if (DwmIsCompositionEnabled(out bool composing) == 0 && composing && popup.LiveCount != 1)
                throw new InvalidOperationException("Expected a live, compositor-backed thumbnail.");
            card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (selected != example) throw new InvalidOperationException("Preview chose the wrong window.");
            // Model a second dismissal during a native or owner-driven close.
            int closed = 0;
            popup.Closing += (sender, _) => ((WindowPreview)sender!).Dismiss();
            popup.Closed += (_, _) => closed++;
            popup.Close();
            popup.Dismiss();
            if (popup.LiveCount != 0 || closed != 1) throw new InvalidOperationException("Preview close was not idempotent.");
            popup = null;
        }
        finally
        {
            popup?.Dismiss();
            source.Close();
            bar.PreviewsEnabled = enabled;
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
}
