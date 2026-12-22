using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class WorkProfileEditor : Window
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private readonly string _id;
    private readonly HashSet<string> _names;
    private readonly WorkApp[] _saved;
    private readonly Dictionary<string, WorkApp> _selected;
    private readonly List<(string Name, CheckBox Check, Border Row)> _choices = [];
    private bool _closed, _searching;

    internal WorkProfile? Result { get; private set; }

    internal WorkProfileEditor(Window owner, WorkProfile? existing, IReadOnlyList<WorkProfile> profiles)
    {
        InitializeComponent();
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        if (Owner != null) WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        _id = existing?.Id ?? Guid.NewGuid().ToString("D");
        _names = profiles.Where(profile => !IgnoreCase.Equals(profile.Id, _id))
            .Select(profile => profile.Name.Trim()).ToHashSet(IgnoreCase);
        _saved = existing?.BackgroundApps.ToArray() ?? [];
        _selected = _saved.ToDictionary(app => app.ImageKey, IgnoreCase);
        if (existing != null)
        {
            Heading.Text = "Edit work profile";
            Intro.Text = "Your changes affect future restores of every workspace that uses this profile.";
            SaveButton.Content = "Save changes";
        }
        ProfileName.MaxLength = WorkProfile.NameLimit;
        ProfileName.Text = existing?.Name ?? "";
        SetRate(MeterRate, existing?.MeterSeconds ?? 2);
        SetRate(PulseRate, existing?.PulseSeconds ?? 5);
        PauseWeather.IsChecked = existing?.PauseWeather ?? false;

        ProfileName.TextChanged += (_, _) => ValidateName();
        Filter.TextChanged += (_, _) => FilterChoices();
        Loaded += (_, _) => { ProfileName.Focus(); ProfileName.SelectAll(); };
        Closed += (_, _) => _closed = true;
        ShowChoices(null);
        ValidateName();
    }

    private static void SetRate(Panel panel, int seconds)
    {
        foreach (var button in panel.Children.OfType<RadioButton>())
            button.IsChecked = (string)button.Tag == seconds.ToString(CultureInfo.InvariantCulture);
    }

    private static int Rate(Panel panel) => int.Parse((string)panel.Children.OfType<RadioButton>()
        .Single(button => button.IsChecked == true).Tag, CultureInfo.InvariantCulture);

    private void ValidateName()
    {
        string name = ProfileName.Text.Trim();
        string issue = _names.Contains(name) ? "That profile name is already in use." :
            name.Length > WorkProfile.NameLimit || name.Any(char.IsControl) ? "Use a single line of up to 60 characters." :
            name.Length == 0 && ProfileName.Text.Length > 0 ? "Enter a profile name." : "";
        Validation.Text = issue;
        Validation.Visibility = issue.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = !_searching && name.Length > 0 && issue.Length == 0;
    }

    private async void Discover(object sender, RoutedEventArgs e)
    {
        if (_closed || _searching) return;
        _searching = true;
        ValidateName();
        FindApps.IsEnabled = false;
        FindApps.Content = "Checking…";
        Notice.Visibility = Visibility.Collapsed;
        try
        {
            var apps = await Task.Run(WorkPriorities.Available);
            if (_closed) return;
            ShowChoices(apps);
            if (Search.Visibility == Visibility.Visible) Filter.Focus();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_closed) return;
            Notice.Text = "Couldn’t check running apps. Your selections are unchanged.";
            Notice.Visibility = Visibility.Visible;
        }
        finally
        {
            _searching = false;
            if (!_closed)
            {
                FindApps.Content = "Refresh apps";
                FindApps.IsEnabled = true;
                ValidateName();
            }
        }
    }

    private void ShowChoices(IReadOnlyList<WorkApp>? available)
    {
        // A refresh only adds candidates. Saved and newly selected rules can
        // still be kept or removed if the app has exited in the meantime.
        var running = available?.Select(app => app.ImageKey).ToHashSet(IgnoreCase);
        var apps = _saved.Concat(_selected.Values).Concat(available ?? [])
            .DistinctBy(app => app.ImageKey, IgnoreCase)
            .OrderByDescending(app => _selected.ContainsKey(app.ImageKey))
            .ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.ImageKey, IgnoreCase).ToArray();
        var names = apps.ToLookup(app => app.Name, IgnoreCase);
        _choices.Clear();
        Rows.Children.Clear();
        foreach (var app in apps)
        {
            string state = running == null ? "Saved" : running.Contains(app.ImageKey) ? "Eligible" : "Unavailable";
            string suffix = names[app.Name].Count() == 1 ? "" : ShortKey(app, names[app.Name]);
            AddChoice(app, state, suffix);
        }
        Search.Visibility = apps.Length > 6 ? Visibility.Visible : Visibility.Collapsed;
        if (Search.Visibility == Visibility.Collapsed) Filter.Clear();
        Empty.Text = available == null ? "No apps selected. You can save a profile with just the refresh settings." :
            apps.Length == 0 ? "No eligible background apps found." : "No matching apps.";
        FilterChoices();
        UpdateCount();
    }

    private static string ShortKey(WorkApp app, IEnumerable<WorkApp> sameName)
    {
        var key = app.ImageKey;
        var suffix = key[^Math.Min(6, key.Length)..];
        var matches = sameName.Where(item => item.ImageKey.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.ImageKey).OrderBy(id => id, IgnoreCase).ToList();
        return matches.Count == 1 ? suffix : $"{suffix} · {matches.IndexOf(key) + 1}";
    }

    private void AddChoice(WorkApp app, string state, string suffix)
    {
        var content = new DockPanel { Margin = new Thickness(6, 0, 0, 0) };
        var details = new TextBlock
        {
            Text = suffix.Length == 0 ? state : $"{suffix}   ·   {state}",
            FontSize = 12, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(details, Dock.Right);
        content.Children.Add(details);
        content.Children.Add(new TextBlock
        {
            Text = app.Name, Foreground = Theme.Ink, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        var check = new CheckBox
        {
            IsChecked = _selected.ContainsKey(app.ImageKey), Content = content, Cursor = Cursors.Hand,
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            TabIndex = 6, ToolTip = $"{app.Name} · {details.Text}"
        };
        AutomationProperties.SetName(check, (string)check.ToolTip);
        var row = new Border
        {
            Child = check, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 8, 9, 8)
        };
        void Highlight()
        {
            row.Background = row.IsMouseOver || row.IsKeyboardFocusWithin ? Theme.Hover :
                check.IsChecked == true ? Theme.Soft : Theme.Card;
            row.BorderBrush = row.IsKeyboardFocusWithin ? Theme.Accent : Brushes.Transparent;
            row.Opacity = check.IsEnabled ? 1 : .6;
        }
        void Changed(object sender, RoutedEventArgs e)
        {
            if (check.IsChecked == true)
            {
                if (_selected.Count >= WorkProfile.AppLimit) { check.IsChecked = false; return; }
                _selected[app.ImageKey] = app;
            }
            else _selected.Remove(app.ImageKey);
            UpdateCount();
            Highlight();
        }
        check.Checked += Changed;
        check.Unchecked += Changed;
        check.IsEnabledChanged += (_, _) => Highlight();
        row.IsKeyboardFocusWithinChanged += (_, _) => Highlight();
        row.MouseEnter += (_, _) => Highlight();
        row.MouseLeave += (_, _) => Highlight();
        Highlight();
        _choices.Add((app.Name, check, row));
        Rows.Children.Add(row);
    }

    private void FilterChoices()
    {
        string query = Filter.Text.Trim();
        Prompt.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var choice in _choices)
            choice.Row.Visibility = choice.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = _choices.Any(c => c.Row.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateCount()
    {
        int n = _selected.Count;
        Count.Text = $"{n} of {WorkProfile.AppLimit} apps selected";
        foreach (var choice in _choices)
            choice.Check.IsEnabled = choice.Check.IsChecked == true || n < WorkProfile.AppLimit;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        ValidateName();
        if (!SaveButton.IsEnabled || _closed) return;
        var profile = new WorkProfile(_id, ProfileName.Text.Trim(), Rate(MeterRate), Rate(PulseRate),
            PauseWeather.IsChecked == true, _selected.Values.ToArray());
        if (!profile.Valid)
        {
            Notice.Text = "Check the profile name and selected apps.";
            Notice.Visibility = Visibility.Visible;
            Notice.BringIntoView();
            return;
        }
        Result = profile;
        DialogResult = true;
    }
}
