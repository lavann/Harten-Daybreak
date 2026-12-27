using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class WidgetBoardFace : Border
{
    internal WidgetSlot Slot { get; }
    private readonly FocusCycle? _timer;

    internal WidgetBoardFace(WidgetSlot slot, FocusCycle? timer = null, Action? changed = null)
    {
        InitializeComponent();
        Slot = slot;
        _timer = timer;
        Heading.Text = slot.Title;
        Glyph.Text = slot.Key switch
        {
            "focus" => "\uE916", "clock" => "\uE774", "week" => "\uE787",
            _ => slot.Card?.Date != null ? "\uE823" : "\uE8A1"
        };
        if (slot.Key == "focus" && timer != null)
        {
            Start.Visibility = Reset.Visibility = Visibility.Visible;
            Start.Click += (_, _) => { timer.Toggle(Environment.TickCount64); changed?.Invoke(); };
            Reset.Click += (_, _) => { timer.Reset(); changed?.Invoke(); };
        }
        Update(DateTimeOffset.Now);
    }

    internal void Update(DateTimeOffset now)
    {
        double? progress;
        switch (Slot.Key)
        {
            case "focus":
                long ticks = Environment.TickCount64;
                long left = _timer?.Left(ticks) ?? FocusCycle.Duration;
                long seconds = (left + 999) / 1000;
                Value.Text = $"{seconds / 60:00}:{seconds % 60:00}";
                progress = 1 - (double)left / FocusCycle.Duration;
                bool running = _timer?.Running(ticks) == true;
                Detail.Text = left == 0 ? "Time for a break" : running ? "In progress" :
                    left == FocusCycle.Duration ? "25 minutes of focused work" : "Paused";
                string action = left == 0 ? "Restart" : running ? "Pause" :
                    left == FocusCycle.Duration ? "Start" : "Resume";
                Start.Content = action;
                AutomationProperties.SetName(Start, action + " focus timer");
                break;
            case "clock":
                Value.Text = now.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
                Detail.Text = $"Local {now:HH:mm}   ·   {now.UtcDateTime:ddd d MMM} UTC";
                progress = now.UtcDateTime.TimeOfDay.TotalDays;
                break;
            case "week":
                int index = ((int)now.DayOfWeek + 6) % 7;
                var monday = now.Date.AddDays(-index);
                Value.Text = $"Week {ISOWeek.GetWeekOfYear(now.Date)}";
                Detail.Text = $"{monday:d MMM} – {monday.AddDays(6):d MMM}   ·   Day {index + 1} of 7";
                progress = (index + now.TimeOfDay.TotalDays) / 7;
                break;
            default:
                var card = Slot.Card!;
                Value.Text = card.Display(DateOnly.FromDateTime(now.Date));
                Value.FontSize = Value.Text.Length > 12 ? 20 : Value.Text.Length > 9 ? 24 : 30;
                Detail.Text = card.Detail;
                progress = card.Percent / 100d;
                break;
        }
        Track.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Fill.ScaleX = progress ?? 0;
        string label = $"{Heading.Text} · {Value.Text} · {Detail.Text}" +
            (Slot.Card?.Percent is { } percent ? $" · {percent}%" : "");
        AutomationProperties.SetName(this, label);
        ToolTip = label;
    }
}
