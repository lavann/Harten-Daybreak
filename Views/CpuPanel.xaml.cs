using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal partial class CpuPanel : UserControl
{
    private readonly ObservableCollection<DisplayRow> _rows = new();
    internal CpuPart[] Readings { get; private set; } = [];

    public CpuPanel()
    {
        InitializeComponent();
        Areas.ItemsSource = _rows;
    }

    // Keep WPF presenters and their bars alive between samples. Sorting
    // changes the contents of each slot, without rebuilding the visual tree.
    private sealed class DisplayRow(CpuPart part) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Label => part.Label;
        public string Description => part.Description;
        public string Time => part.Time;
        public string Share => part.Share;
        public string Count => part.Count;
        public double Fraction => Math.Round(part.Fraction, 3);

        internal void Update(CpuPart next)
        {
            if (next == part) return;
            var old = part;
            part = next;
            void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            if (old.Area != next.Area) Notify(nameof(Label));
            if (old.Usage.Ticks != next.Usage.Ticks || (old.Usage.Cycles == 0) != (next.Usage.Cycles == 0))
                Notify(nameof(Time));
            if (old.Calls != next.Calls) Notify(nameof(Count));
            if (old.Share != next.Share) Notify(nameof(Share));
            if (Math.Round(old.Fraction, 3) != Fraction) Notify(nameof(Fraction));
            Notify(nameof(Description));
        }
    }

    private void Restart(object sender, RoutedEventArgs e)
    {
        DaybreakCpu.Restart();
        Refresh();
    }

    internal void Refresh() => Present(DaybreakCpu.Snapshot());

    internal void Present(CpuReport? report)
    {
        Readings = report?.Parts ?? [];
        while (_rows.Count > Readings.Length) _rows.RemoveAt(_rows.Count - 1);
        for (int i=0; i<Readings.Length; i++)
        {
            if (i == _rows.Count) _rows.Add(new DisplayRow(Readings[i]));
            else _rows[i].Update(Readings[i]);
        }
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
