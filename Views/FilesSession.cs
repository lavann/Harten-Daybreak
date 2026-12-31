using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Daybreak;

internal sealed partial class FilePane
{
    internal FilesPane? CaptureLocation()
    {
        if (Folder is not { } path || FileShares.IsMapped(path)) return null;
        var pane = new FilesPane(path, _order, _descending);
        return pane.Valid ? pane : null;
    }

    internal void RestoreLocation(FilesSession.ReadyPane ready)
    {
        // Preserve interactive filters and selections in already-open tabs.
        if (Folder != null && (Query.Text.Length != 0 || SelectedCount != 0)) return;
        _setting = true;
        try
        {
            _history.Visit(ready.Listing.Path);
            SetSort(ready.View.Sort, ready.View.Descending);
            Present(ready.Listing, ready.Items, "", null);
            UpdateButtons();
        }
        finally { _setting = false; }
    }
}

internal sealed partial class FilesWindow
{
    internal bool SessionStart { get; init; }
    private Page? _sessionSeed;
    private Task? _opening;
    private CancellationTokenSource? _tabRestore;
    private string? _sessionNotice;
    private bool EditingFiles => _writing || _pending != null || _folderSearch != null ||
        Overlay.Visibility == Visibility.Visible || _pages.SelectMany(p => p.Panes()).Any(p =>
            p.Loading || p.Address.Visibility == Visibility.Visible);
    internal bool SessionBusy => _closed || _current == null || _tabRestore != null || EditingFiles;

    internal FilesSession? CaptureSession()
    {
        if (_closed || PrivateSearch || _tabRestore != null) return null;
        var tabs = _pages.Select(page => (Page: page, Tab: FilesTab.Available(page.First.CaptureLocation(),
            page.Second?.CaptureLocation(), page.Active == page.Second))).Where(item => item.Tab != null).ToArray();
        if (tabs.Length == 0) return null;
        int active = Array.FindIndex(tabs, item => item.Page == _current);
        return new(tabs.Select(item => item.Tab!).ToArray(), Math.Max(0, active), _largeThumbnails) { SmallThumbnails = _viewMode == 1 };
    }

    internal async Task<string> RestoreSessionAsync(FilesSession state)
    {
        if (_tabRestore != null || _closed || PrivateSearch || !state.Valid) return "Files session unavailable.";
        using var job = _tabRestore = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await (_opening ??= OpenFirstPage(false));
            if (_closed || EditingFiles) return "Files is busy. Finish the current operation and retry.";
            // Stage results in the background. Keep the current pages usable
            // and don't replace an edit that began during a slow device check.
            var original = _current;
            var token = job.Token;
            bool hidden = ShowHidden;
            var available = await Task.Run(() => state.Prepare(token, hidden), token).WaitAsync(token);
            if (_closed || EditingFiles || _current != original)
                return "Files changed during restore. Try again.";
            var existing = _pages.ToList();
            var seed = _sessionSeed != null && existing.Contains(_sessionSeed) && _sessionSeed.First.Folder == null &&
                _sessionSeed.Second == null ? _sessionSeed : null;
            if (available.Count == 0)
            {
                const string unavailable = "No saved Files folders are available. Reconnect the drive and retry.";
                if (seed != null) ShowNotice(_sessionNotice = unavailable);
                return unavailable;
            }

            Page? first = null, selected = null;
            int restored = 0, partial = 0;
            foreach (var tab in available)
            {
                // Match each existing page at most once. This preserves an
                // intentional duplicate while making repeated restores stable.
                var page = existing.FirstOrDefault(p => Same(p.First.Folder, tab.Left.View.Folder) &&
                    (tab.Right == null ? p.Second == null : Same(p.Second?.Folder, tab.Right.View.Folder)));
                if (page != null) existing.Remove(page);
                else
                {
                    if (seed == null && _pages.Count >= FilesSession.Limit) continue;
                    page = seed ?? AddPage();
                    if (seed != null) { existing.Remove(seed); seed = null; _sessionSeed = null; }
                    if (tab.Right != null)
                    {
                        page.Second = new FilePane(this);
                        page.Second.SetThumbnails(_viewMode);
                    }
                }
                page.First.RestoreLocation(tab.Left);
                if (tab.Right != null) page.Second!.RestoreLocation(tab.Right);
                page.Active = tab.RightActive ? page.Second! : page.First;
                Changed(page.Active);
                first ??= page;
                if (tab.Index == state.ActiveTab) selected = page;
                if (state.Tabs[tab.Index].Right != null && tab.Right == null) partial++;
                restored++;
            }
            if (first != null)
            {
                SetView(state.LargeThumbnails ? 2 : state.SmallThumbnails ? 1 : 0, save:false);
                SelectPage(selected ?? first);
            }
            string status = $"Files · {restored} of {state.Tabs.Length} tabs";
            if (partial > 0) status += $" · {partial} split views incomplete";
            if (available.Count < state.Tabs.Length) status += $" · {state.Tabs.Length - available.Count} unavailable";
            if (restored < available.Count) status += " · tab limit reached";
            if (partial != 0 || restored < state.Tabs.Length) ShowNotice(_sessionNotice = status);
            else if (_sessionNotice != null && Notice.Text == _sessionNotice)
            {
                DismissNotice(this, new());
                _sessionNotice = null;
            }
            return status;
        }
        catch (OperationCanceledException) { return "Files restoration timed out. Try again."; }
        catch (Exception ex) when (Expected(ex)) { return "Couldn’t restore all Files tabs. Check available folders."; }
        finally { _tabRestore = null; }
    }

    // The hosted shell test calls this after the regular Files exercise
    // has created its own split Design studio page. No external navigation.
    internal async Task ExerciseSessionAsync()
    {
        if (!_shell || !ShellTrial.Hosted || SessionBusy || _pages.Count != 1 ||
            _current.First.Folder is not { } root || Path.GetFileName(root) != "Design studio" ||
            _current.Second is not { } right || right.Caption != "Artwork")
            throw new InvalidOperationException("Expected the Files trial fixture.");
        var saved = _current;
        var other = AddPage();
        await other.First.Navigate(Path.Join(root, "Contracts"));
        SelectPage(saved);
        ActivatePane(right);
        ThumbClick(this, new());
        var state = CaptureSession();
        if (state is not { Tabs.Length: 2, ActiveTab: 0 } || !state.Tabs[0].RightActive)
            throw new InvalidOperationException("Missing Files session.");
        ClosePage(saved);
        ThumbClick(this, new());
        await RestoreSessionAsync(state);
        await RestoreSessionAsync(state);
        if (_pages.Count != 2 || _current.Second != Current || Current.Caption != "Artwork" ||
            _largeThumbnails != state.LargeThumbnails || !Same(_current.First.Folder, root))
            throw new InvalidOperationException("Files session did not restore.");
    }
}
