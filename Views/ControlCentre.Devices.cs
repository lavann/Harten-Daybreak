using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ControlCentre
{
    private readonly bool _shell;
    private readonly Dictionary<Slider,(MixerTrack Item,TextBlock Text)> _trackRows = [];
    private int _mixerVersion;
    private Action? _openPerformance;
    internal Action? OpenPerformance
    {
        get => _openPerformance;
        set { _openPerformance = value; Performance.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible; }
    }

    private void PerformanceClick(object sender, RoutedEventArgs e) => OpenPerformance?.Invoke();

    private void SelectPage(object sender,RoutedEventArgs e)
    {
        if (_writing) return;
        CancelGesture();
        _mixerVersion++;
        foreach (var tab in new[] { SummaryTab, Mixer, PanelsTab, LaptopTab })
        {
            tab.Background = tab == sender ? Theme.Accent : Theme.Soft;
            tab.Foreground = tab == sender ? Theme.AccentInk : Theme.Ink;
            AutomationProperties.SetItemStatus(tab, tab == sender ? "Selected" : "");
        }
        SummaryPage.Visibility = sender == SummaryTab ? Visibility.Visible : Visibility.Collapsed;
        MixerPage.Visibility = sender == Mixer ? Visibility.Visible : Visibility.Collapsed;
        PanelPage.Visibility = sender == PanelsTab ? Visibility.Visible : Visibility.Collapsed;
        LaptopPage.Visibility = sender == LaptopTab ? Visibility.Visible : Visibility.Collapsed;
        Body.ScrollToHome();
        if (_session == null) return;
        RefreshPage();
    }

    private void LockPage(bool busy)
    {
        SummaryTab.IsEnabled = Mixer.IsEnabled = PanelsTab.IsEnabled = LaptopTab.IsEnabled = !busy;
        Body.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy && !_reading;
    }

    private void PaintRadios(ControlOverview overview)
    {
        void Set(Button button, string glyph, string label, RadioReading? radio)
        {
            button.Tag = radio;
            button.IsEnabled = radio?.Adjustable == true;
            string state = radio?.Label ?? "Unavailable";
            string text = button.IsEnabled ? $"{state}   ·   Turn {(radio!.State == 1 ? "off" : "on")}…" : state;
            button.Content = new Link(glyph,label,text,button.IsEnabled ? "\uE7E8" : "");
            button.ToolTip = text;
            AutomationProperties.SetName(button,label+" · "+text);
        }
        Set(WifiSwitch,"\uE701","Wi-Fi",overview.Wireless);
        Set(BluetoothSwitch,"\uE702","Bluetooth",overview.ShortRange);
        RadioHint.Text = WifiSwitch.IsEnabled && BluetoothSwitch.IsEnabled ?
            "Select a radio to review a change." : "A control is available when Windows reports one adjustable radio of that type.";
    }

    private async void ChangeRadio(Button source,RadioReading radio)
    {
        if (_writing || _session == null || !radio.Adjustable || !source.IsEnabled) return;
        var token = _session.Token;
        _revision++;
        _writing = true;
        LockPage(true);
        string name = radio.Kind == 1 ? "Wi-Fi" : "Bluetooth";
        string direction = radio.Other == 1 ? "on" : "off";
        string detail = radio.Other == 1 ? "Windows may reconnect to known devices or networks." :
            radio.Kind == 1 ? "This disconnects Wi-Fi and could interrupt a remote session or file transfer." :
            "This disconnects Bluetooth devices, including keyboards, mice and headphones.";
        try
        {
            if (MessageBox.Show(this, $"Turn {name} {direction}?\n\n{detail}\nThis affects Windows even after you leave Daybreak.",
                "Wireless controls", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes ||
                token.IsCancellationRequested) return;
            Report("Waiting for Windows…");
            var outcome = await _inputs.SetRadio(radio,token);
            if (token.IsCancellationRequested) return;
            var fresh = await Task.Run(() => Probe(_inputs.ReadOverview),token);
            if (token.IsCancellationRequested) return;
            Overview(fresh ?? ControlOverview.Empty);
            var state = radio.Kind == 1 ? fresh?.Wireless : fresh?.ShortRange;
            bool confirmed = outcome == RadioChange.Confirmed && state == radio with { State = radio.Other };
            Report(confirmed ? $"{name} is {direction}." : outcome == RadioChange.Denied ?
                $"Windows did not allow the {name} change." : $"Couldn’t verify {name}. Check the current radio state.", !confirmed);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _writing = false;
            LockPage(false);
            if (token.IsCancellationRequested && _session != null) Refresh();
        }
    }

    private async Task LoadMixer()
    {
        if (_session == null || _editing != null) return;
        var token = _session.Token;
        int version = ++_mixerVersion;
        MixerMessage.Text = "Checking playback sessions…";
        Tracks.IsEnabled = false;
        try
        {
            var items = await Task.Run(() => Probe(_inputs.ReadMixer),token);
            if (token.IsCancellationRequested || version != _mixerVersion || !MixerPage.IsVisible) return;
            ShowMixer(items);
            Report("Volume and mute apply to the selected session. Master volume stays separate.");
            Updated.Text = $"Updated {DateTime.Now:HH:mm:ss}";
        }
        catch (OperationCanceledException) { }
    }

    private StackPanel Card(Panel parent)
    {
        var panel = new StackPanel();
        parent.Children.Add(new Border { Child = panel, Background = Theme.Card, BorderBrush = Theme.Line,
            BorderThickness = new(1), CornerRadius = new(12), Padding = new(14,10,14,10), Margin = new(0,4,0,4) });
        return panel;
    }

    private Button ActionButton(string label,string hint, Action execute)
    {
        var item = new Button { Content = label, ToolTip = hint, Style = (Style)FindResource("Action"), Margin = new(6,0,0,0) };
        item.Click += (_,_) => execute();
        AutomationProperties.SetName(item,hint);
        DockPanel.SetDock(item,Dock.Right);
        return item;
    }

    private void ShowMixer(MixerTrack[]? items)
    {
        Tracks.IsEnabled = true;
        Tracks.Children.Clear();
        _trackRows.Clear();
        MixerMessage.Text = items == null ? "No available mixer on the default audio device." :
            items.Length == 0 ? "Play audio in an app, then choose Refresh." : $"{items.Length} playback session{(items.Length == 1 ? "" : "s")}";
        if (items == null) return;
        var labels = new Dictionary<string,int>();
        foreach (var item in items)
        {
            int index = labels.GetValueOrDefault(item.Label) + 1;
            labels[item.Label] = index;
            string caption = index == 1 ? item.Label : $"{item.Label} ({index})";
            var panel = Card(Tracks);
            var head = new DockPanel();
            var mute = ActionButton(item.Muted ? "Unmute" : "Mute", (item.Muted ? "Unmute " : "Mute ") + caption,
                () => ChangeSession(item,null,!item.Muted));
            if (item.Muted) { mute.Background = Theme.Accent; mute.Foreground = Theme.AccentInk; }
            var text = new TextBlock { Text = $"{item.Level}%", Style = (Style)FindResource("Reading") };
            DockPanel.SetDock(text,Dock.Right);
            head.Children.Add(mute);
            head.Children.Add(text);
            head.Children.Add(new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = caption,
                Style = (Style)FindResource("Caption") });
            panel.Children.Add(head);
            var slider = new Slider { Style = (Style)FindResource("Level"), Value = item.Level };
            AutomationProperties.SetName(slider, caption + " volume, percent");
            _trackRows.Add(slider,(item,text));
            Wire(slider);
            panel.Children.Add(slider);
        }
    }

    private async void ChangeSession(MixerTrack item,int? level,bool? mute)
    {
        if (_writing || _session == null || _editing != null || !MixerPage.IsVisible ||
            !_trackRows.Values.Any(entry => entry.Item == item)) return;
        var token = _session.Token;
        _revision++;
        _writing = true;
        LockPage(true);
        Report("Applying mixer change…");
        try
        {
            bool accepted = await Task.Run(() => Probe(() => _inputs.SetTrack(item,level,mute)),token);
            if (token.IsCancellationRequested) return;
            await LoadMixer();
            if (token.IsCancellationRequested) return;
            bool matched = accepted && _trackRows.Values.Any(row => item.Matches(row.Item) &&
                (level.HasValue ? row.Item.Level == level : row.Item.Muted == mute));
            Report(matched ? "Playback session updated." : "Couldn’t confirm the change. Check this session and try again.", !matched);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _writing = false;
            LockPage(false);
            if (token.IsCancellationRequested && _session != null) _ = LoadMixer();
        }
    }

    private void ListDisplays()
    {
        Monitors.Children.Clear();
        var screens = Probe(WorkspaceWindows.Displays) ?? [];
        int number = 0;
        foreach (var screen in screens.OrderByDescending(s => s.Primary))
        {
            string caption = screen.Primary ? $"Display {++number}  ·  Main" : $"Display {++number}";
            var row = Card(Monitors);
            row.Children.Add(new TextBlock { Text = caption, Style = (Style)FindResource("Caption") });
            row.Children.Add(new TextBlock { Text = $"{screen.Area.Width} × {screen.Area.Height} pixels",
                Foreground = Theme.Muted, Margin = new(0,5,0,6) });
            var actions = new WrapPanel { Margin = new(-6,3,0,0) };
            actions.Children.Add(ActionButton("Identify", "Identify "+caption, () => Place(screen,caption,false)));
            actions.Children.Add(ActionButton("Move controls here", "Move Control Centre to "+caption, () => Place(screen,caption,true)));
            if(HasSystemAccess)actions.Children.Add(ActionButton("DDC brightness…","Query monitor brightness",()=>MonitorBrightness(screen,caption)));
            row.Children.Add(actions);
        }
        Report(number == 0 ? "No display information available." : "Refresh after connecting or disconnecting a display.",number == 0);
    }

    private async void Place(WorkspaceScreen expected,string caption,bool move)
    {
        if (_session == null) return;
        var token = _session.Token;
        try
        {
            var screen = WorkspaceWindows.Screens().SingleOrDefault(s => s.Device == expected.Device);
            if (screen == null || !WorkspaceWindows.Displays().Contains(expected))
            { Report("Display layout changed. Refresh and try again.",true); return; }
            Window window = this;
            if (!move)
            {
                window = new Window
                {
                    Owner = this, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Width = 310, Height = 112,
                    WindowStartupLocation = WindowStartupLocation.Manual, Background = Theme.Card,
                    Content = new Border { BorderThickness = new(2), BorderBrush = Theme.Accent,
                        Child = new TextBlock { Text = caption, FontSize = 27, FontWeight = FontWeights.SemiBold,
                            Foreground = Theme.Ink, HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center } }
                };
            }
            else if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            var area = screen.Area;
            var scale = VisualTreeHelper.GetDpi(this);
            double width = area.Width / scale.DpiScaleX, height = area.Height / scale.DpiScaleY;
            double margin = _shell ? Math.Min(125, Math.Max(0,(height-window.MinHeight)/2)) : 0;
            window.Width = Math.Min(window.Width,width);
            window.Height = Math.Min(window.Height,height-2*margin);
            window.Left = area.Left / scale.DpiScaleX + Math.Max(0,(width-window.Width)/2);
            window.Top = area.Top / scale.DpiScaleY + Math.Max(0,(height-window.Height)/2);
            if (move) return;
            window.Show();
            try { await Task.Delay(1750,token); }
            finally { if (window.IsVisible) window.Close(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Report("Display unavailable. Refresh and try again.",true); }
    }

    // Hosted VM only. Neither selecting a page nor previewing a level
    // commits a write. All actual radio changes require confirmation.
    internal async Task ExerciseDevicesAsync()
    {
        if (!ShellTrial.Hosted || !_shell || !IsVisible || _session == null)
            throw new InvalidOperationException("Use the hosted shell for the control exercise.");
        SelectPage(Mixer,new());
        await LoadMixer();
        if (!MixerPage.IsVisible || WindowsMixer.IsVisible || !Tracks.IsEnabled)
            throw new InvalidOperationException("Mixer unavailable.");
        if (_trackRows.Count != 0)
        {
            var entry = _trackRows.First();
            if (!Begin(entry.Key)) throw new InvalidOperationException("Mixer preview unavailable.");
            PreviewLevel(entry.Key,entry.Key.Value > 50 ? 25 : 75);
            CancelGesture();
            if ((int)entry.Key.Value != entry.Value.Item.Level) throw new InvalidOperationException("Mixer preview changed.");
        }
        SelectPage(PanelsTab,new());
        if (!PanelPage.IsVisible || WindowsDisplays.IsVisible || Monitors.Children.Count < 1)
            throw new InvalidOperationException("Display information unavailable.");
        var sample = new LaptopReport(new("Other","Sample notebook","",true),"50%","Balanced",
            48,60,15,-8,null,false,false,false,["CPU   ·   42 °C"]);
        PresentLaptop(sample);
        if (AsusCard.Visibility!=Visibility.Collapsed || HealthScale.ScaleX!=0.8 || !SensorText.Text.Contains("42"))
            throw new InvalidOperationException("Generic laptop diagnostics mismatch.");
        PresentLaptop(sample with { Model=new("ASUS","Sample notebook","",true), Helper=true, Armoury=true, Full=null });
        if (AsusCard.Visibility!=Visibility.Visible || ControllerWarning.Visibility!=Visibility.Visible ||
            HealthValue.Text!="Unavailable" || AsusStatus.Text!="ASUS driver unavailable")
            throw new InvalidOperationException("Laptop fallback mismatch.");
        var dockSample=sample with {Model=new("ASUS","Sample laptop","GV301QH",true),Helper=true,
            Driver="Sample interface",Endpoint=true,Native=new AsusReading(64,51,3000,2400,true,true,true,true,80)};
        PresentLaptop(dockSample);
        if(XgState.Text!="Connected · Active" || CpuHeat.Text!="64 °C" ||
            DirectControls.Children.OfType<UniformGrid>().SelectMany(g=>g.Children.OfType<Button>()).Any(b=>b.IsEnabled))
            throw new InvalidOperationException("XG Mobile or competing controller mismatch.");
        PresentLaptop(sample);
        if(XgCard.Visibility!=Visibility.Collapsed || DirectControls.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("ASUS controls visible on generic laptop.");
        SelectPage(SummaryTab,new());
        if (!SummaryPage.IsVisible || Network.IsHitTestVisible || _writing)
            throw new InvalidOperationException("Shell exposed a Windows handoff.");
    }
}
