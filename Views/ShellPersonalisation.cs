using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    internal bool IsTrialDesktop => _trial;
    internal bool OwnsFocus => IsActive || _tools.Values.Any(w => w.IsActive) || _personalise?.IsActive == true;
    private DesktopSurface? _surface;
    private string _shellWorkspace = "";
    private Window? _personalise;

    private void PersonaliseClick(object sender, RoutedEventArgs e) => OpenPersonalise();

    private void OpenPersonalise()
    {
        if (_closing || _personalise != null) return;
        CloseStart();
        CloseTray();
        Personalise? dialog = null;
        dialog = new(true, this, _shellWorkspace, false, next =>
        {
            DesktopPreferences.Shell = next;
            _shellWorkspace = dialog!.ShellWorkspace;
            ApplyShellBarStyle();
            RefreshShellDesktop();
            return null;
        }, OpenShellGallery);
        _personalise = dialog;
        try { dialog.ShowDialog(); }
        finally { _personalise = null; }
    }

    private void OpenShellGallery()
    {
        if (_closing) return;
        CloseStart();
        CloseTray();
        WidgetBoard.OpenGallery(_personalise ?? this, true, () => RefreshShellDesktop());
    }

    private void OpenDesktopItem(string folder, string? file)
    {
        if (_closing) return;
        if (Tool("files") is FilesWindow existing)
        {
            OpenTool("files");
            existing.Reveal(folder, file);
            return;
        }
        OpenTool("files",folder,file);
    }

    private void ShellWallpaper(string device, Grid background)
    {
        DesktopBackdrop.Paint(background, DesktopPreferences.Shell.Picture(device, _shellWorkspace));
        background.ContextMenu ??= DesktopBackdrop.Menu(background, OpenPersonalise, OpenShellGallery);
    }

    private void RefreshShellDesktop(string? folder = null)
    {
        if (_closing) return;
        if (_surface != null) { Desktop.Children.Remove(_surface); _surface.Dispose(); }
        var p = DesktopPreferences.Shell;
        string picture = p.Picture(DesktopPreferences.Primary, _shellWorkspace);
        DesktopBackdrop.Paint(Home, picture);
        RefreshSecondaryWallpapers();
        Heading.Ink = picture == "Sunrise" ? new SolidColorBrush(Color.FromRgb(7,21,34)) : Brushes.White;
        Heading.Visibility = p.Hidden.Contains("Heading") ? Visibility.Hidden : Visibility.Visible;
        TimeCard.Visibility = p.Hidden.Contains("Clock") ? Visibility.Hidden : Visibility.Visible;
        MetricsButton.Visibility = p.Hidden.Contains("MeterTile") ? Visibility.Hidden : Visibility.Visible;
        _surface = new DesktopSurface(true,folder,DesktopPreferences.Primary,true,p.Icons,
            WidgetBoard.HasWidgets(true),OpenDesktopItem,OpenPersonalise,OpenShellGallery, () =>
            {
                DesktopPreferences.Shell = DesktopPreferences.Shell with { Icons = !DesktopPreferences.Shell.Icons };
                RefreshShellDesktop(folder);
            });
        Grid.SetRowSpan(_surface,4);
        Desktop.Children.Insert(0,_surface);
        _surface.SizeChanged += (_,_) => AvoidShellWidgets();
        Desktop.UpdateLayout();
        AvoidShellWidgets();
    }

    private void AvoidShellWidgets()
    {
        if (_surface == null || _closing) return;
        _surface.Avoid(new FrameworkElement[] { TimeCard, MetricsButton, Heading }
            .Where(e => e.IsVisible && e.ActualWidth > 0)
            .Select(e => new Rect(e.TranslatePoint(new Point(),_surface), e.RenderSize)).ToArray());
    }

    private void ReleaseShellDesktop()
    {
        _surface?.Dispose();
        _surface = null;
        WidgetBoard.ResetShell();
        DesktopPreferences.Shell = new() { Enabled = true, Icons = false };
    }

    private bool ShellShortcut(Key key, KeyEventArgs e)
    {
        if (key == Key.Escape && _surface?.CancelDrag() == true) { e.Handled = true; return true; }
        if (Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Alt)) return false;
        int code = KeyInterop.VirtualKeyFromKey(key);
        if (!DesktopPreferences.Shell.Shortcuts.ContainsValue(((char)code).ToString())) return false;
        e.Handled = true;
        if (!e.IsRepeat) UseShortcut(code);
        return true;
    }

    internal void UseShortcut(int code)
    {
        if (_closing || _personalise != null) return;
        var action = DesktopPreferences.Shell.Shortcuts.FirstOrDefault(k => k.Value[0] == code).Key;
        switch (action)
        {
            case "search": ShowStart(); break;
            case "daybreak-files": OpenTool("files"); break;
            case "personalise": OpenPersonalise(); break;
            case "gallery": OpenShellGallery(); break;
            case "note" or "calc" or "monitor" or "controls" or "activity" or "sessions": OpenTool(action); break;
        }
    }

    internal async Task ExercisePersonalisationAsync(string folder)
    {
        if (!_trial || !ShellTrial.Hosted || _closing) throw new InvalidOperationException();
        var prior = DesktopPreferences.Shell;
        try
        {
            DesktopPreferences.Shell = (prior with { Icons = true }).WithPicture(DesktopPreferences.Primary,"","Ocean");
            RefreshShellDesktop(folder);
            if (Home.Background is not LinearGradientBrush || _surface == null)
                throw new InvalidOperationException("Shell wallpaper unavailable.");
            await _surface.ExerciseAsync();
        }
        finally { DesktopPreferences.Shell = prior; RefreshShellDesktop(); }
    }
}
