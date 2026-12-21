using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App : Application
{
    private Profile _profile = new();
    private readonly MachineMeter _meter = new();
    private readonly List<DesktopHost> _hosts = [];
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromSeconds(2) };
    private Board _board = null!;
    private Window _preview = null!;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _icon;
    private CancellationTokenSource? _weather;
    private DateTimeOffset _nextForecast = DateTimeOffset.MinValue;
    private bool _sampling, _dialogOpen;
    private Mutex? _instance;
    private Rect _area;
    private bool Desktop => _hosts.Count > 0;
    private Window? DialogOwner => Desktop ? null : _preview;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--render", var path])
        {
            try { RenderExample(path); Shutdown(0); }
            catch (Exception error) { Console.Error.WriteLine(error); Shutdown(1); }
            return;
        }

        _instance = new Mutex(false, @"Local\Harten.Daybreak.448a3004", out var created);
        if (!created)
        {
            MessageBox.Show("Daybreak is running. Double-click the sunrise icon in the system tray to open it.", "Harten Daybreak");
            Shutdown();
            return;
        }
        try { _profile = Profile.Load(Profile.Folder); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show("Daybreak couldn't read its settings. The original file is untouched. Check or rename state.json in\n" + Profile.Folder, "Harten Daybreak");
            Shutdown(1);
            return;
        }

        _board = NewBoard();
        _board.Command = Dispatch;
        _board.ShowProfile(_profile, false);
        _board.ShowWeather(null, _profile.Weather);
        var area = SystemParameters.WorkArea;
        _preview = new Window
        {
            Title = "Harten Daybreak   ·   Preview",
            Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Daybreak.ico")),
            Content = _board, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = Math.Min(1536, area.Width * .94), Height = Math.Min(900, area.Height * .92),
            MinWidth = Math.Min(area.Width, 740), MinHeight = Math.Min(area.Height, 492)
        };
        _preview.Closed += (_, _) => Shutdown();
        _preview.PreviewKeyDown += (_, key) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (key.Key == Key.K) Dispatch("search");
            else if (key.Key == Key.OemComma) Dispatch("settings");
            else return;
            key.Handled = true;
        };
        MainWindow = _preview;
        CreateTray();
        _preview.Show();
        _pulse.Tick += Pulse;
        _pulse.Start();
        Pulse(null, EventArgs.Empty);
    }

    private static Board NewBoard()
    {
        var picture = new BitmapImage(new Uri("pack://application:,,,/Assets/Daybreak.png"));
        return new Board { Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } };
    }

    // Render the actual controls with sample data, without reading a profile,
    // calling the weather service, touching Explorer or displaying any window.
    private static void RenderExample(string path)
    {
        var board = NewBoard();
        board.ShowProfile(new Profile
        {
            Weather = true, Tasks = ["Morning walk", "Water plants", "Buy coffee"],
            Note = "Take the long way home by the lake.",
            Edited = new DateTimeOffset(new DateTime(2025, 10, 14, 8, 16, 0, DateTimeKind.Local))
        }, false);
        board.Tick(new DateTime(2025, 10, 14, 8, 21, 0));
        board.ShowWeather(new Forecast(13, 3));
        board.Readings([9, 61, 42, 2]);
        var size = new Size(1728, 972);
        board.Measure(size);
        board.Arrange(new Rect(size));
        board.UpdateLayout();
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(board);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        png.Save(stream);
    }

    private void CreateTray()
    {
        using var iconFile = GetResourceStream(new Uri("Assets/Daybreak.ico", UriKind.Relative)).Stream;
        _icon = new System.Drawing.Icon(iconFile, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        void Add(string label, string command) => menu.Items.Add(label, null, (_, _) => Dispatcher.InvokeAsync(() => Dispatch(command)));
        Add("Open preview", "preview");
        Add("Show desktop widgets", "desktop");
        Add("Settings", "settings");
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add("Quit Harten Daybreak", "exit");
        _tray = new Forms.NotifyIcon { Text = "Harten Daybreak", Icon = _icon, ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(() => Dispatch("preview"));
    }

    private void Dispatch(string key)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            switch (key)
            {
                case "switch": if (Desktop) ShowPreview(); else ShowDesktop(); break;
                case "preview": ShowPreview(); break;
                case "desktop": ShowDesktop(); break;
                case "settings":
                    var settings = new Settings(_profile, DialogOwner);
                    if (settings.ShowDialog() == true && Commit(settings.Result))
                    {
                        _weather?.Cancel();
                        _nextForecast = DateTimeOffset.MinValue;
                        _board.ShowWeather(null, _profile.Weather);
                        if (Desktop) ShowDesktop();
                        Pulse(null, EventArgs.Empty);
                    }
                    break;
                case "search": Launcher.Show(DialogOwner); break;
                case "note":
                    var draft = _profile.Note;
                    while (Editors.Note(DialogOwner, draft) is string note && note != _profile.Note)
                    {
                        if (Commit(_profile with { Note = note, Edited = DateTimeOffset.Now })) break;
                        draft = note;
                    }
                    break;
                case "reminders":
                    var reminders = _profile.Tasks;
                    while (Editors.Reminders(DialogOwner, reminders) is { } list)
                    {
                        if (Commit(_profile with { Tasks = list })) break;
                        reminders = list;
                    }
                    break;
                case "exit": Shutdown(); break;
                default: SystemLinks.Open(key); break;
            }
        }
        finally { _dialogOpen = false; }
    }

    private bool Commit(Profile next)
    {
        try { next.Save(Profile.Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Daybreak could not save your changes. Check free space and access to\n" + Profile.Folder, "Harten Daybreak");
            return false;
        }
        _profile = next;
        _board.ShowProfile(next, Desktop);
        return true;
    }

    private void ShowDesktop()
    {
        ReleaseDesktop();
        _preview.Hide();
        _board.ShowProfile(_profile, true);
        _area = SystemParameters.WorkArea;
        var rects = Board.Layout(_area.Width, _area.Height, _profile.Scale);
        for (int i = 0; i < _board.Groups.Length; i++)
        {
            var group = _board.Groups[i];
            _board.Children.Remove(group);
            rects[i].Offset(_area.X, _area.Y);
            var host = new DesktopHost(group, rects[i]);
            _hosts.Add(host);
            if (group.Visibility != Visibility.Visible) continue;
            host.Show();
            host.SendBack();
        }
    }

    private void ReleaseDesktop()
    {
        foreach (var host in _hosts) host.Release();
        _hosts.Clear();
    }

    private void ShowPreview()
    {
        if (Desktop)
        {
            ReleaseDesktop();
            foreach (var part in _board.Groups) _board.Children.Add(part);
            _board.ShowProfile(_profile, false);
        }
        _preview.Show();
        if (_preview.WindowState == WindowState.Minimized) _preview.WindowState = WindowState.Normal;
        _preview.Activate();
    }

    private async void Pulse(object? sender, EventArgs e)
    {
        _board.Tick(DateTime.Now);
        if (Desktop && !_dialogOpen && _area != SystemParameters.WorkArea) ShowDesktop();
        if (_profile.Weather && DateTimeOffset.UtcNow >= _nextForecast) RefreshWeather();
        if (_sampling || (!Desktop && _preview.WindowState == WindowState.Minimized)) return;
        _sampling = true;
        try { _board.Readings(await Task.Run(_meter.Sample)); }
        finally { _sampling = false; }
    }

    private async void RefreshWeather()
    {
        _nextForecast = DateTimeOffset.UtcNow.AddMinutes(30);
        _weather?.Cancel();
        _weather?.Dispose();
        _weather = new CancellationTokenSource();
        var token = _weather.Token;
        var result = await WeatherClient.FetchAsync(_profile.Latitude, _profile.Longitude, token);
        if (!token.IsCancellationRequested) _board.ShowWeather(result);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pulse.Stop();
        _weather?.Cancel();
        _weather?.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _icon?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
