using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class WorkspaceEditor : Window
{
    private readonly List<(WorkspaceWindow Window, CheckBox Include)> _choices = new();
    private readonly TextBox _name = new()
    {
        MaxLength = 80, TabIndex = 0, Foreground = Theme.Ink, CaretBrush = Theme.Ink, SelectionBrush = Theme.Accent,
        Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(9, 8, 9, 8)
    };
    private readonly TextBlock _count = Text("", Theme.Muted);
    private readonly TextBlock _matches = Text("", Theme.Muted, 13);
    private readonly CheckBox _reopen = new()
    {
        Content = "Reopen missing apps when possible", Foreground = Theme.Ink, FontWeight = FontWeights.SemiBold,
        VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, TabIndex = 4
    };
    private readonly Button _all = Link("Select all");
    private readonly Button _none = Link("Select none");
    private readonly Button _save;
    private readonly string _id;
    private readonly DateTimeOffset? _originalCapture;
    private bool _selecting;
    private readonly Dictionary<string,string> _chrome;
    private readonly bool _privacy;
    private string[] _agentIds;
    private string? _openThreadId;
    private WorkspaceTarget[] _items;
    private string? _workProfileId;

    internal Workspace? Result { get; private set; }
    internal Func<string, bool>? NameInUse { get; set; }

    internal WorkspaceEditor(Window owner, IReadOnlyList<LiveWindow> windows, Workspace? existing, bool recapture,
        bool privacy, IReadOnlyList<ThreadChoice>? agents = null, IReadOnlyList<StartPlace>? places = null,
        IReadOnlyList<WorkProfile>? profiles = null)
    {
        _privacy = privacy;
        _workProfileId = existing?.WorkProfileId;
        _agentIds = existing?.AgentIds.ToArray() ?? [];
        _openThreadId = existing?.OpenThreadId;
        _items = existing?.ProjectItems.ToArray() ?? [];
        ThreadChoice[] available = privacy || agents == null ? [] :
            agents.Where(a => AgentProviders.ValidId(a.Id)).DistinctBy(a => a.Id).ToArray();
        bool showAgents = available.Length != 0 || _agentIds.Length != 0;
        bool update = existing != null && recapture;
        bool edit = existing != null && !recapture;
        bool hasChrome = edit ? existing!.Windows.Any(w => w.App == ChromeProfiles.Browser) :
            windows.Any(w => w.Info.App == ChromeProfiles.Browser);
        _chrome = hasChrome ? ChromeProfiles.Discover(AppCatalog.ChromeModels()) : new();
        _id = existing?.Id ?? Guid.NewGuid().ToString("D");
        _originalCapture = edit ? existing!.Saved : null;
        Title = "Workspaces · Daybreak Start";
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(556, SystemParameters.WorkArea.Width);
        Height = Math.Min(showAgents ? 798 : 740, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(420, Width);
        double minimum = (showAgents ? 670 : 610) + (!privacy && profiles != null ? 64 : 0);
        MinHeight = Math.Min(minimum, Height);
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        var footer = new DockPanel();
        var cancel = ActionButton("Cancel");
        cancel.TabIndex = 6;
        cancel.IsCancel = true;
        _save = ActionButton(update ? "Replace layout" : edit ? "Save changes" : "Save workspace", true);
        _save.Margin = new Thickness(8, 0, 0, 0);
        _save.TabIndex = 7;
        // A replacement requires explicit activation, including from the keyboard.
        _save.IsDefault = existing == null;
        _save.Click += (_, _) => Save();
        Place(footer, _save, Dock.Right);
        Place(footer, cancel, Dock.Right);
        _count.VerticalAlignment = VerticalAlignment.Center;
        _count.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        footer.Children.Add(_count);
        Place(root, new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 14, 22, 14), Child = footer
        }, Dock.Bottom);

        var top = new StackPanel();
        top.Children.Add(Text(update ? "Update from current windows" : edit ? "Edit workspace" : "Save workspace",
            Theme.Ink, 23, true));
        var description = Hint(update ? "Replacing this layout removes the previous selection and positions."
            : edit ? "Rename this workspace or untick windows to remove them from the saved layout."
            : "Choose windows to restore or add project items without a layout.");
        if (update) description.Foreground = Theme.Warning;
        top.Children.Add(description);
        var label = Text("Workspace name", Theme.Ink, 14, true);
        label.Margin = new Thickness(0, 13, 0, 6);
        top.Children.Add(label);
        AutomationProperties.SetName(_name, label.Text);
        _name.Text = existing?.Name ?? "";
        var nameBox = Frame(_name);
        _name.IsKeyboardFocusedChanged += (_, _) => nameBox.BorderBrush = _name.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        top.Children.Add(nameBox);
        var toolbar = new DockPanel { Margin = new Thickness(0, 10, 0, 6) };
        _all.TabIndex = 1;
        _none.TabIndex = 2;
        Place(toolbar, _none, Dock.Right);
        Place(toolbar, _all, Dock.Right);
        var heading = Text(edit ? "Saved windows" : "Current windows", Theme.Ink, 14, true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(heading);
        top.Children.Add(toolbar);

        var options = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        _reopen.IsChecked = existing?.Reopen ?? false;
        options.Children.Add(_reopen);
        _matches.TextWrapping = TextWrapping.Wrap;
        _matches.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(_matches);
        if (privacy) options.Children.Add(Hint("Private display hides window titles and disables project items. Saved items are kept."));
        else options.Children.Add(ProjectOptions(places ?? []));
        if (!privacy && profiles != null) options.Children.Add(ProfileOptions(profiles));
        if (showAgents) options.Children.Add(AgentOptions(available));

        // A saved workspace never needs a live caption. Only the stored window records
        // are carried into Result, even when live titles are visible for selection.
        var list = new StackPanel();
        if (edit)
        {
            foreach (var item in existing!.Windows) AddRow(list, item, null);
        }
        else
        {
            foreach (var item in windows) AddRow(list, item.Info, privacy ? null : item.Title);
        }
        if (_choices.Count == 0)
        {
            var empty = Hint(edit ? "No saved windows. Choose Update from current windows to add a layout."
                : "No app windows found. You can still add project items.");
            empty.TextAlignment = TextAlignment.Center;
            empty.Margin = new Thickness(26, 12, 26, 12);
            list.Children.Add(empty);
            list.VerticalAlignment = VerticalAlignment.Center;
        }
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly, Focusable = false
        };
        AutomationProperties.SetName(scroll, heading.Text);
        var margin = new Thickness(22, 15, 22, 16);
        list.Margin = new Thickness(4);
        if (Height < minimum)
        {
            // A short work area needs one scroll region for the entire form.
            scroll.Content = new StackPanel { Margin = margin, Children = { top, Frame(list), options } };
            root.Children.Add(scroll);
        }
        else
        {
            var body = new DockPanel { Margin = margin };
            Place(body, top, Dock.Top);
            Place(body, options, Dock.Bottom);
            scroll.Content = list;
            body.Children.Add(Frame(scroll));
            root.Children.Add(body);
        }
        _all.Click += (_, _) => SelectAll(true);
        _none.Click += (_, _) => SelectAll(false);
        _name.TextChanged += (_, _) => Refresh();
        Refresh();
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private DockPanel ProfileOptions(IReadOnlyList<WorkProfile> profiles)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var button = ActionButton("Choose");
        button.TabIndex = 5;
        AutomationProperties.SetName(button, "Choose automatic work profile");
        Place(panel, button, Dock.Right);
        var summary = Hint("");
        summary.Margin = new Thickness(0, 3, 10, 0);
        summary.MaxHeight = 39;
        panel.Children.Add(new StackPanel { Children = { Text("Work profile", Theme.Ink, 14, true), summary } });
        void Select(WorkProfile? profile)
        {
            _workProfileId = profile?.Id;
            button.Content = profile == null ? "Choose" : "Change";
            summary.Text = profile == null ? "Keep the active profile on restore." : $"Apply {profile.Name} on restore.";
            summary.ToolTip = profile == null ? summary.Text : WorkProfilesWindow.Summary(profile);
        }
        Select(profiles.FirstOrDefault(p => string.Equals(p.Id, _workProfileId, StringComparison.OrdinalIgnoreCase)));
        button.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = button, Background = Theme.Card, Foreground = Theme.Ink };
            void Option(WorkProfile? profile)
            {
                var option = new MenuItem { Header = new TextBlock { Text = profile?.Name ?? "No linked profile" },
                    IsChecked = _workProfileId == profile?.Id, ToolTip = profile == null ? "Keep the current settings" : WorkProfilesWindow.Summary(profile) };
                option.Click += (_, _) =>
                {
                    if (profile is { BackgroundApps.Length: > 0 } &&
                        MessageBox.Show(this, "Lower eligible background apps to Below normal on successful restores?\n\n" +
                            string.Join(", ", profile.BackgroundApps.Select(a => a.Name)), "Link work profile",
                            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    Select(profile);
                };
                menu.Items.Add(option);
            }
            Option(null);
            foreach (var profile in profiles) Option(profile);
            menu.IsOpen = true;
        };
        return panel;
    }

    private DockPanel ProjectOptions(IReadOnlyList<StartPlace> places)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var button = ActionButton("Add items");
        button.TabIndex = 5;
        Place(panel, button, Dock.Right);
        var summary = Hint("");
        summary.Margin = new Thickness(0, 1, 8, 0);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        panel.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Children = { Text("Project items", Theme.Ink, 14, true), summary } });
        void Describe()
        {
            button.Content = _items.Length == 0 ? "Add items" : "Edit items";
            summary.Text = _items.Length == 0 ? "Add websites, folders and terminals." :
                ProjectLaunch.Describe(_items);
        }
        Describe();
        button.Click += (_, _) =>
        {
            var chrome = ChromeProfiles.Discover(AppCatalog.ChromeModels());
            var editor = new ProjectItemsEditor(this, _items, chrome, places);
            if (editor.ShowDialog() != true) return;
            _items = editor.Result;
            Describe();
            Refresh();
        };
        return panel;
    }

    private DockPanel AgentOptions(IReadOnlyList<ThreadChoice> available)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 13, 0, 0) };
        var button = ActionButton("Choose agents");
        button.TabIndex = 5;
        Place(panel, button, Dock.Right);
        var heading = Text("Agents", Theme.Ink, 14, true);
        var summary = Hint("");
        summary.Margin = new Thickness(0, 1, 8, 0);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        panel.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, summary } });
        void Describe()
        {
            button.Content = _agentIds.Length == 0 ? "Choose agents" : "Edit links";
            int missing = _agentIds.Count(id => !available.Any(a => a.Id == id));
            summary.Text = _privacy ? $"{_agentIds.Length} linked · Private display"
                : _agentIds.Length == 0 ? "Optionally focus Agent Pulse on restore."
                : $"{_agentIds.Length} linked" + (missing > 0 ? $" · {missing} unavailable" : "") +
                    (_openThreadId != null ? " · 1 Codex link" : "");
        }
        Describe();
        button.Click += (_, _) =>
        {
            var picker = new WorkspaceAgentPicker(this, available, _agentIds, _openThreadId, _privacy);
            if (picker.ShowDialog() != true) return;
            _agentIds = picker.Selected;
            _openThreadId = picker.OpenThreadId;
            Describe();
        };
        return panel;
    }

    private void AddRow(StackPanel list, WorkspaceWindow window, string? title)
    {
        const string prefix = @"\\.\DISPLAY";
        string display = window.Device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? "Display " + window.Device[prefix.Length..] : window.Device;
        if (string.IsNullOrWhiteSpace(display)) display = "Display unknown";
        string state = window.State switch { "Maximized" => "Maximised", "Minimized" => "Minimised", _ => "Normal" };
        string size = $"{window.Bounds.Width} × {window.Bounds.Height}";
        string caption = title?.ReplaceLineEndings(" ").Replace('\t', ' ').Trim() ?? "";
        if (caption == window.App) caption = "";
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bool chrome = window.App == ChromeProfiles.Browser;
        string? profile = chrome ? _chrome.GetValueOrDefault(window.AppKey) : null;
        string app = profile != null && !_privacy ? $"{window.App} · {profile}" : window.App;
        info.Children.Add(Text(app, Theme.Ink, 14, true));
        if (caption.Length > 0) info.Children.Add(Text(caption, Theme.Muted, 13));
        var details = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        var monitor = Text(display, Theme.Ink, 13);
        monitor.TextAlignment = TextAlignment.Right;
        var dimensions = Text($"{size}  ·  {state}", Theme.Muted, 12);
        dimensions.TextAlignment = TextAlignment.Right;
        details.Children.Add(monitor);
        details.Children.Add(dimensions);
        var content = new DockPanel { Margin = new Thickness(8, 0, 0, 0) };
        Place(content, details, Dock.Right);
        content.Children.Add(info);
        var include = new CheckBox
        {
            IsChecked = true, Content = content, TabIndex = 3, Cursor = Cursors.Hand, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Foreground = Theme.Ink
        };
        string name = caption.Length > 0 ? $"{app}, {caption}" : app;
        string mapping = profile != null ? "Opens this Chrome profile with a blank tab" :
            chrome || window.CatalogId == null ? "Existing windows only" : "Windows catalogue match";
        AutomationProperties.SetName(include, $"{name}, {display}, {size}, {state}");
        AutomationProperties.SetHelpText(include, mapping);
        include.ToolTip = $"{name}\n{display} · {size} · {state}\n{mapping}";
        var frame = new Border
        {
            Background = Theme.Card, CornerRadius = new CornerRadius(6), Child = include,
            Padding = new Thickness(8, 7, 8, 7), BorderThickness = new Thickness(1)
        };
        void Highlight()
        {
            frame.Background = include.IsMouseOver || include.IsKeyboardFocused ? Theme.Hover : Theme.Card;
            frame.BorderBrush = include.IsKeyboardFocused ? Theme.Accent : Brushes.Transparent;
        }
        include.MouseEnter += (_, _) => Highlight();
        include.MouseLeave += (_, _) => Highlight();
        include.IsKeyboardFocusedChanged += (_, _) => Highlight();
        include.Checked += (_, _) => Refresh();
        include.Unchecked += (_, _) => Refresh();
        _choices.Add((window, include));
        list.Children.Add(frame);
    }

    private void SelectAll(bool selected)
    {
        _selecting = true;
        foreach (var choice in _choices) choice.Include.IsChecked = selected;
        _selecting = false;
        Refresh();
    }

    private void Refresh()
    {
        if (_selecting) return;
        int selected = _choices.Count(x => x.Include.IsChecked == true);
        int chrome = _choices.Count(x => x.Include.IsChecked == true && x.Window.App == ChromeProfiles.Browser &&
            _chrome.ContainsKey(x.Window.AppKey));
        int mapped = chrome + _choices.Count(x => x.Include.IsChecked == true &&
            x.Window.App != ChromeProfiles.Browser && x.Window.CatalogId != null);
        _count.Text = $"{selected} of {_choices.Count} selected";
        _all.IsEnabled = selected < _choices.Count;
        _none.IsEnabled = selected > 0;
        string name = _name.Text.Trim();
        _save.IsEnabled = selected <= 256 && (selected > 0 || _items.Length > 0) &&
            name.Length is > 0 and <= 80 && !name.Any(char.IsControl);
        _reopen.IsEnabled = mapped > 0;
        _reopen.Foreground = mapped > 0 ? Theme.Ink : Theme.Muted;
        _matches.Foreground = selected > 256 || name.Any(char.IsControl) ? Theme.Warning : Theme.Muted;
        _matches.Text = selected > 256 ? "Choose up to 256 windows for one workspace."
            : name.Any(char.IsControl) ? "Remove line breaks and control characters from the workspace name."
            : selected == 0 && _items.Length > 0 ? "This project will open without moving windows."
            : selected == 0 ? _privacy ? "Choose at least one window." : "Choose a window or add project items."
            : chrome > 0 ? $"{mapped} of {selected} can reopen. Missing Chrome profiles open blank unless you add pages."
            : selected == 1 && mapped == 1 ? "The selected window matches an app in the Windows catalogue."
            : selected == 1 ? "No match for this window in the Windows app catalogue."
            : $"The Windows app catalogue matches {mapped} of {selected} selected windows.";
    }

    private void Save()
    {
        if (!_save.IsEnabled) return;
        if (NameInUse?.Invoke(_name.Text.Trim()) == true)
        {
            _matches.Foreground = Theme.Warning;
            _matches.Text = "That name is already in use. Choose another name.";
            _name.Focus();
            _name.SelectAll();
            return;
        }
        var windows = _choices.Where(x => x.Include.IsChecked == true).Select(x => x.Window).ToArray();
        Result = new Workspace(_id, _name.Text.Trim(), _originalCapture ?? DateTimeOffset.UtcNow, windows,
            _reopen.IsEnabled && _reopen.IsChecked == true)
        {
            AgentIds = _agentIds, OpenThreadId = _openThreadId, ProjectItems = _items, WorkProfileId = _workProfileId
        };
        DialogResult = true;
    }

    private static Button ActionButton(string text, bool primary = false) => new()
    {
        Style = Application.Current.TryFindResource("Pill") as Style, Content = text, MinWidth = 82,
        Foreground = primary ? Theme.AccentInk : Theme.Ink, Background = primary ? Theme.Accent : Theme.Soft
    };

    private static Button Link(string text) => new()
    {
        Style = Application.Current.TryFindResource("Pill") as Style, Content = text,
        Padding = new Thickness(7, 6, 7, 6), FontSize = 13, Background = Brushes.Transparent, Foreground = Theme.Accent
    };

    private static TextBlock Text(string text, Brush colour, double size = 14, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = colour, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static TextBlock Hint(string text)
    {
        var block = Text(text, Theme.Muted, 13);
        block.Margin = new Thickness(0, 4, 0, 0);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static Border Frame(UIElement child) => new()
    {
        Child = child, Background = Theme.Card, CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1), BorderBrush = Theme.Line
    };

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }
}
