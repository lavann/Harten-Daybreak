using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ControlCentre : Window
{
    internal sealed record Inputs(Func<ControlOverview> ReadOverview, Func<AudioState?> ReadAudio,
        Func<BrightnessState?> ReadBrightness, Func<string, int, bool> SetVolume, Func<string, bool, bool> SetMute,
        Func<string, int, bool> SetBrightness, Func<string, bool> Open)
    {
        internal Func<MixerTrack[]?> ReadMixer { get; init; } = () => null;
        internal Func<LaptopModel>? IdentifyLaptop { get; init; }
        internal Func<MixerTrack,int?,bool?,bool> SetTrack { get; init; } = (_,_,_) => false;
        internal Func<RadioReading,CancellationToken,Task<RadioChange>> SetRadio { get; init; } =
            (_,_) => Task.FromResult(RadioChange.Denied);
    }

    private sealed record Link(string Icon, string Label, string Value, string Badge);
    private readonly Inputs _inputs;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
    private CancellationTokenSource? _session;
    private AudioState? _audio;
    private BrightnessState? _panel;
    private WindowState _restore = WindowState.Normal;
    private Slider? _editing;
    private double _grabOffset;
    private bool _closed, _reading, _writing;
    private int _revision;

    internal ControlCentre() : this(false) { }
    internal ControlCentre(bool shell) : this(new Inputs(ControlSystem.Read, ControlDevices.ReadAudio,
        ControlDevices.ReadBrightness, ControlDevices.SetVolume, ControlDevices.SetMute,
        ControlDevices.SetBrightness, ControlSystem.Open)
        { ReadMixer = ControlDevices.Mixer, SetTrack = ControlDevices.ChangeTrack, SetRadio = ControlSystem.ChangeRadio,
          IdentifyLaptop = LaptopControl.Identify }, shell) { }

    internal ControlCentre(Inputs inputs, bool shell = false)
    {
        InitializeComponent();
        _inputs = inputs;
        _shell = shell;
        if (shell)
        {
            StatusHeading.Text = "System status";
            WindowsMixer.Visibility = WindowsDisplays.Visibility = Visibility.Collapsed;
            // These readings are already on the same page. Only the desktop
            // needs the duplicate tiles as links to the Windows settings app.
            Bluetooth.Visibility = Sound.Visibility = Visibility.Collapsed;
            foreach (var item in new[] { Network, Bluetooth, Displays, Sound, Battery, Power })
            {
                item.Focusable = item.IsHitTestVisible = false;
                item.Cursor = Cursors.Arrow;
            }
        }
        Loaded+=(_,_)=>OutputDevices.Visibility=SystemToolsButton.Visibility=HasSystemAccess?Visibility.Visible:Visibility.Collapsed;
        SelectPage(SummaryTab, new());
        SizeChanged += (_,_) =>
        {
            LaptopTab.Content = ActualWidth<585 ? "Laptop" : "Laptop Control";
            Performance.Content = ActualWidth<510 ? "Stats" : "Performance";
        };
        SizeChanged += (_,_) => RefreshLabel.Visibility = ActualWidth < 428 ? Visibility.Collapsed : Visibility.Visible;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(area.Width, MinWidth);
        MinHeight = Math.Min(area.Height, MinHeight);
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        Overview(ControlOverview.Empty);
        Setting(Sound, "\uE767", "Sound", "Output and input");
        Wire(Volume);
        Wire(Brightness);
        PreviewKeyDown+=LaptopShortcut;
        Closed+=(_,_)=>FlushJournal();
        SustainedDraft.ValueChanged+=(_,_)=>CheckDraft();
        BoostDraft.ValueChanged+=(_,_)=>CheckDraft();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat) RefreshPage();
            }
            else if (e.IsRepeat && e.Key is Key.Space or Key.Enter) e.Handled = true;
        };
        _timer.Tick += (_, _) => { if (LaptopPage.IsVisible) RefreshLaptop(); else Refresh(); };
        IsVisibleChanged += (_, _) => Sync();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _restore = WindowState;
            Sync();
        };
        Deactivated += (_, _) => CancelGesture();
        Closed += (_, _) => { _closed = true; Sync(); };
    }

    internal void BringForward()
    {
        if (_closed) return;
        if (WindowState == WindowState.Minimized) WindowState = _restore;
        Activate();
    }

    private void Sync()
    {
        if (_closed || !IsVisible || WindowState == WindowState.Minimized)
        {
            _timer.Stop();
            _session?.Cancel();
            _session?.Dispose();
            _session = null;
            ++_mixerVersion;
            Tracks.Children.Clear();
            _trackRows.Clear();
            CancelGesture();
            Volume.IsEnabled = MuteButton.IsEnabled = Brightness.IsEnabled = false;
            return;
        }
        if (_session != null) return;
        _session = new CancellationTokenSource();
        DetectLaptop();
        if (MixerPage.IsVisible) _ = LoadMixer();
        else if (PanelPage.IsVisible) ListDisplays();
        _timer.Start();
        Dispatcher.InvokeAsync(Refresh, DispatcherPriority.Background);
    }

    private static T? Probe<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is not OutOfMemoryException) { return default; }
    }

    private void RefreshClick(object sender, RoutedEventArgs e) => RefreshPage();

    private void RefreshPage()
    {
        if (LaptopPage.IsVisible) { RefreshLaptop(); return; }
        if (MixerPage.IsVisible) _ = LoadMixer();
        else if (PanelPage.IsVisible) ListDisplays();
        else Refresh();
    }

    private async void Refresh()
    {
        if (_session == null || _reading || _writing || _editing != null || SummaryPage.Visibility != Visibility.Visible) return;
        var token = _session.Token;
        int revision = _revision;
        _reading = true;
        RefreshButton.IsEnabled = false;
        try
        {
            var overview = Task.Run(() => Probe(_inputs.ReadOverview), token);
            var audio = Task.Run(() => Probe(_inputs.ReadAudio), token);
            var panel = Task.Run(() => Probe(_inputs.ReadBrightness), token);
            await Task.WhenAll(overview, audio, panel);
            if (token.IsCancellationRequested || revision != _revision || _editing != null || _writing || !SummaryPage.IsVisible) return;
            const string unavailable = "Unavailable";
            Present(overview.Result ?? new ControlOverview(unavailable, unavailable, unavailable, unavailable, unavailable),
                audio.Result, panel.Result);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _reading = false;
            RefreshButton.IsEnabled = !_writing;
            if (token.IsCancellationRequested && _session != null) Refresh();
        }
    }

    // This render path also works with a fictional snapshot offscreen. Neither
    // assigning slider values nor updating the device labels initiates a write.
    internal void Present(ControlOverview overview, AudioState? audio, BrightnessState? brightness)
    {
        CancelGesture();
        Overview(overview);
        ShowAudio(audio);
        ShowPanel(brightness);
        Updated.Text = $"Updated {DateTime.Now:HH:mm:ss}";
        Report(_audio == null ? "Volume control unavailable for the default playback device." :
            _panel == null ? "No adjustable built-in display detected." :
            "Drag a slider or use the arrow keys. Changes apply on release.");
    }

    private void Overview(ControlOverview data)
    {
        PaintRadios(data);
        Setting(Network, "\uE774", "Network", data.Network);
        Setting(Bluetooth, "\uE702", "Bluetooth", data.Bluetooth);
        Setting(Displays, "\uE7F4", "Displays", data.Displays);
        Setting(Battery, "\uE83F", "Battery", data.Battery);
        Setting(Power, "\uE945", "Power", data.Power);
    }

    private void Setting(Button button, string icon, string label, string value)
    {
        if (button.Content is Link old && old.Value == value) return;
        button.Content = new Link(icon, label, value, _shell ? "" : "\uE8A7");
        button.ToolTip = _shell ? null : $"Open Windows {label.ToLowerInvariant()} settings";
        AutomationProperties.SetName(button, $"{label}. {value}." + (_shell ? "" : " Open Windows settings"));
    }

    private void ShowAudio(AudioState? state)
    {
        _audio = state is { Volume: >= 0 and <= 100 } && !string.IsNullOrWhiteSpace(state.DeviceId) ? state : null;
        bool muted = _audio?.Muted == true;
        Volume.IsEnabled = MuteButton.IsEnabled = _audio != null;
        Volume.Value = _audio?.Volume ?? 0;
        VolumeText.Text = _audio == null ? "Unavailable" : $"{_audio.Volume}%";
        MuteButton.Content = muted ? "Unmute" : "Mute";
        MuteButton.SetResourceReference(BackgroundProperty, muted ? "DbAccent" : "DbSoft");
        MuteButton.SetResourceReference(ForegroundProperty, muted ? "DbAccentInk" : "DbInk");
        Speaker.Text = muted ? "\uE74F" : "\uE767";
        Setting(Sound, "\uE767", "Sound", _audio == null ? "Output and input" :
            $"{(muted ? "Muted" : "Volume")} · {_audio.Volume}%");
        AutomationProperties.SetItemStatus(Volume, muted ? "Muted" : VolumeText.Text);
    }

    private void ShowPanel(BrightnessState? state)
    {
        _panel = state is { Brightness: >= 0 and <= 100 } && !string.IsNullOrWhiteSpace(state.DeviceId) ? state : null;
        Brightness.IsEnabled = _panel != null;
        Brightness.Value = _panel?.Brightness ?? 0;
        BrightnessText.Text = _panel == null ? "Unavailable" : $"{_panel.Brightness}%";
        AutomationProperties.SetItemStatus(Brightness, BrightnessText.Text);
    }

    private void Report(string text, bool warning = false)
    {
        Feedback.Text = text;
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, warning ? "DbWarning" : "DbMuted");
    }

    private void OpenSetting(object sender, RoutedEventArgs e)
    {
        if (_session == null || sender is not Button button) return;
        if (button.Tag is RadioReading radio) { ChangeRadio(button,radio); return; }
        if (_shell || button.Tag is not string key) return;
        if (Probe(() => _inputs.Open(key))) return;
        button.IsEnabled = false;
        Report("Windows couldn’t open this settings page.", true);
    }

    // Only explicit pointer and keyboard gestures can commit a level. Both
    // paths stage a preview and make a single request when the gesture ends.
    private void Wire(Slider slider)
    {
        slider.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (slider.Template.FindName("PART_Track", slider) is not Track track || !Begin(slider)) return;
            _grabOffset = track.Thumb.IsMouseOver ? e.GetPosition(track.Thumb).X - track.Thumb.ActualWidth / 2 : 0;
            slider.Focus();
            if (!slider.CaptureMouse()) { CancelGesture(); return; }
            PointAt(slider, e);
        };
        slider.PreviewMouseMove += (_, e) =>
        {
            if (_editing == slider && slider.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
                PointAt(slider, e);
        };
        slider.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_editing != slider || !slider.IsMouseCaptured) return;
            e.Handled = true;
            PointAt(slider, e);
            Commit(slider);
        };
        slider.LostMouseCapture += (_, _) => { if (_editing == slider) CancelGesture(); };
        slider.LostKeyboardFocus += (_, _) => { if (_editing == slider) CancelGesture(); };
        slider.PreviewKeyDown += (_, e) =>
        {
            if (!LevelKey(e.Key)) return;
            e.Handled = true;
            if (Keyboard.Modifiers != ModifierKeys.None || slider.IsMouseCaptured || !Begin(slider)) return;
            Step(slider, e.Key);
        };
        slider.PreviewKeyUp += (_, e) =>
        {
            if (!LevelKey(e.Key) || _editing != slider || slider.IsMouseCaptured) return;
            e.Handled = true;
            Commit(slider);
        };
    }

    private static bool LevelKey(Key key) => key is Key.Left or Key.Right or Key.Down or Key.Up or
        Key.PageDown or Key.PageUp or Key.Home or Key.End;

    private bool Begin(Slider slider)
    {
        if (_session == null || _writing || !slider.IsEnabled || (_editing != null && _editing != slider)) return false;
        _editing = slider;
        return true;
    }

    private void PointAt(Slider slider, MouseEventArgs e)
    {
        if (slider.Template.FindName("PART_Track", slider) is not Track track) return;
        // Absolute position avoids double-counting a click if mouse-up arrives
        // before the thumb has been arranged at its new position.
        double width = track.ActualWidth - track.Thumb.ActualWidth;
        if (width <= 0) return;
        double offset = e.GetPosition(track).X - _grabOffset - track.Thumb.ActualWidth / 2;
        PreviewLevel(slider, (int)Math.Round(100 * Math.Clamp(offset / width, 0, 1)));
    }

    private void Step(Slider slider, Key key)
    {
        int current = (int)slider.Value;
        int change = key switch
        {
            Key.Home => -100, Key.End => 100, Key.PageUp => 10, Key.PageDown => -10,
            Key.Left or Key.Down => -1, _ => 1
        };
        int next = Math.Clamp(current + change, 0, 100);
        if (slider == Brightness && _panel?.Levels is { Count: > 0 } levels)
        {
            var options = levels.Where(value => change > 0 ? value > current : value < current);
            next = options.DefaultIfEmpty(current).MinBy(value => Math.Abs(value - next));
        }
        PreviewLevel(slider, next);
    }

    private void PreviewLevel(Slider slider, int next)
    {
        if (slider == Brightness && _panel?.Levels is { Count: > 0 } levels)
            next = levels.MinBy(value => Math.Abs(value - next));
        slider.Value = next;
        (slider == Volume ? VolumeText : slider == Brightness ? BrightnessText : _trackRows[slider].Text).Text = $"{next}%";
    }

    private void CancelGesture()
    {
        if (_editing is not { } slider) return;
        _editing = null;
        if (slider.IsMouseCaptured) slider.ReleaseMouseCapture();
        if (slider == Volume) ShowAudio(_audio);
        else if (slider == Brightness) ShowPanel(_panel);
        else if (_trackRows.TryGetValue(slider, out var track)) PreviewLevel(slider,track.Item.Level);
    }

    private void Commit(Slider slider)
    {
        if (_editing != slider) return;
        _editing = null;
        if (slider.IsMouseCaptured) slider.ReleaseMouseCapture();
        int value = (int)slider.Value;
        if (_trackRows.TryGetValue(slider,out var track) && value != track.Item.Level)
            ChangeSession(track.Item,value,null);
        if (slider == Volume && _audio is { } audio && value != audio.Volume)
            Change(() => _inputs.SetVolume(audio.DeviceId, value),
                () => _audio?.DeviceId == audio.DeviceId && _audio.Volume == value, "Volume updated.");
        else if (slider == Brightness && _panel is { } panel && value != panel.Brightness)
            Change(() => _inputs.SetBrightness(panel.DeviceId, value),
                () => _panel?.DeviceId == panel.DeviceId && _panel.Brightness == value, "Brightness updated.", display: true);
    }

    private void MuteClick(object sender, RoutedEventArgs e)
    {
        if (_audio is not { } audio) return;
        Change(() => _inputs.SetMute(audio.DeviceId, !audio.Muted),
            () => _audio?.DeviceId == audio.DeviceId && _audio.Muted != audio.Muted,
            audio.Muted ? "Sound unmuted." : "Sound muted.");
    }

    private async void Change(Func<bool> set, Func<bool> matches, string message, bool display = false)
    {
        if (_writing || _session == null || _editing != null) return;
        var token = _session.Token;
        _revision++;
        _writing = true;
        LockPage(true);
        RefreshButton.IsEnabled = false;
        MuteButton.IsEnabled = false;
        Report("Applying change…");
        try
        {
            bool accepted = await Task.Run(() => Probe(set), token);
            if (token.IsCancellationRequested) return;
            if (display)
            {
                var current = await Task.Run(() => Probe(_inputs.ReadBrightness), token);
                if (token.IsCancellationRequested) return;
                ShowPanel(current);
            }
            else
            {
                var current = await Task.Run(() => Probe(_inputs.ReadAudio), token);
                if (token.IsCancellationRequested) return;
                ShowAudio(current);
            }
            bool confirmed = accepted && matches();
            Report(confirmed ? message : "Couldn’t confirm the change. Check the current device and try again.", !confirmed);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _writing = false;
            LockPage(false);
            RefreshButton.IsEnabled = !_reading;
            if (_session != null)
            {
                if (token.IsCancellationRequested) Refresh();
                else MuteButton.IsEnabled = _audio != null;
            }
        }
    }
}
