using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private TaskbarStyle _barStyle;
    private TaskbarReveal? _primaryReveal;
    private double ShellBarTopInset => _barStyle.Top ? _barStyle.Reserved(true) : 0;

    internal void ApplyShellBarStyle()
    {
        var p = DesktopPreferences.Shell;
        var style = new TaskbarStyle(p.BarTop, p.BarSize, p.BarAutoHide);
        if (_closing || _barStyle == style) return;
        if (IsLoaded) { CloseStart(); CloseTray(); }
        _barStyle = style;
        DockFrame.ContextMenu ??= PersonaliseMenu();
        TaskbarSlot.VerticalAlignment = style.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        DockFrame.BorderThickness = style.Top ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0);
        Panel.SetZIndex(TopBand, 5);
        TopBand.Margin = new Thickness(0, ShellBarTopInset, 0, 0);
        BottomBand.Margin = new Thickness(0, 0, 0, style.Top ? 0 : style.Reserved(true));
        if (!_trial) _primaryReveal ??= WatchShellBar(TaskbarSlot);
        _primaryReveal?.Apply(style.AutoHide);
        PaintPrimary(true);
        foreach (var pair in _companions.Values) pair.Reveal.Apply(style.AutoHide);
        AdaptDock(Home.ActualWidth > 0 ? Home.ActualWidth : Width);
        if (IsLoaded)
        {
            UpdateLayout();
            RefreshDisplays();
            _traySession?.Reposition();
        }
    }

    private ContextMenu PersonaliseMenu()
    {
        var item = new MenuItem { Header = "Personalise desktop…" };
        item.Click += (_, _) => OpenPersonalise();
        var menu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { item } };
        TaskbarReveal.AddToggle(menu, () => DesktopPreferences.Shell.BarAutoHide, () =>
        {
            if (_closing || _personalise != null) return;
            var current = DesktopPreferences.Shell;
            DesktopPreferences.Shell = current with { BarAutoHide = !current.BarAutoHide };
            ApplyShellBarStyle();
        });
        AddSwitchOptions(menu);
        return menu;
    }

    private TaskbarReveal WatchShellBar(UIElement surface) =>
        new(surface, () => _start?.IsOpen == true || _traySession?.Visible == true ||
                DockFrame.ContextMenu?.IsOpen == true || SwitchBarBusy ||
                (surface is Window { Content: FrameworkElement { ContextMenu.IsOpen: true } }) ||
                _appButtons.Values.Any(item => item.Dock.ContextMenu?.IsOpen == true),
            shown =>
            {
                if (_closing) return;
                if (surface == _taskbar || surface == TaskbarSlot) PaintPrimary(shown);
                if (surface is not Window bar) return;
                bar.Background = shown ? Theme.Bar : Theme.BarAccent;
                ((UIElement)bar.Content).Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                try { PlaceTrialBar(bar, shown); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
                {
                    Dispatcher.InvokeAsync(ReturnToExplorer);
                }
            });

    private void PaintPrimary(bool shown)
    {
        TaskbarSlot.Height = shown ? _barStyle.Height(true) : TaskbarStyle.Grip;
        TaskbarSlot.Background = shown || _trial ? null : Theme.BarAccent;
        DockFrame.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // A top drawer must keep the independent desktop's exit control in
        // reach. Translate the header only, leaving tool placement stable.
        TopBand.RenderTransform = _barStyle.Top && _barStyle.AutoHide && shown
            ? new TranslateTransform(0, TaskbarSlot.Height - ShellBarTopInset) : Transform.Identity;
        _traySession?.Reposition();
    }

    private void RevealShellBar(Button anchor)
    {
        var reveal = anchor.Tag is string device && _companions.TryGetValue(device, out var pair)
            ? pair.Reveal : _primaryReveal;
        reveal?.Reveal();
        if (IsVisible) anchor.UpdateLayout();
    }

    private void AlignShellStart(Popup popup)
    {
        popup.Placement = _barStyle.Top ? PlacementMode.Bottom : PlacementMode.Top;
        popup.VerticalOffset = _barStyle.Top ? 9 + (popup.PlacementTarget == StartButton ? TopBand.ActualHeight : 0) : -9;
    }

    internal async Task ExerciseShellBarStyleAsync()
    {
        if (!_trial || !ShellTrial.Hosted || _taskbar == null || _primaryReveal == null)
            throw new InvalidOperationException("A hosted shell is required.");
        var prior = DesktopPreferences.Shell;
        var original = _usable.ToArray();
        async Task Reach(Button button)
        {
            // Let the compositor finish moving the detached taskbar before
            // checking an actual input point. Never send desktop input.
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(35);
                if (_closing || _taskbar == null) break;
                if (CommandBar.TaskbarProbe.Reachable(button, _taskbar)) return;
            }
            throw new InvalidOperationException("The taskbar button is unreachable.");
        }
        try
        {
            var toggle = DockFrame.ContextMenu!.Items.OfType<MenuItem>().Single(i =>
                Equals(i.Header, TaskbarReveal.MenuLabel));
            var companion = DesktopPreferences.Current;
            DesktopPreferences.Shell = prior with { BarTop = true, BarSize = "Compact", BarAutoHide = false };
            ApplyShellBarStyle();
            toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!_barStyle.AutoHide || DesktopPreferences.Current != companion)
                throw new InvalidOperationException("Shell taskbar auto-hide did not stay local.");
            await Task.Delay(90);
            var compact = _usable.ToArray();
            _primaryReveal.Set(false);
            if(NativeTaskbar.Find(_taskbar) is not {Active:false,Bitmaps:0})
                throw new InvalidOperationException("Hidden shell taskbar retained native buffers.");
            if (TaskbarSlot.Height != TaskbarStyle.Grip || DockFrame.IsVisible ||
                compact.Single(s => s.Primary).Area.Top <= original.Single(s => s.Primary).Area.Top)
                throw new InvalidOperationException("The upper reveal strip did not collapse.");
            RevealShellBar(StartButton);
            await Reach(StartButton);
            if (!compact.SequenceEqual(_usable))
                throw new InvalidOperationException("Revealing the taskbar disturbed the desktop.");
            toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (_barStyle.AutoHide || DesktopPreferences.Current != companion)
                throw new InvalidOperationException("Shell taskbar auto-hide could not be turned off.");
            DesktopPreferences.Shell = prior with { BarTop = false, BarSize = "Large", BarAutoHide = false };
            ApplyShellBarStyle();
            await Reach(FilesButton);
            if (_usable.Single(s => s.Primary).Area.Bottom >= original.Single(s => s.Primary).Area.Bottom)
                throw new InvalidOperationException("The lower taskbar did not resize.");
        }
        finally
        {
            DesktopPreferences.Shell = prior;
            ApplyShellBarStyle();
        }
        await Reach(TrayButton);
        await NativeTaskbar.VerifyAsync(_taskbar);
        if (!original.SequenceEqual(_usable)) throw new InvalidOperationException("The original taskbar was not restored.");
    }
}
