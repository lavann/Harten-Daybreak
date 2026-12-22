using Microsoft.Win32;
using System;
using System.Collections.Generic;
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

internal sealed class ProjectItemsEditor : Window
{
    private readonly List<WorkspaceTarget> _items;
    private readonly IReadOnlyDictionary<string, string> _chrome;
    private readonly IReadOnlyList<StartPlace> _places;
    private readonly StackPanel _body = new() { Margin = new Thickness(22, 16, 22, 18) };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly, Focusable = false
    };
    private readonly TextBlock _count = Text("", Theme.Muted, 13);
    private readonly TextBlock _error = Text("", Theme.Danger, 13);
    private readonly Button _back = ActionButton("Cancel");
    private readonly Button _primary = ActionButton("Done");
    private readonly TextBox _input = new()
    {
        Foreground = Theme.Ink, CaretBrush = Theme.Ink, SelectionBrush = Theme.Accent, Background = Theme.Card,
        Padding = new Thickness(9, 8, 9, 8), BorderBrush = Theme.Line, TabIndex = 0
    };
    private int _index = -1;
    private string? _kind, _chromeKey;
    internal WorkspaceTarget[] Result { get; private set; } = [];

    internal ProjectItemsEditor(Window owner, IReadOnlyList<WorkspaceTarget> items,
        IReadOnlyDictionary<string, string> chrome, IReadOnlyList<StartPlace> places)
    {
        _items = items.ToList();
        _chrome = chrome;
        _places = places;
        Title = "Project items · Daybreak Start";
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(544, SystemParameters.WorkArea.Width);
        Height = Math.Min(572, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(395, Width);
        MinHeight = Math.Min(325, Height);
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;

        _back.TabIndex = 1;
        _back.Click += (_, _) => Back();
        _primary.TabIndex = 2;
        _primary.Background = Theme.Accent;
        _primary.Foreground = Theme.AccentInk;
        _primary.Margin = new Thickness(8, 0, 0, 0);
        _primary.Click += (_, _) => Accept();
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        var controls = new DockPanel();
        DockPanel.SetDock(_primary, Dock.Right);
        DockPanel.SetDock(_back, Dock.Right);
        controls.Children.Add(_primary);
        controls.Children.Add(_back);
        controls.Children.Add(_count);
        var footer = new Border
        {
            Child = controls, Background = Theme.Card, BorderBrush = Theme.Line,
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(22, 13, 22, 13)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        _scroll.Content = _body;
        Content = new DockPanel { Children = { footer, _scroll } };
        _input.TextChanged += (_, _) =>
        {
            _error.Visibility = Visibility.Collapsed;
            _primary.IsEnabled = !string.IsNullOrWhiteSpace(_input.Text);
        };
        _input.IsKeyboardFocusedChanged += (_, _) => _input.BorderBrush = _input.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        _input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (!e.IsRepeat) Accept();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!e.IsRepeat) Back();
        };
        ShowItems();
    }

    private void Back()
    {
        if (_kind == null) DialogResult = false;
        else ShowItems(_index);
    }

    private void ShowItems(int focus = -1)
    {
        _kind = null;
        if (_input.Parent is Panel entry) entry.Children.Remove(_input);
        _body.Children.Clear();
        _count.Text = $"{_items.Count} of {WorkspaceTarget.Limit} items";
        _back.Content = "Cancel";
        _primary.Content = "Done";
        _primary.IsEnabled = _items.Count <= WorkspaceTarget.Limit && _items.All(item => item.Valid);
        _body.Children.Add(Text("Project items", Theme.Ink, 22, true));
        _body.Children.Add(Hint("Addresses and paths are saved as plain text on this PC. Review what opens each time. Project items require Daybreak 0.9.4 or later."));
        var add = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 15, -3, 10) };
        foreach (string kind in new[] { "Web", "Folder", "Terminal" })
        {
            var button = ActionButton("+ " + TypeName(kind));
            button.Margin = new Thickness(3, 0, 3, 0);
            button.Padding = new Thickness(5, 9, 5, 9);
            button.IsEnabled = _items.Count < WorkspaceTarget.Limit;
            button.Click += (_, _) => Edit(kind, -1);
            add.Children.Add(button);
        }
        _body.Children.Add(add);
        if (_items.Count == 0) _body.Children.Add(Hint("Add a web address, a folder for File Explorer or a starting folder for a terminal."));
        Button? destination = null;
        for (int i = 0; i < _items.Count; i++)
        {
            int index = i;
            var item = _items[i];
            var row = new DockPanel();
            var remove = ActionButton("Remove");
            var edit = ActionButton("Edit");
            if (index == focus) destination = edit;
            remove.Click += (_, _) =>
            {
                _items.RemoveAt(index);
                ShowItems(Math.Min(index, _items.Count - 1));
            };
            edit.Click += (_, _) => Edit(item.Kind, index);
            foreach (var button in new[] { remove, edit })
            {
                button.FontSize = 13;
                button.Padding = new Thickness(9, 6, 9, 6);
                button.Margin = new Thickness(6, 0, 0, 0);
                AutomationProperties.SetName(button, $"{button.Content} {item.Label} {item.Value}");
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            string? profile = item.ChromeKey == null ? null : _chrome.GetValueOrDefault(item.ChromeKey);
            bool missing = item.ChromeKey != null && profile == null;
            string type = item.Label;
            if (item.Kind == "Web") type += item.ChromeKey == null ? " · Default browser" :
                missing ? " · Chrome profile unavailable" : $" · Chrome · {profile}";
            var path = Text(item.Value, Theme.Ink, 14, true);
            path.ToolTip = item.Value;
            path.TextWrapping = TextWrapping.NoWrap;
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            var details = new StackPanel { Children = { Text(type, missing ? Theme.Warning : Theme.Muted, 13), path } };
            if (missing) details.Children.Add(Text("This page will be skipped until its profile is available or you choose another browser.", Theme.Warning, 13));
            row.Children.Add(details);
            _body.Children.Add(new Border
            {
                Child = row, Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(9)
            });
        }
        if (destination != null) destination.Focus();
        else { _scroll.ScrollToTop(); ((Button)add.Children[0]).Focus(); }
    }

    private void Edit(string kind, int index)
    {
        _kind = kind;
        _index = index;
        var item = index < 0 ? null : _items[index];
        _chromeKey = item?.ChromeKey;
        _body.Children.Clear();
        _back.Content = "Discard";
        _primary.Content = item == null ? "Add item" : "Update item";
        _primary.IsEnabled = item != null;
        bool web = kind == "Web";
        _body.Children.Add(Text($"{(item == null ? "Add" : "Edit")} {TypeName(kind).ToLowerInvariant()}", Theme.Ink, 22, true));
        _body.Children.Add(Hint(web ? "Enter an HTTPS or HTTP address. Keep passwords and access tokens out of saved addresses."
            : kind == "Terminal" ? "Open Windows PowerShell in a local folder without loading a profile or running a command."
            : "Choose a local folder to open in File Explorer."));
        string label = web ? "Web address" : "Local folder";
        _body.Children.Add(Caption(label));
        AutomationProperties.SetName(_input, label);
        _input.Text = item?.Value ?? "";
        var entry = new DockPanel();
        if (!web)
        {
            var browse = ActionButton("Browse…");
            browse.Margin = new Thickness(8, 0, 0, 0);
            browse.Click += (_, _) => Browse();
            DockPanel.SetDock(browse, Dock.Right);
            entry.Children.Add(browse);
        }
        entry.Children.Add(_input);
        _body.Children.Add(entry);
        _error.Margin = new Thickness(0, 6, 0, 0);
        _error.Visibility = Visibility.Collapsed;
        _body.Children.Add(_error);
        if (web)
        {
            _body.Children.Add(Caption("Open with"));
            Browser(null, "Default browser");
            foreach (var choice in _chrome.OrderBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase))
                Browser(choice.Key, $"Chrome · {choice.Value}");
            if (_chromeKey != null && !_chrome.ContainsKey(_chromeKey))
                Browser(_chromeKey, "Chrome profile unavailable · This page will be skipped", true);
        }
        else if (_places.Count > 0)
        {
            _body.Children.Add(Caption("Use a folder from Daybreak Start"));
            foreach (var place in _places)
            {
                var button = ActionButton("");
                button.Content = Text(place.Name, Theme.Ink, 14, true);
                button.ToolTip = place.Folder;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Margin = new Thickness(0, 0, 0, 5);
                AutomationProperties.SetName(button, $"Use {place.Name}, {place.Folder}");
                button.Click += (_, _) => Fill(place.Folder);
                _body.Children.Add(button);
            }
        }
        _scroll.ScrollToTop();
        _input.Focus();
        _input.SelectAll();
    }

    private void Browser(string? key, string label, bool missing = false)
    {
        var option = new RadioButton
        {
            Content = Text(label, missing ? Theme.Warning : Theme.Ink, 14), Cursor = Cursors.Hand,
            IsChecked = _chromeKey == key, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(5, 6, 5, 6), TabIndex = 0
        };
        AutomationProperties.SetName(option, label);
        option.Checked += (_, _) => _chromeKey = key;
        _body.Children.Add(option);
    }

    private void Browse()
    {
        try
        {
            var picker = new OpenFolderDialog { Title = "Choose a local folder", AddToRecent = false, Multiselect = false };
            if (picker.ShowDialog(this) == true) Fill(picker.FolderName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            Error("Couldn’t open the folder picker. Enter a local path instead.");
        }
    }

    private void Fill(string path) { _input.Text = path; _input.Focus(); _input.SelectAll(); }

    private void Accept()
    {
        if (!_primary.IsEnabled) return;
        if (_kind == null)
        {
            Result = _items.ToArray();
            DialogResult = true;
            return;
        }
        if (!WorkspaceTarget.TryCreate(_kind, _input.Text, _chromeKey, out var target, out var error) || target == null)
        { Error(error); return; }
        if (_items.Where((_, i) => i != _index).Any(item => WorkspaceTarget.Same(item, target)))
        { Error("This item is already in the workspace."); return; }
        if (_index < 0) _items.Add(target);
        else _items[_index] = target;
        ShowItems(_index < 0 ? _items.Count - 1 : _index);
    }

    private void Error(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
        _input.Focus();
        _error.BringIntoView();
    }

    private static string TypeName(string kind) => kind == "Web" ? "Website" : kind;

    private static Button ActionButton(string label) => new()
    {
        Style = Application.Current.TryFindResource("Pill") as Style, Content = label,
        Foreground = Theme.Ink, Background = Theme.Soft, TabIndex = 0, VerticalAlignment = VerticalAlignment.Center
    };

    private static TextBlock Caption(string label) => new()
    {
        Text = label, Foreground = Theme.Ink, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6)
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text, Foreground = Theme.Muted, FontSize = 13, LineHeight = 18, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 5, 0, 0)
    };

    private static TextBlock Text(string text, Brush colour, double size, bool bold = false) => new()
    {
        Text = text, Foreground = colour, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };
}
