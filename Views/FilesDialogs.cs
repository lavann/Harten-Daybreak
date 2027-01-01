using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    private Action<string>? _accept, _nameChanged;
    private RecycledItem[]? _recycled;
    private sealed record BinRow(RecycledItem Item)
    {
        public override string ToString() => $"{Item.DeletedUtc.ToLocalTime():G}    {Item.Path}";
    }
    private CancellationTokenSource? _previewJob;
    private int _dialog;

    private void SizePlan()
    {
        if (Plan.Items.Count == 0) { Plan.Visibility = Visibility.Collapsed; return; }
        Plan.Visibility = Visibility.Visible;
        int extra=ProjectMove.Visibility==Visibility.Visible || KeepBoth.Visibility==Visibility.Visible?40:0;
        if(CheckContents.Visibility==Visibility.Visible)extra+=34;
        Plan.Height = Math.Min(Plan.Items.Count * 38 + 6, Math.Max(48, Math.Min(380, ActualHeight - 276-extra)));
        if (_recycled != null) Plan.Height = Math.Max(74, Math.Min(456, ActualHeight - 230));
    }

    private void ShowDialogCard(string title, string description, string? name, string? action,
        Action<string>? accept, string[]? lines = null)
    {
        if (_writing || _closed) return;
        _dialog++;
        _accept = accept;
        ReviewVersions.Visibility=Visibility.Collapsed;
        ProjectMove.Visibility=Visibility.Collapsed;
        CheckContents.Visibility=KeepBoth.Visibility=Visibility.Collapsed;
        ProjectMove.IsChecked=false;
        _moveReview=null;
        _nameChanged = null;
        _recycled = null;
        _previewJob?.Cancel();
        bool preview = accept == null;
        Dialog.MaxWidth = preview ? 760 : lines != null ? 640 : 510;
        Dialog.VerticalAlignment = preview ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        DialogTitle.Text = title;
        DialogTitle.ToolTip = title;
        Explanation.Text = description;
        Explanation.ToolTip = description;
        Explanation.MaxHeight = Math.Max(36, Math.Min(95, ActualHeight * .18));
        Input.IsReadOnly = preview;
        Input.AcceptsReturn = preview;
        Input.TextWrapping = preview ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Input.VerticalScrollBarVisibility = preview ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Input.MaxLength = preview ? 0 : 255;
        Input.Text = name ?? "";
        Input.Visibility = name == null ? Visibility.Collapsed : Visibility.Visible;
        Input.VerticalContentAlignment = preview ? VerticalAlignment.Top : VerticalAlignment.Center;
        AutomationProperties.SetName(Input, preview ? "File preview" : title);
        Photo.Source = null;
        Photo.Visibility = Visibility.Collapsed;
        Cancel.Content = preview ? "Close" : "Cancel";
        Confirm.IsEnabled = true;
        Confirm.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        Confirm.Content = action;
        Confirm.Background = action==PermanentAction ? Theme.Danger : Theme.Accent;
        Confirm.Foreground = action==PermanentAction ? Theme.Surface : Theme.AccentInk;
        Confirm.ToolTip = action;
        Plan.ItemsSource = lines;
        SizePlan();
        Workspace.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        if (name != null && !preview)
        {
            Input.Focus();
            Input.SelectAll();
        }
        else Cancel.Focus();
    }

    private async Task PreviewFile(FileItem item)
    {
        string detail = $"{item.Type}   ·   {item.SizeLabel}   ·   {item.ModifiedLabel}";
        ShowDialogCard(item.Name, detail, "Reading preview…", null, null);
        if (Path.GetExtension(item.Name).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Input.Text = "Windows application\n" + item.Path + "\n\n" + (PreviewOnly
                ? "This desktop preview cannot launch programs."
                : "Double-click the file or press Enter in the file list to run it.");
            return;
        }
        if (item.OnlineOnly)
        {
            Input.Text = "Online only. Open this file in its default app to download it.";
            return;
        }
        int id = _dialog;
        using var job = _previewJob = new CancellationTokenSource();
        try
        {
            if (FileThumbnail.Supported(item))
            {
                var picture = await FileThumbnail.Load(item, 1600, job.Token);
                if (_closed || id != _dialog) return;
                if (picture != null)
                {
                    Photo.Source = picture;
                    Photo.Visibility = Visibility.Visible;
                    Input.Visibility = Visibility.Collapsed;
                    return;
                }
            }
            string? body = await Task.Run(() => CanExtract(item)
                ? FileArchive.Preview(item, job.Token) : FileBrowser.Preview(item, job.Token), job.Token)
                .WaitAsync(TimeSpan.FromSeconds(25), job.Token);
            if (_closed || id != _dialog) return;
            Input.Text = body ?? "No preview available for this file. Try Properties for more information.";
            Input.ScrollToHome();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex))
        {
            job.Cancel();
            if (id == _dialog) Input.Text = "Preview unavailable. " + ex.Message;
        }
        finally { if (_previewJob == job) _previewJob = null; }
    }

    private void PropertiesClick(object sender, RoutedEventArgs e)
    {
        if (!InfoButton.IsEnabled || Current.Selected is not { } item) return;
        var items = Current.Selection();
        if (items.Length > 1)
        {
            int folders = items.Count(i => i.IsFolder);
            decimal size = items.Sum(i => i.IsFolder ? 0m : i.Size);
            ShowDialogCard("Selection properties", $"{items.Length - folders:N0} files   ·   {folders:N0} folders   ·   {size:N0} bytes in selected files",
                string.Join(Environment.NewLine, items.Select(f => $"{f.Name}     {f.Type}     {f.SizeLabel}     {f.ModifiedLabel}")), null, null);
            return;
        }
        ShowDialogCard("Properties", item.Name, "", null, null);
        _ = ShowProperties(item);
    }

    private async Task ShowProperties(FileItem item)
    {
        int id = _dialog;
        var body = new StringBuilder().AppendLine("Location").AppendLine(item.Path)
            .AppendLine().AppendLine("Type").AppendLine(item.Type);
        if (!item.IsFolder) body.AppendLine().AppendLine("Size").AppendLine($"{item.Size:N0} bytes  ·  {item.SizeLabel}");
        body.AppendLine().AppendLine("Modified").AppendLine(item.ModifiedUtc.ToLocalTime().ToString("F", CultureInfo.CurrentCulture));
        Input.Text = body.ToString();
        if (item.OnShare) return;
        try
        {
            var extra = await Task.Run(() =>
            {
                if (!FileBrowser.IsCurrent(item)) throw new IOException("The item has changed. Refresh to check it again.");
                var fields = new StringBuilder().AppendLine().AppendLine("Created").AppendLine(File.GetCreationTime(item.Path).ToString("F"))
                    .AppendLine().AppendLine("Attributes").AppendLine(File.GetAttributes(item.Path).ToString());
                return fields.ToString();
            });
            if (!_closed && id == _dialog) Input.Text = body.Append(extra).ToString();
        }
        catch (Exception error) when (Expected(error)) { if (!_closed && id == _dialog) Input.Text += "\n" + error.Message; }
    }

    private void ShareClick(object sender, RoutedEventArgs e)
    {
        _drawer = false;
        Adapt();
        ShowDialogCard("Open network share", @"Enter \\server, an IP address or \\server\share. Windows uses your current access.",
            @"\\", "Open", path =>
            {
                string address;
                try { address = FileShares.Address(path.Trim()); }
                catch(ArgumentException) { ShowNotice(@"Enter \\server, \\server\share or a mapped network drive."); return; }
                if (!FileShares.IsMapped(address)) { ShowNotice(@"Enter a network server, share or mapped drive."); return; }
                _ = Current.Navigate(address);
            });
        Input.MaxLength = 32758;
        Input.CaretIndex = Input.Text.Length;
    }

    private async void BinClick(object sender, RoutedEventArgs e)
    {
        if (_writing || _closed) return;
        _drawer = false;
        Adapt();
        ShowDialogCard("Recycle Bin", "Reading local items…", null, "Restore…", _ => { });
        Dialog.MaxWidth = 760;
        Confirm.IsEnabled = false;
        int id = _dialog;
        using var job = _previewJob = new CancellationTokenSource();
        try
        {
            var rows = await Task.Run(() => FileRecycle.List(job.Token), job.Token);
            if (_closed || id != _dialog) return;
            Explanation.Text = rows.Length == 0 ? "No restorable items found on local drives." :
                $"{rows.Length:N0} restorable items · Select files or folders to return them to their original locations.";
            Explanation.ToolTip = Explanation.Text;
            _recycled = rows;
            Plan.ItemsSource = rows.Select(r => new BinRow(r)).ToArray();
            SizePlan();
            if (rows.Length > 0) Plan.Focus();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex))
        {
            if (!_closed && id == _dialog) Explanation.Text = "Couldn’t list deleted items. " + ex.Message;
        }
        finally { if (_previewJob == job) _previewJob = null; }
    }

    private void DismissCard()
    {
        _dialog++;
        _previewJob?.Cancel();
        _accept = _nameChanged = null;
        _moveReview=null;
        _recycled = null;
        Input.Text = "";
        Photo.Source = null;
        Plan.ItemsSource = null;
        Overlay.Visibility = Visibility.Collapsed;
        Workspace.IsEnabled = true;
        Current.Items.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => DismissCard();
    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        var accept = _accept;
        string value = Input.Text;
        if (accept == null || _writing || !Confirm.IsEnabled) return;
        if (_recycled != null)
        {
            var selection = Plan.SelectedItems.Cast<BinRow>().Select(row => row.Item).ToArray();
            if (selection.Length == 0) return;
            DismissCard();
            ShowDialogCard($"Restore {CountLabel(selection.Length)}?", "Return these to their original locations. No existing files will be overwritten.",
                null, "Restore", _ => Change("Restore", (token, progress) => _history.Restore(selection, token, progress), null),
                selection.Select(r => r.Path).ToArray());
            return;
        }
        DismissCard();
        accept(value);
    }
}
