using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed record JumpActions(Func<bool> Enabled, Func<bool> Private, Func<string, SwitchGroup?> Group,
    Action<LiveWindow> Switch, Func<string, string?, byte[]?, CancellationToken, Task<JumpDestinations>>? Read = null);

internal sealed partial class TaskbarPinController
{
    private static readonly ResourceDictionary MenuStyles = new()
    {
        Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml")
    };

    internal JumpActions? Jumps { get; init; }
    private ContextMenu? _popup;
    private CancellationTokenSource? _lookup;
    private int _generation;

    internal void CloseJumpList()
    {
        _generation++;
        if (_popup is { } menu)
        {
            menu.IsOpen = false;
            ClearJumpList(menu);
        }
    }

    private void ClearJumpList(ContextMenu menu)
    {
        if (_popup == menu)
        {
            _lookup?.Cancel();
            _lookup?.Dispose();
            _lookup = null;
            _popup = null;
        }
        // Keep Pin/Unpin in its original slot. Do not keep destinations or
        // window titles on a long-lived taskbar button after its menu closes.
        while (menu.Items.Count > 1) menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    private static MenuItem Entry(string title, string glyph, string? tip = null)
    {
        var entry = new MenuItem
        {
            Style = (Style)MenuStyles["JumpCommand"],
            Header = new TextBlock { Text = title, MaxWidth = 305, TextTrimming = TextTrimming.CharacterEllipsis },
            Icon = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15, Foreground = Theme.Accent
            },
            ToolTip = tip ?? title
        };
        AutomationProperties.SetName(entry, title);
        return entry;
    }

    private static MenuItem Heading(string text) => new()
    {
        Style = (Style)MenuStyles["JumpHeading"], Header = text
    };

    private async void PopulateJumpList(ContextMenu menu, Func<bool> available, string key,
        LiveWindow? source, TaskbarPin? pin)
    {
        CloseJumpList();
        if (Jumps is not { } jumps || !jumps.Enabled()) return;
        int generation = _generation;
        _popup = menu;
        var group = jumps.Group(key);
        bool privacy = jumps.Private();
        bool Current() => generation == _generation && available() &&
            jumps.Enabled() && privacy == jumps.Private() && Store.Find(key) == pin &&
            (source == null || jumps.Group(key)?.Windows.Any(w => JumpLists.SameWindow(source, w)) == true);

        if (!Current()) return;
        var example = source ?? group?.Windows.FirstOrDefault();
        if (pin != null || example?.ImagePath != null)
        {
            var launch = Entry(pin?.ChromeProfile == true || example?.Info.App == ChromeProfiles.Browser
                ? "New window" : "Launch app", "\uE8A7", "Open the app again. Some apps reuse the current window.");
            launch.Click += async (_, _) =>
            {
                if (!Current() || !_busy.Add(key)) return;
                try
                {
                    var target = pin ?? await Capture(example!);
                    if (!Current()) return;
                    if (target is not { Valid: true } || target.Key != key) { OpenError(); return; }
                    await Launch(target, Current);
                }
                catch (Exception error) when (Unavailable(error)) { OpenError(); }
                finally { _busy.Remove(key); }
            };
            menu.Items.Add(launch);
        }

        if (group is { Windows.Count: > 0 })
        {
            var close=Entry(group.Windows.Count==1?"Close window":"Close all windows","\uE8BB","Ask the app to close. Unsaved work may require confirmation.");
            close.Click+=(_,_)=>{
                if(!Current())return;
                if(group.Windows.Count>1 && MessageBox.Show($"Ask {group.Name} to close {group.Windows.Count} windows?",
                    "Daybreak taskbar",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                foreach(var w in group.Windows)
                    if(jumps.Group(key)?.Windows.Any(live=>JumpLists.SameWindow(w,live))==true)WorkspaceWindows.RequestClose(w);
            };
            menu.Items.Add(close);
            menu.Items.Add(Heading($"Open windows · {group.Windows.Count}"));
            for (int i = 0; i < Math.Min(group.Windows.Count, 6); i++)
            {
                var row = group.Windows[i];
                int number = i < group.WindowNumbers.Count ? group.WindowNumbers[i] : i + 1;
                string title = privacy || string.IsNullOrWhiteSpace(row.Title) ? $"Window {number}" : row.Title;
                var entry = Entry(title, row.Info.State == "Minimized" ? "\uE921" : "\uE737");
                entry.Click += (_, _) =>
                {
                    if (Current() && jumps.Group(key)?.Windows.FirstOrDefault(w => JumpLists.SameWindow(row, w)) is { } live)
                        jumps.Switch(live);
                };
                menu.Items.Add(entry);
            }
            if (group.Windows.Count > 6)
            {
                var more = Entry("All windows", "\uE8F1");
                more.Click += (_, _) => { if (Current()) switchExisting(key); };
                menu.Items.Add(more);
            }
        }

        if (privacy) return;
        string? model = example?.AppUserModelId;
        if (model == null && pin?.CatalogId == null) return;
        _lookup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var token = _lookup.Token;
        try
        {
            byte[]? pidl = null;
            if (model == null && pin?.CatalogId != null)
            {
                await AppCatalog.GetAsync(token);
                if (!Current() || !menu.IsOpen || token.IsCancellationRequested) return;
                pidl = AppCatalog.IconId(key, pin.CatalogId, false);
            }
            var recent = await (jumps.Read ?? JumpLists.Read)(key, model, pidl, token).WaitAsync(token);
            if (!Current() || !menu.IsOpen || token.IsCancellationRequested || recent.Items.Count == 0) return;
            menu.Items.Add(Heading(recent.Title));
            foreach (var file in recent.Items)
            {
                string path = file.Path;
                var entry = Entry(file.Name, file.IsFolder ? "\uE8B7" : "\uE8A5", path);
                AutomationProperties.SetHelpText(entry, path);
                entry.Click += async (_, _) =>
                {
                    if (!Current()) return;
                    try
                    {
                        bool valid = await Task.Run(() => FileBrowser.IsCurrent(file));
                        if (!Current()) return;
                        if (valid)
                        {
                            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
                            return;
                        }
                    }
                    catch (Exception error) when (Unavailable(error)) { }
                    Warn("This item changed or is unavailable. Reopen the jump list and try again.");
                };
                menu.Items.Add(entry);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException || Unavailable(e))
        {
            // A slow or unsupported document list never disables the other commands.
        }
    }
}
