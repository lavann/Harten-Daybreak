using System;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal partial class CpuPanel : UserControl
{
    public CpuPanel() => InitializeComponent();

    private void Restart(object sender, RoutedEventArgs e)
    {
        DaybreakCpu.Restart();
        Refresh();
    }

    internal void Refresh() => Present(DaybreakCpu.Snapshot());

    internal void Present(CpuReport? report)
    {
        Areas.ItemsSource = report?.Parts;
        Warning.Visibility = report?.Partial == true ? Visibility.Visible : Visibility.Collapsed;
        if (report == null)
        {
            Period.Text = "Windows CPU counters are unavailable.";
            return;
        }
        string elapsed = report.Duration.TotalHours >= 1 ?
            $"{(int)report.Duration.TotalHours}h {report.Duration.Minutes}m" :
            $"{report.Duration.Minutes}m {report.Duration.Seconds}s";
        Period.Text = $"Main process  ·  {report.Total.Ticks / 10000d:N1} ms of CPU over {elapsed}  ·  since launch or reset";
    }
}
