using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal partial class StartupView : UserControl
{
    // Only service-provided display labels participate in filtering, tooltips
    // and accessibility. The original item stays intact for revalidation.
    private sealed class Entry(StartupItem item)
    {
        internal StartupItem Item => item;
        public string Name => item.Name;
        public string Source => item.Source;
        public string Scope => item.Scope;
        public bool? Enabled => item.Enabled;
        public string Status => Enabled switch { true => "Enabled", false => "Disabled", null => "Windows managed" };
        public string Description => $"{Name} · {Status} · {Source} · {Scope}";
        internal bool Editable => item.CanChange && Enabled.HasValue && Scope == "This user" &&
                                  !string.IsNullOrWhiteSpace(item.Id);
        public override string ToString() => Description;
    }

    private readonly SemaphoreSlim _operations = new(1, 1);
    private Entry[] _entries = [];
    private int _generation;
    private bool _busy, _confirming;

    public StartupView()
    {
        InitializeComponent();
        Query.TextChanged += (_, _) =>
        {
            Prompt.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearFilter.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Filter();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F5 || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) Refresh();
        };
        Unloaded += (_, _) => Clear();
    }

    internal void FocusSearch()
    {
        Query.Focus();
        Query.SelectAll();
    }

    internal bool ClearSearch()
    {
        if (Query.Text.Length == 0) return false;
        Query.Clear();
        Query.Focus();
        return true;
    }

    internal void Clear()
    {
        _generation++;
        _entries = [];
        Query.Clear();
        Rows.ItemsSource = null;
        Reload.IsEnabled = Rows.IsEnabled = true;
        _busy = false;
        Count.Text = "";
        Empty.Text = "Reading startup apps…";
        Empty.Visibility = Visibility.Visible;
        Notice(null);
        UpdateAction();
    }

    internal void Present(StartupSnapshot snapshot)
    {
        _generation++;
        _busy = false;
        Reload.IsEnabled = Rows.IsEnabled = true;
        _entries = snapshot.Items.Select(item => new Entry(item)).ToArray();
        Filter();
        Notice(snapshot.Warning);
    }

    private void Filter()
    {
        string query = Query.Text.Trim();
        var matches = query.Length == 0 ? _entries : _entries
            .Where(row => row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Rows.SelectedItem = null;
        Rows.ItemsSource = matches;
        if (matches.Length > 0) Rows.ScrollIntoView(matches[0]);
        Empty.Visibility = matches.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = _busy ? "Reading startup apps…" :
            _entries.Length == 0 ? "No startup apps to show." : "No matching startup apps.";
        string count = matches.Length == _entries.Length ? $"{matches.Length:N0}" : $"{matches.Length:N0} of {_entries.Length:N0}";
        Count.Text = $"{count} startup {(_entries.Length == 1 ? "app" : "apps")}  ·  {matches.Count(r => r.Enabled == true):N0} enabled";
        UpdateAction();
    }

    private void Selected(object sender, SelectionChangedEventArgs e) => UpdateAction();

    private void UpdateAction()
    {
        var row = Rows.SelectedItem as Entry;
        Toggle.IsEnabled = !_busy && row is { Editable: true };
        string verb = row?.Enabled == true ? "Disable" : "Enable";
        Toggle.Content = row is { Editable: true } ? verb + "…" : "Change…";
        Selection.Text = _busy ? "Updating startup apps…" : row == null ? "Select an app to check its startup settings." :
            row.Editable ? $"{row.Name}  ·  {row.Source}  ·  {row.Scope}" :
            row.Item.Reason ?? "Manage this entry in Windows Startup Apps.";
        Selection.ToolTip = Selection.Text;
        AutomationProperties.SetName(Toggle, row is { Editable: true }
            ? $"{verb} {row.Name} at sign-in" : "Change startup status");
    }

    private void Notice(string? text, bool success = false)
    {
        Warning.Text = text ?? "";
        Warning.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        Warning.SetResourceReference(TextBlock.ForegroundProperty, success ? "DbPositive" : "DbWarning");
    }

    internal void Refresh()
    {
        if (!_busy && !_confirming) Read();
    }

    private void ReloadClick(object sender, RoutedEventArgs e) => Refresh();
    private void ClearClick(object sender, RoutedEventArgs e) => ClearSearch();

    private void ToggleClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _confirming || !IsVisible || Rows.SelectedItem is not Entry { Editable: true } row ||
            Window.GetWindow(this) is not { IsVisible: true } owner) return;
        int generation = _generation;
        bool enable = row.Enabled == false;
        string verb = enable ? "Enable" : "Disable";
        _confirming = true;
        try
        {
            var choice = MessageBox.Show(owner,
                $"{verb} “{row.Name}” at sign-in for your account?\n\nSource · {row.Source}\n\nThis changes future sign-ins. Running apps stay open.",
                $"{verb} startup app", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (choice != MessageBoxResult.Yes || generation != _generation || !IsVisible ||
                !ReferenceEquals(Rows.SelectedItem, row)) return;
        }
        finally { _confirming = false; }
        Read(row.Item, enable);
    }

    // Keep a new tab refresh behind any previously confirmed write. Clear and
    // Present invalidate pending callbacks even if the user reopens the tab.
    private async void Read(StartupItem? change = null, bool enable = false)
    {
        int generation = ++_generation;
        _busy = true;
        Reload.IsEnabled = Rows.IsEnabled = false;
        Rows.SelectedItem = null;
        Empty.Text = "Reading startup apps…";
        Notice(null);
        UpdateAction();
        await _operations.WaitAsync();
        try
        {
            if (generation != _generation) return;
            StartupResult? result = change == null ? null : await Task.Run(() => StartupApps.SetEnabled(change, enable));
            if (generation != _generation) return;
            var snapshot = await Task.Run(StartupApps.Read);
            if (generation != _generation) return;
            Present(snapshot);
            if (result != null)
                Notice($"{result.Message} {snapshot.Warning}".Trim(), result.Success && snapshot.Warning == null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (generation == _generation)
                Present(new StartupSnapshot([], change == null
                    ? "Couldn’t read startup apps. Try Refresh or open Windows Startup Apps."
                    : "Couldn’t verify the change. Check Windows Startup Apps before trying again."));
        }
        finally { _operations.Release(); }
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (!IsVisible) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Notice("Couldn’t open Windows Startup Apps. Open Settings, then Apps and Startup.");
        }
    }
}
