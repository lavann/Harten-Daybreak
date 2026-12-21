using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal static class Launcher
{
    internal static void Show(Window? owner) => new SearchWindow(owner).ShowDialog();

    private sealed record Entry(string Name, string Source, string Target, string Glyph, bool Shortcut = false);

    private static List<Entry> BuiltIns()
    {
        string system = Environment.SystemDirectory;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return
        [
            new("File Explorer", "Windows", Path.Combine(windows, "explorer.exe"), "\uE8B7"),
            new("Notepad", "Windows", Path.Combine(system, "notepad.exe"), "\uE70B"),
            new("Calculator", "Windows", Path.Combine(system, "calc.exe"), "\uE8EF"),
            new("Task Manager", "Windows", Path.Combine(system, "Taskmgr.exe"), "\uE9D9"),
            new("Settings", "Windows", "ms-settings:", "\uE713")
        ];
    }

    private static List<Entry> ReadStartMenu(CancellationToken token)
    {
        var entries = new List<Entry>();
        foreach (var folder in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
        {
            if (token.IsCancellationRequested) break;
            string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            string source = folder == Environment.SpecialFolder.StartMenu ? "My shortcuts" : "All users";
            AddShortcuts(path, source, entries, token);
        }
        return entries;
    }

    // Read names only. Asking the shell for a link's icon could resolve its target.
    private static void AddShortcuts(string root, string source, List<Entry> entries, CancellationToken token)
    {
        try
        {
            if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed) return;

            for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 16,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };
            foreach (string path in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                if (token.IsCancellationRequested) return;
                string name = Path.GetFileNameWithoutExtension(path);
                if (!string.IsNullOrWhiteSpace(name))
                    entries.Add(new Entry(name, source, path, "\uE8A7", true));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A missing, redirected or inaccessible Start menu should leave Windows apps usable.
        }
    }

    private static Entry[] Matches(List<Entry> entries, string query)
    {
        query = query.Trim();
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return entries.Where(x => words.All(word => x.Name.Contains(word, comparison)))
            .OrderBy(x => x.Name.Equals(query, comparison) ? 0 : x.Name.StartsWith(query, comparison) ? 1 : 2)
            .ThenBy(x => x.Shortcut)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private sealed class SearchWindow : Window
    {
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x0D, 0x20, 0x2D));
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x05, 0x6D, 0x79));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x50, 0x69, 0x75));
        private static readonly Brush Highlight = new SolidColorBrush(Color.FromRgb(0xDA, 0xF2, 0xF3));
        private readonly TextBox search = new()
        {
            FontSize = 18, BorderThickness = new Thickness(0), Padding = new Thickness(0, 3, 0, 3),
            MaxLength = 160, CaretBrush = Accent, Foreground = Ink
        };
        private readonly TextBlock status = new() { Foreground = Muted, Margin = new Thickness(4, 14, 0, 8) };
        private readonly StackPanel rows = new();
        private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly List<Entry> entries = BuiltIns();
        private readonly CancellationTokenSource stop = new();
        private Entry[] matches = [];
        private int selected = -1;
        private bool scanning = true;

        internal SearchWindow(Window? owner)
        {
            Title = "Search apps · Harten Daybreak";
            if (owner?.IsVisible == true) Owner = owner;
            ShowInTaskbar = Owner is null;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = Math.Min(540, SystemParameters.WorkArea.Width);
            Height = Math.Min(474, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(360, Width);
            MinHeight = Math.Min(300, Height);
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF9, 0xFB));
            Foreground = Ink;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            UseLayoutRounding = true;

            var root = new DockPanel { Margin = new Thickness(20, 18, 20, 14) };
            Content = root;
            var field = new DockPanel();
            field.Children.Add(Symbol("\uE721"));
            AutomationProperties.SetName(search, "Search apps by name");
            field.Children.Add(search);
            var outline = new Border
            {
                Background = Brushes.White, BorderBrush = Accent, BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 12, 8), Child = field
            };
            DockPanel.SetDock(outline, Dock.Top);
            root.Children.Add(outline);
            DockPanel.SetDock(status, Dock.Top);
            root.Children.Add(status);
            var keys = new TextBlock
            {
                Text = "↑ ↓   Navigate        Enter   Open        Esc   Close",
                FontSize = 12, Foreground = Muted, Margin = new Thickness(4, 12, 0, 0)
            };
            DockPanel.SetDock(keys, Dock.Bottom);
            root.Children.Add(keys);
            scroll.Content = rows;
            root.Children.Add(scroll);

            search.TextChanged += (_, _) => Refresh();
            PreviewKeyDown += Navigate;
            Loaded += LoadShortcuts;
            Closed += (_, _) => { stop.Cancel(); stop.Dispose(); };
            Refresh();
        }

        private async void LoadShortcuts(object sender, RoutedEventArgs args)
        {
            search.Focus();
            var token = stop.Token;
            var results = await Task.Run(() => ReadStartMenu(token));
            if (token.IsCancellationRequested) return;
            var current = selected >= 0 ? matches[selected] : null;
            entries.AddRange(results);
            scanning = false;
            Refresh(current);
        }

        private static TextBlock Symbol(string glyph) => new()
        {
            Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 17, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };

        private void Refresh(Entry? preserve = null)
        {
            const int limit = 48;
            matches = Matches(entries, search.Text);
            int visible = Math.Min(matches.Length, limit);
            status.Text = scanning ? "Looking for Start menu shortcuts…" :
                matches.Length == 0 ? "No apps found. Try a shorter name." :
                matches.Length > limit ? $"Showing {limit} of {matches.Length}  ·  Type to narrow your search" :
                matches.Length == 1 ? "1 result" : $"{matches.Length} results";

            selected = -1;
            rows.Children.Clear();
            scroll.ScrollToTop();
            for (int i = 0; i < visible; i++)
                rows.Children.Add(Row(matches[i], i));
            int index = preserve == null ? -1 : Array.IndexOf(matches, preserve);
            if (visible > 0) Select(index >= 0 && index < visible ? index : 0);
        }

        private Button Row(Entry entry, int index)
        {
            var line = new DockPanel();
            line.Children.Add(Symbol(entry.Glyph));
            var source = new TextBlock
            {
                Text = entry.Source, FontSize = 12, Foreground = Muted,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
            };
            DockPanel.SetDock(source, Dock.Right);
            line.Children.Add(source);
            line.Children.Add(new TextBlock
            {
                Text = entry.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Foreground = Ink
            });
            var button = new Button
            {
                Style = TryFindResource("Flat") as Style, Background = Brushes.Transparent, Content = line,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14, 0, 14, 0),
                Height = 44, ToolTip = entry.Name
            };
            AutomationProperties.SetName(button, $"{entry.Name}, {entry.Source}");
            button.GotKeyboardFocus += (_, _) => Select(index);
            button.Click += (_, _) => Open(entry);
            return button;
        }

        private void Select(int index)
        {
            if (selected >= 0) ((Button)rows.Children[selected]).Background = Brushes.Transparent;
            selected = index;
            var row = (Button)rows.Children[index];
            row.Background = Highlight;
            row.BringIntoView();
        }

        private void Navigate(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.Escape) Close();
            else if (selected < 0) return;
            else if (e.Key == Key.Enter) Open(matches[selected]);
            else if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
            {
                int step = e.Key is Key.Up or Key.Down ? 1 : Math.Max(1, (int)(scroll.ViewportHeight / 44));
                if (e.Key is Key.Up or Key.PageUp) step = -step;
                search.Focus();
                Select(Math.Clamp(selected + step, 0, rows.Children.Count - 1));
            }
            else return;
            e.Handled = true;
        }

        private void Open(Entry entry)
        {
            // Only an explicit activation reaches here. Search text is never passed to Windows.
            try
            {
                using var process = Process.Start(new ProcessStartInfo(entry.Target)
                {
                    UseShellExecute = entry.Shortcut || entry.Target == "ms-settings:"
                });
                Close();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                status.Text = "Windows could not open this app. Try another shortcut.";
                search.Focus();
            }
        }
    }
}
