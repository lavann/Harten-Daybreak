using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App
{
    private CommandBar? _bar;
    private double?[] _readings = new double?[4];
    private bool _terminating;

    private void AddProfileMenu(Forms.ContextMenuStrip menu)
    {
        var profiles = new Forms.ToolStripMenuItem("Desktop profile");
        Forms.ToolStripMenuItem Option(string title, string key)
        {
            var item = new Forms.ToolStripMenuItem(title);
            item.Click += (_, _) => Dispatcher.InvokeAsync(() => Dispatch(key));
            profiles.DropDownItems.Add(item);
            return item;
        }
        var classic = Option("Classic", "classic");
        var fixedBar = Option("Command Centre · Fixed sidebar", "fixed");
        var hidden = Option("Command Centre · Auto-hide sidebar", "autohide");
        profiles.DropDownItems.Add(new Forms.ToolStripSeparator());
        var left = Option("Left edge", "left");
        var right = Option("Right edge", "right");
        profiles.DropDownOpening += (_, _) =>
        {
            classic.Checked = !_profile.CommandCentre;
            fixedBar.Checked = _profile.CommandCentre && !_profile.BarAutoHide;
            hidden.Checked = _profile.CommandCentre && _profile.BarAutoHide;
            left.Checked = !_profile.BarRight;
            right.Checked = _profile.BarRight;
            left.Enabled = right.Enabled = _profile.CommandCentre;
        };
        menu.Items.Add(profiles);
    }

    private void SelectProfile(string key)
    {
        var next = key switch
        {
            "classic" => _profile with { CommandCentre = false },
            "fixed" => _profile with { CommandCentre = true, BarAutoHide = false },
            "autohide" => _profile with { CommandCentre = true, BarAutoHide = true },
            "pin" => _profile with { BarAutoHide = !_profile.BarAutoHide },
            "left" => _profile with { BarRight = false },
            "right" => _profile with { BarRight = true },
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        if (next != _profile && !Commit(next)) return;
        ShowDesktop();
    }

    private void OpenRecentThread()
    {
        if (_profile.PulsePrivate || _snapshot.Error != null) return;
        var entry = _snapshot.Agents.Where(a => a.Updated != null && a.CanOpen)
            .OrderByDescending(a => a.Status == "Active")
            .ThenByDescending(a => a.Updated).FirstOrDefault();
        if (entry != null) CodexLink.Open(entry.Id);
        else _bar?.TogglePanel();
    }

    private void ReleaseBar()
    {
        StopOnly();
        var previous = _bar;
        _bar = null;
        previous?.Release();
    }

    private void UpdateWorkIndicator() =>
        _bar?.UpdateWork(_activity.Name, _work.Active?.Name, _profile.PulsePrivate);

    private void SyncBar()
    {
        if (!_profile.CommandCentre)
        {
            ReleaseBar();
            return;
        }
        if (_bar != null && _bar.AutoHide == _profile.BarAutoHide && _bar.Right == _profile.BarRight)
        {
            _bar.Update(_profile, _snapshot, _readings, DateTime.Now);
            UpdateWorkIndicator();
            return;
        }
        ReleaseBar();
        DisposeClassicTray();
        try
        {
            var bar = new CommandBar(_profile, _snapshot, Dispatch);
            _bar = bar;
            bar.TaskbarStartRequested = source => DispatchCommand("search", source);
            bar.CurrentFiles = () => _files;
            bar.CurrentDisk = () => _diskSession.Window;
            UpdateWorkIndicator();
            bar.ReadTaskbar = () => _taskbarSession.Status;
            bar.AttachTray(_notices, SaveQuiet);
            bar.SaveDrag = (enabled, sides) =>
            {
                if (!_terminating && _bar == bar && !Commit(_profile with { ShiftSnap = enabled, SnapSidesWithoutShift = sides }))
                    bar.RestoreSnapSetting();
            };
            bar.ReportSnap = message => _notices.Post("arrange", "Arrange windows", message, "arrange");
            bar.ExtraTaskbarFailed += () => _notices.Post("taskbar-display", "Display unavailable",
                "Daybreak couldn’t reserve a taskbar on an additional display.", "settings");
            bar.TaskbarFailed += () => Dispatcher.InvokeAsync(() =>
            {
                if (_terminating || _bar != bar || !_profile.ShowTaskbar) return;
                Commit(_profile with { ShowTaskbar = false });
                _notices.Post("taskbar-error", "Daybreak taskbar unavailable", "Windows couldn’t reserve this edge. The sidebar is still available.", "settings");
            });
            bar.ShowAllAgents = ShowAllAgents;
            bar.UpdateAttention(_attention);
            bar.SetStartShortcut(_registeredShortcut);
            bar.AllowPanelOpening = () =>
            {
                if (_start?.Busy == true || _dialogOpen || _terminating || _move != null || _resize != null) return false;
                _start?.Close();
                return true;
            };
            bar.Closed += (_, _) =>
            {
                if (_bar != bar) return;
                StopOnly();
                _bar = null;
                ReleaseWindowsTaskbar();
            };
            bar.Failed += () =>
            {
                if (_terminating || _bar != bar) return;
                RestoreClassic();
                if (Desktop) ShowDesktop();
            };
            bar.Start(_readings);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ArgumentException)
        {
            RestoreClassic();
        }
    }

    private void RestoreClassic()
    {
        ReleaseBar();
        ReleaseWindowsTaskbar();
        var classic = _profile with { CommandCentre = false };
        if (!Commit(classic))
        {
            _profile = classic;
            _board.ShowProfile(classic, true);
        }
        _tray?.ShowBalloonTip(6000, "Classic layout restored",
            "Windows couldn’t position the toolbar. Try the other edge or auto-hide in Settings.",
            Forms.ToolTipIcon.Warning);
    }
}
