using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// One controller per Command Centre. Every monitor shares the same pin order.
// No extra polling or title capture. Only a click can launch a program.
internal sealed partial class TaskbarPinController(
    string folder, Action refresh, Func<string, bool> switchExisting,
    Func<LiveWindow, Task<TaskbarPin?>>? capture = null, TaskbarPins? pins = null)
{
    internal TaskbarPins Store { get; } = pins ?? new(folder);
    private readonly Dictionary<string, ImageSource> _icons = new();
    private readonly HashSet<string> _busy = [];

    internal bool Move(string source,string target,bool after)
    {
        if (!Store.Move(source,target,after)) { SaveError(); return false; }
        refresh();
        return true;
    }

    internal void Attach(Button button, string key, LiveWindow? window, ImageSource? image, TaskbarReorder? reorder=null)
    {
        // Keep the exact command the user saw while a popup is open. A
        // delayed click must never toggle a replacement pin.
        var menu = new ContextMenu { Style = (Style)MenuStyles["JumpMenu"] };
        var item = new MenuItem { Style = (Style)MenuStyles["JumpCommand"] };
        TaskbarPin? selected = null;
        void Present()
        {
            selected = Store.Find(key);
            item.Header = selected == null ? "Pin to taskbar" : "Unpin from taskbar";
            item.Icon = PinGlyph(selected != null);
            item.IsEnabled = !_busy.Contains(key) && (selected != null || window != null);
            AutomationProperties.SetName(item, (string)item.Header);
        }
        Present();
        menu.Opened += (_, _) =>
        {
            Present();
            PopulateJumpList(menu, button, key, window, selected);
            if (reorder==null) return;
            int index=1;
            void AddMove(string name,string glyph,int delta)
            {
                if (!reorder.CanMove(button,delta)) return;
                var choice=Entry(name,glyph);
                choice.InputGestureText=delta<0 ? "Ctrl+Shift+Left" : "Ctrl+Shift+Right";
                choice.Click+=(_,_)=>reorder.Move(button,delta);
                menu.Items.Insert(index++,choice);
            }
            AddMove("Move left","\uE72B",-1);
            AddMove("Move right","\uE72A",1);
        };
        menu.Closed += (_, _) => ClearJumpList(menu);
        item.Click += async (_, _) =>
        {
            if (!button.IsEnabled || !button.IsVisible || Store.Find(key) != selected || !_busy.Add(key)) return;
            try
            {
                if (selected != null)
                {
                    if (!Store.Remove(selected)) { SaveError(); return; }
                    _icons.Remove(key);
                }
                else if (window != null)
                {
                    if (Store.Items.Count >= TaskbarPins.Limit)
                    {
                        Warn($"You can pin up to {TaskbarPins.Limit} apps. Unpin one before adding another.");
                        return;
                    }
                    var pin = await (capture ?? Capture)(window);
                    if (!button.IsEnabled || !button.IsVisible) return;
                    if (pin == null || pin.Key != key)
                    {
                        Warn("Daybreak couldn't verify a local launch target for this window. Try pinning the app from its main window.");
                        return;
                    }
                    if (!Store.Add(pin)) { SaveError(); return; }
                    if (image != null) _icons[key] = image;
                }
                refresh();
            }
            catch (Exception e) when (Unavailable(e)) { SaveError(); }
            finally { _busy.Remove(key); }
        };
        menu.Items.Add(item);
        button.ContextMenu = menu;
        AutomationProperties.SetHelpText(button, reorder==null ?
            "Right-click or press Shift+F10 to pin or unpin this app and see available actions." :
            "Drag or use Ctrl+Shift+Left or Right to reorder. Right-click or press Shift+F10 for more actions.");
    }

    private static TextBlock PinGlyph(bool pinned) => new()
    {
        Text = pinned ? "\uE77A" : "\uE718", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        Foreground = Theme.Accent, FontSize = 15
    };

    private static async Task<TaskbarPin?> Capture(LiveWindow window)
    {
        if (!WorkspaceWindows.CanArrange(window) || window.ImagePath is not { } path) return null;
        await AppCatalog.GetAsync(CancellationToken.None);
        return await Task.Run(() =>
        {
            string key = window.Info.AppKey;
            string name = window.Info.App;
            if (Path.GetFileName(path).Equals("chrome.exe", StringComparison.OrdinalIgnoreCase))
                return ChromeProfiles.Discover(AppCatalog.ChromeModels()).ContainsKey(key)
                    ? new TaskbarPin(key, name, ChromeProfile: true) : null;
            if (AppCatalog.ForWindow(key) is { } app) return new TaskbarPin(key, name, app.Id);
            // A host process cannot relaunch an individual packaged app.
            if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) ||
                path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return null;
            using var image = TaskbarPin.OpenImage(path);
            return image == null ? null : new TaskbarPin(key, name, Executable: path, Fingerprint: TaskbarPin.Hash(image));
        });
    }

    internal async void Open(Button button, TaskbarPin pin)
    {
        if (!button.IsVisible || !button.IsEnabled || Store.Find(pin.Key) != pin || !_busy.Add(pin.Key)) return;
        try
        {
            if (switchExisting(pin.Key)) return;
            await Launch(pin, () => button.IsVisible && button.IsEnabled && Store.Find(pin.Key) == pin &&
                !switchExisting(pin.Key));
        }
        catch (Exception e) when (Unavailable(e)) { OpenError(); }
        finally { _busy.Remove(pin.Key); }
    }

    private static async Task Launch(TaskbarPin pin, Func<bool> current)
    {
        bool launched;
        if (pin.Executable is { } path)
        {
            using var image = await Task.Run(() => VerifyImage(pin));
            if (!current()) return;
            if (image == null) { OpenError(); return; }
            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!
            });
            launched = process != null;
        }
        else
        {
            await AppCatalog.GetAsync(CancellationToken.None, refresh: true);
            if (!current()) return;
            launched = pin.ChromeProfile ? ChromeProfiles.Open(pin.Key, AppCatalog.ChromeModels()) :
                AppCatalog.ForWindow(pin.Key) is { } app && app.Id == pin.CatalogId && AppCatalog.Launch(app);
        }
        if (!launched) OpenError();
        else await Task.Delay(900);
    }

    private static FileStream? VerifyImage(TaskbarPin pin)
    {
        var image = TaskbarPin.OpenImage(pin.Executable!);
        if (image == null) return null;
        try { if (TaskbarPin.Hash(image) == pin.Fingerprint) return image; }
        catch { image.Dispose(); throw; }
        image.Dispose();
        return null;
    }

    internal async void SetIcon(Button target, TaskbarPin pin, Image icon, TextBlock fallback)
    {
        if (!_icons.TryGetValue(pin.Key, out var source))
        {
            try
            {
                if (pin.Executable == null) await AppCatalog.GetAsync(CancellationToken.None);
                source = await Task.Run(() => LoadIcon(pin));
                if (source == null || Store.Find(pin.Key) != pin || !target.IsEnabled) return;
                _icons[pin.Key] = source;
            }
            catch (Exception e) when (Unavailable(e)) { return; }
        }
        icon.Source = source;
        fallback.Visibility = Visibility.Collapsed;
    }

    private static ImageSource? LoadIcon(TaskbarPin pin)
    {
        static BitmapSource Copy(nint handle)
        {
            var result = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            result.Freeze();
            return result;
        }
        if (pin.Executable != null)
        {
            using var verified = VerifyImage(pin);
            if (verified == null) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(pin.Executable);
            return icon == null ? null : Copy(icon.Handle);
        }
        var id = AppCatalog.IconId(pin.Key, pin.CatalogId, pin.ChromeProfile);
        if (id == null) return null;
        var data = GCHandle.Alloc(id, GCHandleType.Pinned);
        try
        {
            // SHGFI_PIDL | SHGFI_ICON. The caller owns the returned icon.
            if (SHGetFileInfoW(data.AddrOfPinnedObject(), 0, out var info,
                (uint)Marshal.SizeOf<FileInfoNative>(), 0x108) == 0 || info.Icon == 0) return null;
            try { return Copy(info.Icon); }
            finally { DestroyIcon(info.Icon); }
        }
        finally { data.Free(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoNative
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint SHGetFileInfoW(nint item, uint attributes, out FileInfoNative info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException
        or System.Security.SecurityException or NotSupportedException or InvalidOperationException or ExternalException or Win32Exception;
    private static void Warn(string text) => MessageBox.Show(text, "Daybreak taskbar", MessageBoxButton.OK, MessageBoxImage.Information);
    private static void SaveError() => Warn("Couldn't update the taskbar pins. Check taskbar-pins.json in Daybreak’s settings folder.");
    private static void OpenError() => Warn("The pinned app is unavailable or has changed. Open it normally, then unpin and pin it again.");
}

internal sealed partial class CommandBar
{
    private TaskbarPinController? _pins;
    private TaskbarPins? _workspacePins;
    internal void UseWorkspacePins(TaskbarPins? pins)
    {
        if (_closing || ReferenceEquals(_workspacePins, pins)) return;
        _pins?.CloseJumpList();
        _switcher?.Close();
        _workspacePins = pins;
        _pins = null;
        PresentRunningApps();
    }

    private TaskbarPinController? ActivePins => !_profile.ShowTaskbar || !_profile.ShowRunningApps ? null :
        _pins ??= new TaskbarPinController(Profile.Folder, PresentRunningApps, key =>
        {
            if (_closing || !_profile.ShowRunningApps || !HasTaskbar || _unavailable ||
                !IsEnabled || AllowPanelOpening?.Invoke() == false) return true;
            var group = _groups.FirstOrDefault(g => g.Key == key);
            if (group == null) return false;
            ChooseApp(group);
            return true;
        }, pins: _workspacePins)
        {
            Jumps = new(() => !_closing && _profile.TaskbarJumpLists && _profile.ShowRunningApps &&
                              HasTaskbar && !_unavailable && IsEnabled && !_activating,
                () => _profile.PrivateWindows || _profile.PulsePrivate,
                key => _groups.FirstOrDefault(g => g.Key == key),
                target =>
                {
                    if (AllowPanelOpening?.Invoke() != false) ActivateWindow(target);
                })
        };
}
