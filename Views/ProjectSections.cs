using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ProjectCentre
{
    private readonly List<(Button Button, TextBlock Number, string Name)> _filters = [];
    private ProjectAgents? _summary;
    private int _filter;

    private static TextBlock Line(string text, Brush color, double size = 13, bool strong = false) => new()
    {
        Text = text.ReplaceLineEndings(" ").Trim(), Foreground = color, FontSize = size,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19, Foreground = Theme.Muted
    };

    private static void Right(DockPanel host, FrameworkElement item)
    {
        DockPanel.SetDock(item, Dock.Right);
        item.Margin = new Thickness(10, 0, 0, 0);
        host.Children.Add(item);
    }

    private Button Row(string title, string? subtitle, string? tag, Brush color, Action? action, string tip)
    {
        var dock = new DockPanel();
        if (tag != null) Right(dock, Line(tag, color, 12, true));
        var stack = new StackPanel();
        stack.Children.Add(Line(title, Theme.Ink, 13, true));
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var detail = Line(subtitle, Theme.Muted, 12);
            detail.Margin = new Thickness(0, 2, 0, 0);
            stack.Children.Add(detail);
        }
        dock.Children.Add(stack);
        var row = new Button
        {
            Content = dock, Style = (Style)FindResource("Flat"), Padding = new Thickness(7, 6, 7, 6),
            Margin = new Thickness(0, 1, 0, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = tip, Focusable = action != null, Cursor = action == null ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand
        };
        AutomationProperties.SetName(row, $"{title} {subtitle} {tag}".Trim());
        if (action != null) row.Click += (_, _) => action();
        return row;
    }

    private void BuildFilters()
    {
        foreach (var title in new[] { "Linked agents", "Active", "Waiting", "Idle", "Needs attention" })
        {
            int index = _filters.Count;
            var number = Line("0", index == 1 ? Theme.Positive : index is 2 or 4 ? Theme.Warning : Theme.Ink, 23, true);
            var label = Line(title, Theme.Muted, 12, true);
            var button = new Button
            {
                Style = (Style)FindResource("Flat"), Padding = new Thickness(13, 7, 6, 8),
                Content = new StackPanel { Children = { number, label } },
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = index == 4 ? "Linked agents with decisions, errors or reports. Active agents can still need attention."
                    : "Filter the agent list"
            };
            button.Click += (_, _) => { _filter = index; DrawAgents(); AgentScroll.ScrollToTop(); };
            _filters.Add((button, number, title));
            Metrics.Children.Add(button);
        }
    }

    internal void PresentProject(ProjectSource project, ProjectJournal? journal)
    {
        bool changed = _viewKey != project.Key;
        _viewKey = project.Key;
        _selected = project;
        _journal = journal;
        var data = _context();
        if (data.Settings.PulsePrivate) return;
        _summary = null;
        if (changed) { _filter = 0; Page.ScrollToTop(); AgentScroll.ScrollToTop(); }
        ProjectHeader.Visibility = Page.Visibility = Visibility.Visible;
        Empty.Visibility = Visibility.Collapsed;
        ProjectName.Text = project.Name;
        Pick.ToolTip = project.Name + "\nChoose project · Ctrl+P";
        AutomationProperties.SetName(Pick, "Choose project · " + project.Name);
        Restore.Content = project.Layout == null ? "Open folder" :
            project.Layout.ProjectItems.Length > 0 ? "Review and open…" : "Restore workspace";
        Link.Visibility = project.Layout == null ? Visibility.Collapsed : Visibility.Visible;
        Edit.IsEnabled = EditRepos.IsEnabled = EditJournal.IsEnabled = journal != null;
        UpdateAgents(data);
        Note.Text = journal == null ? "Project journal unavailable." : string.IsNullOrWhiteSpace(journal.Note)
            ? "No project note yet." : journal.Note;
        Note.Foreground = string.IsNullOrWhiteSpace(journal?.Note) ? Theme.Muted : Theme.Ink;
        ReminderRows.Children.Clear();
        if (journal != null)
        {
            foreach (var reminder in journal.Reminders.Take(4))
            {
                var line = Line("○   " + reminder, Theme.Ink);
                line.Margin = new Thickness(0, 4, 0, 0);
                line.ToolTip = reminder;
                ReminderRows.Children.Add(line);
            }
            if (journal.Reminders.Length > 4)
                ReminderRows.Children.Add(Hint($"+ {journal.Reminders.Length - 4} more · Edit to see all"));
            else if (journal.Reminders.Length == 0) ReminderRows.Children.Add(Hint("No reminders."));
        }
        AppRows.Children.Clear();
        bool layout = project.Layout is { Windows.Length: > 0 };
        AppRows.Children.Add(Hint(layout ? "Matching open windows…" : "No saved application windows for this project."));
        SampleTime.Text = "";
        _roots = project.Directories(journal ?? new ProjectJournal("", [], []));
        Folders.Children.Clear();
        FileRows.Children.Clear();
        RepoRows.Children.Clear();
        RecentTitle.Visibility = _roots.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_roots.Length == 0)
        {
            RepoRows.Children.Add(Hint("Link a Git folder to see its branch, outstanding changes and recent commits."));
            Folders.Children.Add(Hint("No project folders linked. Use Edit project to add one."));
        }
        else
        {
            foreach (var folder in _roots)
                Folders.Children.Add(Row(Path.GetFileName(folder), folder, "Open ↗", Theme.Accent, () => OpenFolder(folder), folder));
            RepoRows.Children.Add(Hint("Checking local repositories…"));
            FileRows.Children.Add(Hint("Reading modification dates…"));
        }
    }

    private string? _viewKey;

    private void UpdateAgents(ProjectContext context)
    {
        if (_selected == null || context.Settings.PulsePrivate) return;
        string state = _selected.Layout == null ? "Project folder" :
            context.CurrentId == _selected.Id ? "Current workspace" : "Saved workspace";
        Context.Text = $"{state}   ·   Linked profile  {(_selected.Linked?.Name ?? "None")}   ·   Active profile  {context.Active?.Name ?? "Default"}";
        Context.ToolTip = Context.Text;
        var next = ProjectActivity.Agents(_selected.Agents, context.Pulse, context.Attention, false);
        AgentIssue.Text = context.Pulse.Error != null && next.Linked != 0 ? "Agent Pulse is unavailable." :
            next.Unavailable > 0 ? $"{next.Unavailable} linked agents are stale or unavailable." : "";
        AgentIssue.Visibility = AgentIssue.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_summary != null && _summary.Linked == next.Linked && _summary.Rows.SequenceEqual(next.Rows) &&
            _summary.AttentionIds.SetEquals(next.AttentionIds)) return;
        if (AgentRows.IsMouseCaptureWithin) return;
        _summary = next;
        DrawAgents();
    }

    private void DrawAgents()
    {
        if (_summary is not { } data) return;
        int[] counts = [data.Linked, data.Active, data.Waiting, data.Idle, data.Attention];
        for (int i = 0; i < counts.Length; i++)
        {
            var (button, number, name) = _filters[i];
            number.Text = counts[i].ToString("N0");
            button.Background = _filter == i ? Theme.Hover : Brushes.Transparent;
            AutomationProperties.SetItemStatus(button, _filter == i ? "Selected" : "");
            AutomationProperties.SetName(button, $"{counts[i]} {name}");
        }
        AgentRows.Children.Clear();
        var rows = data.Rows.Where(a => _filter switch
        {
            1 => a.Status == "Active", 2 => a.Status == "Waiting", 3 => a.Status == "Idle",
            4 => data.AttentionIds.Contains(a.Id), _ => true
        }).OrderByDescending(a => data.AttentionIds.Contains(a.Id)).ThenByDescending(a => a.Status == "Active");
        foreach (var agent in rows)
        {
            bool attention = data.AttentionIds.Contains(agent.Id);
            string tag = (attention ? "●  " : "") + agent.Status + (agent.CanOpen ? "  ↗" : "");
            var color = attention ? Theme.Warning : agent.Status == "Active" ? Theme.Positive : Theme.Muted;
            void Open()
            {
                var now = _context();
                if (!now.Settings.PulsePrivate && now.Settings.PulseThreads.Contains(agent.Id) &&
                    _selected?.Agents.Contains(agent.Id) == true) CodexLink.Open(agent.Id);
            }
            AgentRows.Children.Add(Row(agent.Name, agent.Summary, tag, color, agent.CanOpen ? Open : null,
                agent.Name + (attention ? "\nNeeds attention" : "") + (agent.CanOpen ? "\nOpen in Codex" : "")));
        }
        if (AgentRows.Children.Count == 0)
            AgentRows.Children.Add(Hint(data.Linked == 0 ? "No agents linked to this project." :
                _filter == 0 ? "No linked threads available in Pulse." : "No linked agents match this filter."));
    }

    internal void PresentApplications(IReadOnlyList<ProjectApplication> applications)
    {
        AppRows.Children.Clear();
        foreach (var app in applications)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 2, 5) };
            var cpu = Line(ProcessLine.Percent(app.Cpu) + " CPU", Theme.Ink, 13, true);
            var ram = Line(app.WorkingSet is long bytes ? $"{bytes / 1048576d:N1} MiB" : "— MiB", Theme.Muted, 12);
            cpu.TextAlignment = ram.TextAlignment = TextAlignment.Right;
            Right(row, new StackPanel { Children = { cpu, ram } });
            string detail = $"{app.Open} of {app.Saved} open" +
                (app.Uncertain ? " · Unconfirmed" : app.Shared ? " · Shared host" : "");
            var title = Line(app.Name, Theme.Ink, 13, true);
            title.ToolTip = app.Name;
            row.Children.Add(new StackPanel { Children = { title, Line(detail, Theme.Muted, 12) } });
            AppRows.Children.Add(row);
        }
        SampleTime.Text = $"Window owners · {DateTime.Now:HH:mm:ss}  ·  Shared hosts counted once";
    }

    internal void PresentFolders(FolderOverview overview)
    {
        RepoRows.Children.Clear();
        FileRows.Children.Clear();
        foreach (var repo in overview.Repositories)
        {
            var block = new StackPanel { Margin = new Thickness(0, 3, 0, 8) };
            var header = new DockPanel();
            string changes = repo.Changes switch { null => "Unavailable", 0 => "Clean", 1 => "1 change", _ => $"{repo.Changes} changes" };
            Right(header, Line(changes, repo.Changes == 0 ? Theme.Positive : Theme.Warning, 12, true));
            var name = Line(Path.GetFileName(repo.Folder), Theme.Ink, 14, true);
            name.ToolTip = repo.Folder;
            header.Children.Add(name);
            block.Children.Add(header);
            var branch = Line("Branch  ·  " + repo.Branch, Theme.Accent, 13, true);
            branch.Margin = new Thickness(0, 3, 0, 5);
            block.Children.Add(branch);
            foreach (var commit in repo.Commits)
            {
                var line = Line(commit, Theme.Muted);
                line.Margin = new Thickness(0, 2, 0, 2);
                line.ToolTip = commit;
                block.Children.Add(line);
            }
            if (repo.Warning != null) block.Children.Add(Hint(repo.Warning));
            RepoRows.Children.Add(block);
        }
        if (overview.Repositories.Count == 0) RepoRows.Children.Add(Hint("No Git repository found at a linked folder root."));
        if (overview.Warning != null) RepoRows.Children.Add(Hint(overview.Warning));
        foreach (var file in overview.Recent)
        {
            string label = _roots.Length > 1 ? Path.Combine(Path.GetFileName(file.Folder), file.RelativePath) : file.RelativePath;
            FileRows.Children.Add(Row(label, null, file.Modified.ToLocalTime().ToString("dd MMM HH:mm"),
                Theme.Muted, () => OpenFolder(file.Folder, file), "Show in Daybreak Files · " + label));
        }
        if (overview.Recent.Count == 0) FileRows.Children.Add(Hint("No recent files found."));
    }
}
