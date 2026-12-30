using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Daybreak;

internal static class ThreadExportMenu
{
    private sealed record Target(string Id, string Title);
    private static Window? _menuOwner, _saving;
    internal static bool Holding(Window window) => _menuOwner == window || _saving == window;

    internal static void Attach(FrameworkElement row, string? id, string title)
    {
        if (row.ContextMenu?.Tag is Target old && old.Id == id && old.Title == title) return;
        if (row.ContextMenu is { Tag: Target } previous)
        {
            previous.IsOpen = false;
            row.ContextMenu = null;
        }
        if (id == null || AgentEntry.ConversationUrl(id) == null) return;
        var target = new Target(id,title);
        var menu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Tag = target };
        AutomationProperties.SetName(menu,"Export Codex conversation");
        menu.Opened += (_,_) => _menuOwner = Window.GetWindow(row);
        menu.Closed += (_,_) => _menuOwner = null;
        void Add(string label, ThreadFormat format, string description)
        {
            var item = new MenuItem { Header = label, ToolTip = description };
            item.Click += (_,_) =>
            {
                // A virtualised chooser row may now represent a different thread.
                if (row.ContextMenu != menu || !row.IsVisible || !row.IsEnabled || _saving != null ||
                    Window.GetWindow(row) is not { IsVisible:true } owner) return;
                _saving = owner;
                try { Save(owner,target,format); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                    or ArgumentException or COMException or NotSupportedException)
                {
                    if (owner.IsVisible) MessageBox.Show(owner, "Couldn’t open the export window. Try a local folder.",
                        "Export conversation",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                finally { _saving = null; }
            };
            menu.Items.Add(item);
        }
        Add("Export as HTML…",ThreadFormat.Html,"Offline reader with embedded screenshots and a switch for progress updates");
        Add("Export as Markdown…",ThreadFormat.Markdown,"Plain UTF-8 conversation, including code and progress updates, without image data");
        row.ContextMenu = menu;
    }

    private static void Save(Window owner, Target thread, ThreadFormat format)
    {
        bool html = format == ThreadFormat.Html;
        var picker = new SaveFileDialog
        {
            Title = html ? "Export Codex conversation as HTML" : "Export Codex conversation as Markdown",
            FileName = ThreadExport.Suggest(thread.Title,thread.Id,format),
            AddExtension = true, DefaultExt = ThreadExport.Extension(format), AddToRecent = false,
            Filter = html ? "HTML document (*.html)|*.html" : "Markdown document (*.md)|*.md",
            OverwritePrompt = false, CheckPathExists = true, RestoreDirectory = true
        };
        while (picker.ShowDialog(owner) == true)
        {
            if (File.Exists(picker.FileName) || Directory.Exists(picker.FileName))
            {
                MessageBox.Show(owner,"Choose a new name to keep the existing file.","Export conversation",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                continue;
            }
            Run(owner,thread,format,picker.FileName);
            break;
        }
    }

    private static void Run(Window owner, Target thread, ThreadFormat format, string path)
    {
        var window = new Window
        {
            Owner=owner, Title="Export conversation · Daybreak", ShowInTaskbar=false,
            Width=Math.Min(490,SystemParameters.WorkArea.Width), SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterScreen, ResizeMode=ResizeMode.NoResize,
            Background=Theme.Surface, Foreground=Theme.Ink, FontFamily=new FontFamily("Segoe UI"), FontSize=14
        };
        var title = new TextBlock { Text="Exporting conversation", FontSize=21, FontWeight=FontWeights.SemiBold };
        var name = new TextBlock { Text=thread.Title, TextTrimming=TextTrimming.CharacterEllipsis,
            Margin=new Thickness(0,6,0,14), Foreground=Theme.Muted };
        var bar = new ProgressBar { Height=6, Foreground=Theme.Accent, Background=Theme.Soft, BorderThickness=new Thickness(0) };
        var status = new TextBlock { Text="Reading visible messages from the local Codex session…",
            TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,12,0,12) };
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        var button = new Button { Content="Cancel", HorizontalAlignment=HorizontalAlignment.Right,
            Style=owner.TryFindResource("Pill") as Style, Background=Theme.Soft, Foreground=Theme.Ink };
        window.Content = new StackPanel { Margin=new Thickness(22), Children={title,name,bar,status,button} };
        using var stop = new CancellationTokenSource();
        bool busy = true, started = false;
        button.Click += (_,_) => window.Close();
        window.Closing += (_,e) =>
        {
            if (!busy) return;
            stop.Cancel();
            button.IsEnabled=false;
            status.Text="Cancelling…";
            e.Cancel=true;
        };
        window.Closed += (_,_) => stop.Cancel();
        window.ContentRendered += async (_,_) =>
        {
            if (started) return;
            started = true;
            var progress = new Progress<int>(n => { if (busy) bar.Value=n; });
            var token = stop.Token;
            try
            {
                var result = await Task.Run(() => ThreadExport.Save(thread.Id,thread.Title,format,path,token,progress));
                title.Text="Conversation saved";
                status.Text=$"{result.Messages:N0} messages · {result.Pictures:N0} embedded images" +
                    (result.OmittedPictures>0 ? $" · {result.OmittedPictures:N0} images omitted" : "") +
                    (result.SkippedRecords>0 ? $"\n{result.SkippedRecords:N0} incomplete or oversized records skipped." : "") +
                    "\n\n"+path;
            }
            catch (OperationCanceledException) { busy=false; if (window.IsVisible) window.Close(); return; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                title.Text="Couldn’t export conversation";
                status.Text=e is ExportProblem ? e.Message : "Check the session and choose a new file in a writable local folder.";
            }
            busy=false;
            bar.Visibility=Visibility.Collapsed;
            button.Content="Close";
            button.IsEnabled=button.IsDefault=button.IsCancel=true;
            button.Background=Theme.Accent;
            button.Foreground=Theme.AccentInk;
        };
        window.ShowDialog();
    }
}
