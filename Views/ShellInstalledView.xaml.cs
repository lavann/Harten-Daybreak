using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ShellInstalledView : Window
{
    private sealed record Row(InstalledApp App, string Label)
    {
        public AppCatalog.IconKey? AppIcon => AppCatalog.IconFor(App.Id);
    }
    private readonly HashSet<string> _pins;
    private readonly Func<InstalledApp, bool> _open;
    private readonly Action<InstalledApp, bool> _pinChanged;
    private readonly CancellationTokenSource _lifetime = new();
    private InstalledApp[] _apps = InstalledShell.SystemApps();
    private bool _loading;
    internal InstalledApp? Selection => (Results.SelectedItem as Row)?.App;

    internal ShellInstalledView(HashSet<string> pins, Func<InstalledApp, bool> open, Action<InstalledApp, bool> pinChanged)
    {
        (_pins, _open, _pinChanged) = (pins, open, pinChanged);
        InitializeComponent();
        Loaded += (_, _) => { Query.Focus(); ReadApps(false); };
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    internal void Find(string text)
    {
        Query.Text = text.Length <= Query.MaxLength ? text : text[..Query.MaxLength];
        Query.Focus();
        Query.SelectAll();
    }

    private async void ReadApps(bool refresh)
    {
        if (_loading || _lifetime.IsCancellationRequested) return;
        _loading = true;
        RefreshButton.IsEnabled = false;
        Filter(Selection?.Id);
        try
        {
            var installed = await AppCatalog.GetAsync(_lifetime.Token, refresh);
            if (_lifetime.IsCancellationRequested) return;
            var tools = InstalledShell.SystemApps();
            _apps = tools.Concat(installed.Where(app => AppCatalog.AvailableInShell(app) &&
                !tools.Any(tool => tool.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase)))).ToArray();
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            _loading = false;
            if (!_lifetime.IsCancellationRequested)
            {
                RefreshButton.IsEnabled = true;
                Filter(Selection?.Id);
            }
        }
    }

    private void Filter(string? keep = null)
    {
        string text = Query.Text.Trim();
        Hint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var matches = InstalledShell.Search(_apps, text, _pins);
        var rows = matches.Select(app => new Row(app,
            _pins.Contains(app.Id) ? "Pinned · " + app.Source : app.Source)).ToArray();
        Results.ItemsSource = rows;
        Results.SelectedItem = rows.FirstOrDefault(item => item.App.Id == keep) ?? rows.FirstOrDefault();
        if (Results.SelectedItem is { } item) Results.ScrollIntoView(item);
        Status.Text = _loading ? "Looking for installed apps…" :
            rows.Length == 0 ? "No matching apps. Try a different name or refresh the list." :
            $"{rows.Length} shown   ·   Double-click or press Enter to open   ·   Pins last this session";
    }

    private void Open(InstalledApp app)
    {
        if (!_apps.Contains(app) || _lifetime.IsCancellationRequested) return;
        Status.Text = _open(app) ? $"Asked Windows to open {app.Name}." :
            "Couldn’t open this app. Refresh the list or check whether it needs Windows Explorer.";
    }

    private void Toggle(InstalledApp app)
    {
        if (_lifetime.IsCancellationRequested || !_apps.Contains(app)) return;
        bool pinned = !_pins.Remove(app.Id);
        if (pinned) _pins.Add(app.Id);
        _pinChanged(app, pinned);
        Filter(app.Id);
    }

    internal void RefreshPins() => Filter(Selection?.Id);

    private void Selected(object sender, SelectionChangedEventArgs args)
    {
        OpenApp.IsEnabled = PinApp.IsEnabled = Selection != null;
        PinApp.Content = Selection is { } app && _pins.Contains(app.Id) ? "Unpin" : "Pin";
    }

    private void Choose(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left || sender is not ListBoxItem { DataContext: Row row }) return;
        args.Handled = true;
        Open(row.App);
    }

    private void Context(object sender, MouseButtonEventArgs args)
    {
        if (sender is not ListBoxItem { DataContext: Row row } item) return;
        args.Handled = true;
        item.IsSelected = true;
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open" };
        var pin = new MenuItem { Header = _pins.Contains(row.App.Id) ? "Unpin" : "Pin to taskbar for this session" };
        open.Click += (_, _) => Open(row.App);
        pin.Click += (_, _) => Toggle(row.App);
        menu.Items.Add(open);
        menu.Items.Add(pin);
        menu.PlacementTarget = item;
        menu.IsOpen = true;
    }

    private void Keys(object sender, KeyEventArgs args)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && args.Key == Key.D)
        {
            args.Handled = true;
            if (!args.IsRepeat && Selection is { } app) Toggle(app);
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (args.Key == Key.Escape) { args.Handled = true; Close(); }
            else if (args.Key == Key.F5) { args.Handled = true; ReadApps(true); }
            else if (args.Key == Key.Enter && (Query.IsFocused || Results.IsKeyboardFocusWithin))
            {
                args.Handled = true;
                if (!args.IsRepeat && Selection is { } app) Open(app);
            }
            else if (Query.IsFocused && args.Key is Key.Up or Key.Down && Results.Items.Count > 0)
            {
                args.Handled = true;
                Results.SelectedIndex = SwitchList.MoveSelection(Results.Items.Count, Results.SelectedIndex,
                    args.Key == Key.Down ? 1 : -1);
                Results.ScrollIntoView(Results.SelectedItem);
            }
        }
    }

    private void Typed(object sender, TextChangedEventArgs args) => Filter();
    private void OpenClick(object sender, RoutedEventArgs args) { if (Selection is { } app) Open(app); }
    private void PinClick(object sender, RoutedEventArgs args) { if (Selection is { } app) Toggle(app); }
    private void Refresh(object sender, RoutedEventArgs args) => ReadApps(true);
    private void Done(object sender, RoutedEventArgs args) => Close();
}
