using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class WorkSwitcher : UserControl
{
    internal Action<string>? Restore { get; set; }
    internal Action<string>? ApplyProfile { get; set; }
    internal Action? Undo { get; set; }
    internal Action? Reset { get; set; }
    internal Action? Manage { get; set; }
    internal Action? Projects { get; set; }
    internal Action? Dismiss { get; set; }

    private bool _private, _unavailable = true, _canUndo, _busy;
    private bool CanSwitch => !_private && !_unavailable && !_busy;

    public WorkSwitcher()
    {
        InitializeComponent();
        SetBusy(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.IsRepeat && e.Key is Key.Enter or Key.Space) e.Handled = true;
        };
    }

    internal void Update(WorkspaceStore store, string? workspaceId, WorkProfile? active,
        bool canUndo, bool privateDisplay, bool unavailable)
    {
        _private = privateDisplay;
        _unavailable = unavailable;
        _canUndo = canUndo;
        ClearRows(WorkspaceRows);
        ClearRows(ProfileRows);
        WorkspaceScroll.ScrollToTop();
        ProfileScroll.ScrollToTop();
        Lists.Visibility = UndoButton.Visibility = ProjectsButton.Visibility = ManageButton.Visibility =
            _private ? Visibility.Collapsed : Visibility.Visible;
        PrivatePanel.Visibility = _private ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceCount.Text = ProfileCount.Text = "";
        ResetButton.Content = "Default";
        AutomationProperties.SetItemStatus(ResetButton, "");
        Notice("");

        if (!_private && !_unavailable)
        {
            var profiles = store.AvailableProfiles;
            foreach (var workspace in store.Items.OrderByDescending(w => Same(w.Id, workspaceId)))
            {
                string? linked = profiles.FirstOrDefault(p => Same(p.Id, workspace.WorkProfileId))?.Name;
                string detail = linked == null ? "No linked profile" : $"Profile · {linked}";
                bool review = workspace.ProjectItems.Length > 0;
                AddRow(WorkspaceRows, workspace.Id, workspace.Name, detail, Same(workspace.Id, workspaceId), review);
            }
            foreach (var profile in profiles.OrderByDescending(p => Same(p.Id, active?.Id)))
            {
                string detail = $"Meters {profile.MeterSeconds}s  ·  Pulse {profile.PulseSeconds}s";
                if (profile.PauseWeather) detail += "  ·  Weather paused";
                int rules = profile.BackgroundApps.Length;
                if (rules > 0) detail += rules == 1 ? "  ·  1 app rule" : $"  ·  {rules} app rules";
                AddRow(ProfileRows, profile.Id, profile.Name, detail, Same(profile.Id, active?.Id));
            }
            WorkspaceCount.Text = store.Items.Length.ToString();
            ProfileCount.Text = profiles.Length.ToString();
            if (active == null)
            {
                ResetButton.Content = "✓  Default";
                AutomationProperties.SetItemStatus(ResetButton, "Active");
            }
        }

        NoWorkspaces.Visibility = WorkspaceRows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoProfiles.Visibility = ProfileRows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoWorkspaces.Text = unavailable ? "Workspace library unavailable." : "Use Manage to save your first workspace.";
        NoProfiles.Text = unavailable ? "Work profiles unavailable." : "Use Manage to create a work profile.";
        SetBusy(_busy);
    }

    internal void Notice(string text, bool warning = false)
    {
        // Callers may pass feedback containing the name of a previous selection.
        if (_private && !string.IsNullOrWhiteSpace(text))
            text = warning ? "Couldn’t confirm the change." :
                   text.StartsWith("Default settings restored", StringComparison.Ordinal) ? "Default settings restored." : "";
        Feedback.Text = text;
        Feedback.ToolTip = string.IsNullOrWhiteSpace(text) ? null : text;
        Feedback.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        Feedback.Foreground = warning ? Theme.Warning : Theme.Muted;
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        WorkspaceRows.IsEnabled = ProfileRows.IsEnabled = ManageButton.IsEnabled = ProjectsButton.IsEnabled = CanSwitch;
        UndoButton.IsEnabled = CanSwitch && _canUndo;
        ResetButton.IsEnabled = DismissButton.IsEnabled = !busy;
    }

    internal void FocusFirst()
    {
        if (_busy) return;
        var target = WorkspaceRows.Children.OfType<Button>().FirstOrDefault() ??
                     ProfileRows.Children.OfType<Button>().FirstOrDefault() ??
                     (CanSwitch ? ManageButton : DismissButton);
        target.Focus();
    }

    internal void FocusProfile(string? id)
    {
        if (_busy) return;
        var target = id == null ? ResetButton : ProfileRows.Children.OfType<Button>()
            .FirstOrDefault(button => button.Tag is string key && Same(key, id));
        if (target is not { IsEnabled: true }) target = DismissButton;
        target.Focus();
        target.BringIntoView();
    }

    private static bool Same(string left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private void ClearRows(Panel panel)
    {
        // Detach the old actions and remove labels, including accessible names,
        // even when a button previously had keyboard focus or mouse capture.
        foreach (Button row in panel.Children)
        {
            row.Click -= RowClick;
            row.IsEnabled = false;
            row.Content = row.Tag = row.ToolTip = null;
            AutomationProperties.SetName(row, "");
            AutomationProperties.SetItemStatus(row, "");
        }
        panel.Children.Clear();
    }

    private void AddRow(Panel parent, string id, string name, string detail, bool selected, bool review = false)
    {
        bool workspace = parent == WorkspaceRows;
        string action = workspace ? review ? "Review and open workspace" : "Restore workspace" : "Apply work profile";
        string badge = selected ? workspace ? "Current" : "Active" : "";
        string hint = $"{action} · {name}\n{detail}";
        var status = new TextBlock
        {
            Text = selected ? badge : review ? "Review…" : "\uE76C",
            FontFamily = selected || review ? FontFamily : new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = selected || review ? 12 : 11, FontWeight = FontWeights.SemiBold,
            Foreground = selected || review ? Theme.Accent : Theme.Muted,
            VerticalAlignment = selected ? VerticalAlignment.Top : VerticalAlignment.Center,
            Margin = new Thickness(8, selected ? 2 : 0, 0, 0)
        };
        DockPanel.SetDock(status, Dock.Right);
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock
        {
            Text = name, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Theme.Ink,
            TextWrapping = selected ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = selected ? TextTrimming.None : TextTrimming.CharacterEllipsis
        });
        labels.Children.Add(new TextBlock
        {
            Text = detail, Margin = new Thickness(0, 1, 0, 0), FontSize = 12, Foreground = Theme.Muted,
            TextWrapping = selected && workspace ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = selected && workspace ? TextTrimming.None : TextTrimming.CharacterEllipsis
        });
        var row = new Button
        {
            Content = new DockPanel { Children = { status, labels } },
            Tag = id, ToolTip = hint, TabIndex = workspace ? 0 : 2,
            Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(0, 1, 0, 1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = selected ? Theme.Hover : Brushes.Transparent,
            Style = TryFindResource("Flat") as Style
        };
        AutomationProperties.SetName(row, $"{action} {name}. {detail}");
        AutomationProperties.SetItemStatus(row, badge);
        row.Click += RowClick;
        parent.Children.Add(row);
    }

    private void RowClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!CanSwitch || sender is not Button { Tag: string id, IsEnabled: true } row) return;
        if (row.Parent == WorkspaceRows) Restore?.Invoke(id);
        else if (row.Parent == ProfileRows) ApplyProfile?.Invoke(id);
    }

    private void UndoClick(object sender, RoutedEventArgs e) { if (CanSwitch && _canUndo) Undo?.Invoke(); }
    private void ResetClick(object sender, RoutedEventArgs e) { if (!_busy) Reset?.Invoke(); }
    private void ManageClick(object sender, RoutedEventArgs e) { if (CanSwitch) Manage?.Invoke(); }
    private void ProjectsClick(object sender, RoutedEventArgs e) { if (CanSwitch) Projects?.Invoke(); }
    private void DismissClick(object sender, RoutedEventArgs e) { if (!_busy) Dismiss?.Invoke(); }
}
