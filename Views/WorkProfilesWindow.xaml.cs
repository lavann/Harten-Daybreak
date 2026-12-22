using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal partial class WorkProfilesWindow : Window
{
    private sealed record Choice(WorkProfile Profile, string Badge)
    {
        public string Name => Profile.Name;
        public string Detail => Summary(Profile);
        public string Description => $"{Name} · {Badge} · {Detail}";
    }

    private readonly WorkSession _work;
    private WorkspaceStore _store;
    private readonly Action<WorkspaceStore> _save;
    private readonly string? _workspaceId;
    private Workspace? Target => _store.Items.FirstOrDefault(w => w.Id == _workspaceId);
    private WorkProfile? SelectedProfile => (Choices.SelectedItem as Choice)?.Profile;
    internal string? Message { get; private set; }

    internal static string Summary(WorkProfile profile) =>
        $"Meters {profile.MeterSeconds}s  ·  Pulse {profile.PulseSeconds}s  ·  Weather {(profile.PauseWeather ? "paused" : "as usual")}" +
        (profile.BackgroundApps.Length > 0 ? $"  ·  {profile.BackgroundApps.Length} priority rules" : "");

    internal WorkProfilesWindow(Window owner, WorkspaceStore store, Workspace? workspace, WorkSession work,
        Action<WorkspaceStore> save)
    {
        InitializeComponent();
        _work = work;
        _store = store;
        _save = save;
        _workspaceId = workspace?.Id;
        if (owner.IsVisible) Owner = owner;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = Owner == null;
        Width = Math.Min(568, SystemParameters.WorkArea.Width);
        Height = Math.Min(572, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(430, Width);
        MinHeight = Math.Min(420, Height);
        if (workspace != null)
        {
            Heading.Text = "Link a work profile";
            Intro.Text = $"“{workspace.Name}” will apply the linked profile automatically after a successful restore. Linking makes no changes to running apps now.";
            Apply.Content = "Link profile";
            Reset.Content = "Remove link";
        }
        else
        {
            Intro.Text = "Apply a profile for this session, or use … beside a workspace to link one. Reset restores normal Daybreak updates and releases profile priority changes.";
        }
        Intro.ToolTip = Intro.Text;
        Refresh(workspace?.WorkProfileId ?? work.Active?.Id);
        Closing += (_, e) => { if (_work.Busy) e.Cancel = true; };
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Refresh(string? id)
    {
        Choice Row(WorkProfile p)
        {
            int count = _store.Items.Count(w => Same(w.WorkProfileId, p.Id));
            string badge = Target != null && Same(Target.WorkProfileId, p.Id) ? "Linked" :
                Same(_work.Active?.Id, p.Id) ? "Active" : count > 0 ? $"{count} linked" : "";
            return new(p, badge);
        }
        var rows = _store.AvailableProfiles.Select(Row).ToArray();
        Choices.ItemsSource = rows;
        Choices.SelectedItem = rows.FirstOrDefault(r => Same(r.Profile.Id, id)) ?? rows.FirstOrDefault();
        if (Choices.SelectedItem != null) Choices.ScrollIntoView(Choices.SelectedItem);
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NewProfile.IsEnabled = rows.Length < WorkProfile.Limit;
        Reset.IsEnabled = Target != null ? Target.WorkProfileId != null : _work.Active != null || _work.Pending > 0;
        Describe();
        Report(Message ?? (_work.Pending > 0 ? "Some priority changes are pending. Use Reset to retry." :
            _work.Active == null ? "Active now · Default settings" : $"Active now · {_work.Active.Name}"));
    }

    private void Selected(object sender, SelectionChangedEventArgs e) => Describe();

    private void Describe()
    {
        var profile = SelectedProfile;
        Edit.IsEnabled = Delete.IsEnabled = profile != null;
        Apply.IsEnabled = profile != null && (Target == null || !Same(Target.WorkProfileId, profile.Id));
        Rules.Text = profile == null ? "" : profile.BackgroundApps.Length == 0 ?
            "No background priority changes." : "Lower priority · " + string.Join(", ", profile.BackgroundApps.Select(a => a.Name));
        Rules.ToolTip = Rules.Text;
    }

    private void Report(string text, bool error = false)
    {
        Notice.Text = text;
        Notice.ToolTip = text;
        Notice.Foreground = error ? Theme.Warning : Theme.Muted;
    }

    private bool Save(Func<WorkspaceStore> update)
    {
        try
        {
            var changed = update();
            _save(changed);
            _store = changed;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidDataException)
        {
            Report("Couldn’t save work profiles. Check the workspace library.", true);
            return false;
        }
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        var current = sender == NewProfile ? null : SelectedProfile;
        if (current == null && sender != NewProfile) return;
        var dialog = new WorkProfileEditor(this, current, _store.AvailableProfiles);
        if (dialog.ShowDialog() != true || dialog.Result is not { } result || !Save(() => _store.PutProfile(result))) return;
        Message = Same(result.Id, _work.Active?.Id) || Same(result.Id, Target?.WorkProfileId) ? "Saved. Apply or restore again to use these changes." :
            Target == null ? "Work profile saved." : "Saved. Choose Link profile to use it for this workspace.";
        Refresh(result.Id);
    }

    private async void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile) return;
        int links = _store.Items.Count(w => Same(w.WorkProfileId, profile.Id));
        bool active = Same(_work.Active?.Id, profile.Id);
        string note = links > 0 ? $"\n\nThis removes {links} workspace link{(links == 1 ? "" : "s")}. The workspaces stay saved." : "";
        if (active) note += "\n\nThe active profile will reset.";
        if (MessageBox.Show(this, $"Delete “{profile.Name}”?{note}", "Delete work profile",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!Save(() => _store.RemoveProfile(profile.Id))) return;
        _work.ForgetProfile(profile.Id);
        Message = "Profile removed.";
        if (active) Message += " " + await Change(null);
        Refresh(null);
    }

    private async Task<string> Change(WorkProfile? profile)
    {
        IsEnabled = false;
        try { return await _work.SetAsync(profile); }
        finally { IsEnabled = true; }
    }

    internal static bool ConfirmPriorities(Window owner, WorkProfile profile, bool link)
    {
        if (profile.BackgroundApps.Length == 0) return true;
        string when = link ? "on successful workspace restores" : "now";
        string prompt = $"Lower eligible running background apps to Below normal {when}?\n\n" +
            string.Join(", ", profile.BackgroundApps.Select(a => a.Name)) + "\n\nNo app will be closed or launched.";
        return MessageBox.Show(owner, prompt, "Work profile priorities", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile || !ConfirmPriorities(this, profile, Target != null)) return;
        if (Target != null) Link(profile);
        else
        {
            Message = await Change(profile);
            Refresh(profile.Id);
        }
    }

    private async void ResetClick(object sender, RoutedEventArgs e)
    {
        if (Target != null) Link(null);
        else
        {
            Message = await Change(null);
            Refresh(null);
        }
    }

    private void Link(WorkProfile? profile)
    {
        if (Target is not { } workspace || !Save(() => _store.Put(workspace with { WorkProfileId = profile?.Id }))) return;
        Message = profile == null ? "Work profile unlinked." : $"Linked “{profile.Name}” to “{workspace.Name}”.";
        DialogResult = true;
    }
}
