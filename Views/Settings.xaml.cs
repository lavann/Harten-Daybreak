using System;
using System.Globalization;
using System.IO;
using System.Windows;

namespace Daybreak;

internal partial class Settings : Window
{
    internal Profile Result { get; private set; }

    internal Settings(Profile state, Window? owner)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        MaxHeight = SystemParameters.WorkArea.Height;
        Result = state;
        SizeSlider.Value = state.Scale * 100;
        WhiteHeading.IsChecked = state.LightHeading;
        NoDock.IsChecked = state.HideDock;
        Online.IsChecked = state.Weather;
        Place.Text = state.City;
        Lat.Text = state.Latitude.ToString(CultureInfo.InvariantCulture);
        Lon.Text = state.Longitude.ToString(CultureInfo.InvariantCulture);
        RefreshButtons();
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
        Result = Result with { Weather = Online.IsChecked == true, Scale = SizeSlider.Value / 100,
            LightHeading = WhiteHeading.IsChecked == true, HideDock = NoDock.IsChecked == true };
        DialogResult = true;
    }
}
