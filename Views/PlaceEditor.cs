using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class PlaceEditor : Window
{
    private readonly string _id;
    private string _folder;
    private readonly RadioButton _project = Option("Project");
    private readonly RadioButton _plain = Option("Folder");
    private readonly TextBox _name = new()
    {
        MaxLength = 100, Foreground = Theme.Ink, CaretBrush = Theme.Ink, Background = Brushes.Transparent,
        BorderThickness = new Thickness(0), Padding = new Thickness(9, 8, 9, 8)
    };
    private readonly TextBlock _path = Label("", Theme.Muted);
    private readonly TextBlock _error = Label("", Theme.Danger);
    private readonly Button _save = ActionButton("Save", true);
    private readonly ListBox _threads = new()
    {
        Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Theme.Ink,
        MaxHeight = 126, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(3)
    };

    internal StartPlace? Result { get; private set; }

    internal PlaceEditor(Window owner, Profile profile, PulseSnapshot snapshot, StartPlace? existing)
    {
        _id = existing?.Id ?? Guid.NewGuid().ToString("D");
        _folder = existing?.Folder ?? "";
        Title = "Daybreak Start";
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(466, SystemParameters.WorkArea.Width);
        MaxHeight = SystemParameters.WorkArea.Height;
        MinWidth = Math.Min(345, Width);
        MinHeight = Math.Min(280, MaxHeight);
        SizeToContent = SizeToContent.Height;
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        _save.IsDefault = true;
        _save.Margin = new Thickness(8, 0, 0, 0);
        _save.Click += (_, _) => Save();
        var footer = new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 14, 22, 14),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal,
                Children = { cancel, _save }
            }
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var body = new StackPanel { Margin = new Thickness(22, 16, 22, 20) };
        root.Children.Add(new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        var title = Label(existing == null ? "Add to Start" : "Edit place", Theme.Ink, 23);
        title.FontWeight = FontWeights.SemiBold;
        body.Children.Add(title);
        body.Children.Add(new UniformGrid
        {
            Rows = 1, Margin = new Thickness(0, 14, 0, 0), Children = { _project, _plain }
        });
        _project.IsChecked = existing?.Project ?? true;
        _plain.IsChecked = _project.IsChecked != true;

        body.Children.Add(Caption("Local folder"));
        var browse = ActionButton("Browse…");
        browse.Click += (_, _) => Browse();
        DockPanel.SetDock(browse, Dock.Right);
        _path.TextTrimming = TextTrimming.CharacterEllipsis;
        _path.Margin = new Thickness(10, 0, 10, 0);
        _path.VerticalAlignment = VerticalAlignment.Center;
        var location = Frame(_path);
        location.Margin = new Thickness(0, 0, 8, 0);
        body.Children.Add(new DockPanel { Children = { browse, location } });
        _error.Visibility = Visibility.Collapsed;
        _error.TextWrapping = TextWrapping.Wrap;
        _error.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        body.Children.Add(_error);

        body.Children.Add(Caption("Display name"));
        AutomationProperties.SetName(_name, "Display name");
        _name.Text = existing?.Name ?? "";
        _name.TextChanged += (_, _) => Refresh();
        body.Children.Add(Frame(_name));

        // Only selected IDs are eligible. Never retain the incoming snapshot,
        // profile or old association inside the dialog's event handlers.
        if (!profile.PulsePrivate)
        {
            var selected = profile.PulseThreads.Distinct()
                .Where(id => AgentEntry.ConversationUrl(id) != null)
                .Select(id => (Id: id, Name: snapshot.Agents.FirstOrDefault(a => a.Id == id)?.Name))
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (selected.Length > 0)
            {
                AddThread(null, "Open the folder only");
                foreach (var item in selected)
                {
                    string label = string.IsNullOrWhiteSpace(item.Name) ? $"Thread {item.Id[..8]}" : item.Name;
                    if (selected.Count(t => t.Name == item.Name) > 1 && !string.IsNullOrWhiteSpace(item.Name))
                        label += " · " + item.Id[..8];
                    AddThread(item.Id, label);
                }
                _threads.SelectedIndex = 0;
                if (existing is { Project: true, ThreadId: { } previous })
                    _threads.SelectedIndex = Array.FindIndex(selected, x => x.Id == previous) + 1;
                ScrollViewer.SetHorizontalScrollBarVisibility(_threads, ScrollBarVisibility.Disabled);
                AutomationProperties.SetName(_threads, "Optional Codex thread");
                var hint = Label("A linked thread opens in Codex alongside File Explorer.", Theme.Muted, 13);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(0, 0, 0, 8);
                var links = new StackPanel { Children = { Caption("Codex thread  ·  Optional"), hint, Frame(_threads) } };
                body.Children.Add(links);
                void ToggleLinks() => links.Visibility = _project.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                _project.Checked += (_, _) => ToggleLinks();
                _project.Unchecked += (_, _) => ToggleLinks();
                ToggleLinks();
            }
        }
        Refresh();
        Loaded += (_, _) =>
        {
            if (_folder.Length == 0) browse.Focus();
            else { _name.Focus(); _name.SelectAll(); }
            if (_threads.SelectedItem != null) _threads.ScrollIntoView(_threads.SelectedItem);
        };
    }

    private void AddThread(string? id, string label)
    {
        var name = Label(label, Theme.Ink);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var cell = new Border { Child = name, CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 5, 8, 5) };
        var item = new ListBoxItem { Tag = id, Content = cell, Template = ChoiceTemplate(typeof(ListBoxItem)) };
        AutomationProperties.SetName(item, label);
        void Highlight()
        {
            cell.Background = item.IsSelected ? Theme.Accent : item.IsMouseOver ? Theme.Hover : Theme.Card;
            name.Foreground = item.IsSelected ? Theme.AccentInk : Theme.Ink;
        }
        item.Selected += (_, _) => Highlight();
        item.Unselected += (_, _) => Highlight();
        item.MouseEnter += (_, _) => Highlight();
        item.MouseLeave += (_, _) => Highlight();
        Highlight();
        _threads.Items.Add(item);
    }

    private void Browse()
    {
        try
        {
            var picker = new OpenFolderDialog { Title = "Choose a local folder", Multiselect = false, AddToRecent = false };
            if (LocalDirectory(_folder)) picker.InitialDirectory = _folder;
            if (picker.ShowDialog(this) != true) return;
            if (!LocalDirectory(picker.FolderName)) { FolderError(); return; }
            bool useDefault = string.IsNullOrWhiteSpace(_name.Text) || _name.Text == DefaultName(_folder);
            _folder = picker.FolderName;
            if (useDefault) _name.Text = DefaultName(_folder);
            _error.Visibility = Visibility.Collapsed;
            Refresh();
            _name.Focus();
            _name.SelectAll();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            FolderError();
        }
    }

    private static string DefaultName(string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (name.Length == 0) return folder;
        return name.Length <= 100 ? name : name[..(char.IsHighSurrogate(name[99]) ? 99 : 100)];
    }

    private static bool LocalDirectory(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        try
        {
            var drive = new DriveInfo(path[..3]);
            return drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram && Directory.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private void FolderError()
    {
        _error.Text = "Choose an available folder on a local drive.";
        _error.Visibility = Visibility.Visible;
        _error.BringIntoView();
    }

    private void Refresh()
    {
        _path.Text = _folder.Length == 0 ? "Choose a folder" : _folder;
        _path.ToolTip = _folder.Length == 0 ? null : _folder;
        _save.IsEnabled = _folder.Length > 0 && !string.IsNullOrWhiteSpace(_name.Text);
    }

    private void Save()
    {
        if (!_save.IsEnabled) return;
        bool project = _project.IsChecked == true;
        string? thread = project ? (_threads.SelectedItem as ListBoxItem)?.Tag as string : null;
        var place = new StartPlace(_id, _name.Text.Trim(), _folder, project, thread);
        if (!place.Valid || !LocalDirectory(_folder)) { FolderError(); return; }
        Result = place;
        DialogResult = true;
    }

    // Native selection chrome can override the foreground contrast of a
    // chosen palette. Keep the controls' keyboard and automation behaviour.
    private static ControlTemplate ChoiceTemplate(Type type) => new(type)
    {
        VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
    };

    private static RadioButton Option(string label)
    {
        var text = Label(label, Theme.Ink);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.FontWeight = FontWeights.SemiBold;
        var box = new Border
        {
            Child = text, Height = 36, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7)
        };
        var option = new RadioButton
        {
            GroupName = "PlaceType", Content = box, Cursor = Cursors.Hand, Template = ChoiceTemplate(typeof(RadioButton)),
            Margin = label == "Project" ? new Thickness(0, 0, 4, 0) : new Thickness(4, 0, 0, 0)
        };
        AutomationProperties.SetName(option, label);
        void Highlight()
        {
            bool chosen = option.IsChecked == true;
            box.BorderBrush = chosen || option.IsKeyboardFocused ? Theme.Accent : Theme.Line;
            box.Background = chosen || option.IsMouseOver ? Theme.Hover : Theme.Card;
            text.Text = chosen ? "✓  " + label : label;
            text.Foreground = chosen ? Theme.Accent : Theme.Ink;
        }
        option.Checked += (_, _) => Highlight();
        option.Unchecked += (_, _) => Highlight();
        option.IsKeyboardFocusedChanged += (_, _) => Highlight();
        option.MouseEnter += (_, _) => Highlight();
        option.MouseLeave += (_, _) => Highlight();
        Highlight();
        return option;
    }

    private static Button ActionButton(string text, bool primary = false) => new()
    {
        Content = text, Style = Application.Current.TryFindResource("Pill") as Style, MinWidth = 84,
        Background = primary ? Theme.Accent : Theme.Soft, Foreground = primary ? Theme.AccentInk : Theme.Ink
    };

    private static Border Frame(FrameworkElement child)
    {
        var frame = new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Child = child
        };
        child.IsKeyboardFocusWithinChanged += (_, _) => frame.BorderBrush = child.IsKeyboardFocusWithin ? Theme.Accent : Theme.Line;
        return frame;
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text, Foreground = Theme.Ink, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6)
    };

    private static TextBlock Label(string text, Brush brush, double size = 14) =>
        new() { Text = text, Foreground = brush, FontSize = size };
}
