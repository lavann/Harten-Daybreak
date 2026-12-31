using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Daybreak;

internal partial class Settings : Window
{
    internal Profile Result { get; private set; }
    internal Action? PersonaliseRequested { get; set; }
    private void PersonaliseClick(object sender, RoutedEventArgs e) => PersonaliseRequested?.Invoke();
    private readonly Profile _initial;
    private readonly double _initialWidth, _initialHeight;
    private string _theme;

    internal Settings(Profile state, Window? owner, TaskbarStatus? taskbar = null)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        Result = _initial = state;
        _theme = state.ThemeName;
        foreach (var name in new[] { "Daybreak", "Harten", "Light", "Dark" }) AddPalette(name);
        (state.StartShortcut switch
        {
            "Ctrl+Alt+Space" => StartSpace,
            "Ctrl+Alt+D" => StartD,
            _ => StartOff
        }).IsChecked = true;
        (state.CommandCentre ? CentreMode : ClassicMode).IsChecked = true;
        (state.BarAutoHide ? BarAutoHide : BarFixed).IsChecked = true;
        ConfigureTaskbar(state, taskbar ?? new TaskbarStatus(false, TaskbarEdge.Unknown));
        (state.BarRight ? BarRight : BarLeft).IsChecked = true;
        RunningApps.IsChecked = state.ShowRunningApps;
        WindowsKey.IsChecked = state.WindowsKeyStart;
        WinFiles.IsChecked = state.WindowsKeyFiles;
        TaskOverride.IsChecked = state.TaskManagerOverride;
        AltTab.IsChecked = state.AltTabSwitcher;
        Previews.IsChecked = state.TaskbarPreviews;
        JumpLists.IsChecked = state.TaskbarJumpLists;
        QuotaRing.IsChecked = state.ShowCodexQuota;
        OtherDisplays.IsChecked = state.ExtraTaskbars;
        ShiftSnap.IsChecked = state.ShiftSnap;
        PlainSides.IsChecked = state.SnapSidesWithoutShift;
        QuietAlerts.IsChecked = state.QuietNotifications;
        WindowKey.IsChecked = state.WindowShortcut;
        TasksKey.IsChecked = state.TaskManagerShortcut;
        HideTitles.IsChecked = state.HideWindowTitles;
        (state.AttentionWidget switch { "Always" => AlwaysShow, "Off" => SidebarOnly, _ => WhenNeeded }).IsChecked = true;
        ClassicMode.Checked += (_, _) => UpdateResetButton();
        CentreMode.Checked += (_, _) => UpdateResetButton();
        UpdateResetButton();
        SizeSlider.Value = state.Scale * 100;
        PulseWidth.Value = state.PulseWidthFactor * 100;
        PulseHeight.Value = state.PulseHeightFactor * 100;
        (_initialWidth, _initialHeight) = (PulseWidth.Value, PulseHeight.Value);
        WhiteHeading.IsChecked = state.LightHeading;
        NoDock.IsChecked = state.HideDock;
        Online.IsChecked = state.Weather;
        Place.Text = state.City;
        Lat.Text = state.Latitude.ToString(CultureInfo.InvariantCulture);
        Lon.Text = state.Longitude.ToString(CultureInfo.InvariantCulture);
        UpdatePulseLabel();
        RefreshButtons();
    }

    private void ConfigureTaskbar(Profile state, TaskbarStatus status)
    {
        (!state.ShowTaskbar ? WindowsMode : state.DaybreakOnly ? DaybreakOnlyMode : CompanionMode).IsChecked = true;
        HideWindowsTaskbar.IsChecked = state.AutoHideWindowsTaskbar;
        if (state.DaybreakOnly)
        {
            // Windows reports the guard's temporary auto-hide state until the
            // saved mode changes. Avoid presenting it as the user's preference.
            HideWindowsTaskbar.IsEnabled = false;
            WindowsTaskbarHint.Text = "Saving restores your previous Windows setting. Reopen settings to change auto-hide.";
        }
        else
        {
            HideWindowsTaskbar.IsEnabled = status.CanChange(state.AutoHideWindowsTaskbar);
            WindowsTaskbarHint.Text = status.Description(state.AutoHideWindowsTaskbar);
            if (status.SideOrTop && status.AutoHide == false) WindowsTaskbarHint.Foreground = Theme.Warning;
            else if (status.AutoHide == true && !state.AutoHideWindowsTaskbar) WindowsTaskbarHint.Foreground = Theme.Positive;
        }
        AutomationProperties.SetHelpText(HideWindowsTaskbar, WindowsTaskbarHint.Text);
        void UpdateMode()
        {
            OtherDisplays.IsEnabled = WindowsMode.IsChecked != true;
            WindowsOptions.Visibility = DaybreakOnlyMode.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        }
        foreach (var option in new[] { WindowsMode, CompanionMode, DaybreakOnlyMode })
            option.Checked += (_, _) => UpdateMode();
        UpdateMode();
    }

    private void AddPalette(string name)
    {
        var strip = new UniformGrid { Columns = 3, Rows = 1, Height = 20 };
        foreach (var key in new[] { "Bar", "Accent", "Surface" })
        {
            strip.Children.Add(new Border
            {
                Background = Theme.Swatch(name, key), CornerRadius = new CornerRadius(4), Margin = new Thickness(1, 0, 1, 0),
                BorderThickness = new Thickness(1), BorderBrush = Theme.Swatch(name, "Line")
            });
        }
        var option = new RadioButton
        {
            Style = (Style)FindResource("PaletteChoice"), Tag = name, Content = strip, IsChecked = _theme == name
        };
        AutomationProperties.SetName(option, $"{name} theme");
        option.Checked += (_, _) => _theme = name;
        Palettes.Children.Add(option);
    }

    private void UpdateResetButton()
    {
        bool centre = CentreMode.IsChecked == true;
        ResetLayout.IsEnabled = (Result with { CommandCentre = centre }).ActivePositions?.Count > 0;
        bool pending = !ResetLayout.IsEnabled && (_initial with { CommandCentre = centre }).ActivePositions?.Count > 0;
        ResetLayout.Content = pending ? "Positions will reset on save" : "Reset widget positions";
    }

    private void ResetPositions(object sender, RoutedEventArgs args)
    {
        Result = (Result with { CommandCentre = CentreMode.IsChecked == true }).ClearPositions();
        UpdateResetButton();
    }

    private void UpdatePulseLabel() => PulseLabel.Text = Result.PulseThreads.Length == 0
        ? "Off · Select Codex threads or local agents."
        : $"{Result.PulseThreads.Length} selected · " + (Result.PulsePrivate ? "Counts only" : "Show updates");

    private async void ChooseThreads(object sender, RoutedEventArgs e)
    {
        Configure.IsEnabled = false;
        try
        {
            if (await SelectPulse(this, Result) is { } next)
            {
                Result = next;
                UpdatePulseLabel();
            }
        }
        finally { Configure.IsEnabled = true; }
    }

    internal static async Task<Profile?> SelectPulse(Window? owner, Profile current, bool sources = false)
    {
        try
        {
            var choices = await Task.Run(new AgentProviders().Choices);
            if (owner != null && !owner.IsVisible) return null;
            var picker = new PulseSetup(owner, choices, current.PulseThreads, current.PulsePrivate, sources);
            return picker.ShowDialog() == true
                ? current with { PulseThreads = picker.Selected.ToArray(), PulsePrivate = picker.Privacy }
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show("Could not read agent activity. Check access to the local data folders.", "Agent Pulse");
            return null;
        }
    }

    private void RefreshButtons() => RestoreButton.IsEnabled = Wallpaper.CanRestore(Profile.Folder);
    private void BackgroundSettings(object sender, RoutedEventArgs args) => SystemLinks.Open("background");
    private void TaskbarSettings(object sender, RoutedEventArgs args) => SystemLinks.Open("taskbar");

    private void ApplyImage(object sender, RoutedEventArgs args)
    {
        try
        {
            Directory.CreateDirectory(Profile.Folder);
            var path = Path.Combine(Profile.Folder, "Sunrise-v1.png");
            using var asset = Application.GetResourceStream(new Uri("Assets/Daybreak.png", UriKind.Relative)).Stream;
            using var buffer = new MemoryStream();
            asset.CopyTo(buffer);
            byte[] contents = buffer.ToArray();
            if (!File.Exists(path))
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                file.Write(contents);
            }
            else if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(contents))
            {
                MessageBox.Show(this, "A different file already uses this name. Move it first.\n" + path, "Harten Daybreak");
                return;
            }
            Report(Wallpaper.Apply(Profile.Folder, path), "Sunrise applied to the main display.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report("Could not save the sunrise picture. Check access to your local app data.", "");
        }
    }

    private void RestoreImage(object sender, RoutedEventArgs args) =>
        Report(Wallpaper.Restore(Profile.Folder), "Previous wallpaper restored.");

    private void Report(string? error, string message)
    {
        RefreshButtons();
        MessageBox.Show(this, error ?? message, "Harten Daybreak", MessageBoxButton.OK,
            error == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private static bool Coordinate(string text, double bound, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value) && Math.Abs(value) <= bound;

    private void Save(object sender, RoutedEventArgs args)
    {
        if (Online.IsChecked == true)
        {
            if (string.IsNullOrWhiteSpace(Place.Text) || !Coordinate(Lat.Text, 90, out var latitude) ||
                !Coordinate(Lon.Text, 180, out var longitude))
            {
                MessageBox.Show(this, "Enter a name, a latitude from −90 to 90 and a longitude from −180 to 180.", "Weather");
                return;
            }
            Result = Result with { Latitude = latitude, Longitude = longitude, City = Place.Text.Trim() };
        }
        bool daybreakOnly = CentreMode.IsChecked == true && DaybreakOnlyMode.IsChecked == true;
        Result = Result with { Weather = Online.IsChecked == true, Scale = SizeSlider.Value / 100,
            CommandCentre = CentreMode.IsChecked == true,
            AutoHideWindowsTaskbar = !daybreakOnly && HideWindowsTaskbar.IsChecked == true,
            ShowRunningApps = RunningApps.IsChecked == true, WindowShortcut = WindowKey.IsChecked == true,
            ShowTaskbar = WindowsMode.IsChecked != true, DaybreakOnly = daybreakOnly,
            WindowsKeyFiles = WinFiles.IsChecked == true,
            TaskManagerOverride = TaskOverride.IsChecked == true,
            WindowsKeyStart = WindowsKey.IsChecked == true, AltTabSwitcher = AltTab.IsChecked == true,
            TaskbarPreviews = Previews.IsChecked == true, TaskbarJumpLists = JumpLists.IsChecked == true,
            ShowCodexQuota = QuotaRing.IsChecked == true,
            QuietNotifications = QuietAlerts.IsChecked == true,
            ExtraTaskbars = OtherDisplays.IsChecked == true, ShiftSnap = ShiftSnap.IsChecked == true,
            SnapSidesWithoutShift = PlainSides.IsChecked == true,
            HideWindowTitles = HideTitles.IsChecked == true,
            AttentionWidget = AlwaysShow.IsChecked == true ? "Always" : SidebarOnly.IsChecked == true ? "Off" : "WhenNeeded",
            BarAutoHide = BarAutoHide.IsChecked == true, BarRight = BarRight.IsChecked == true,
            ThemeName = _theme,
            StartShortcut = StartSpace.IsChecked == true ? "Ctrl+Alt+Space" : StartD.IsChecked == true ? "Ctrl+Alt+D" : "Off",
            TaskManagerShortcut = TasksKey.IsChecked == true,
            // Dragging the tile can produce fractional percentages. Keep untouched dimensions exact.
            PulseWidthFactor = PulseWidth.Value == _initialWidth ? _initial.PulseWidthFactor : Math.Round(PulseWidth.Value) / 100,
            PulseHeightFactor = PulseHeight.Value == _initialHeight ? _initial.PulseHeightFactor : Math.Round(PulseHeight.Value) / 100,
            LightHeading = WhiteHeading.IsChecked == true, HideDock = NoDock.IsChecked == true };
        DialogResult = true;
    }
}
