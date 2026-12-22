using System;
using System.IO;
using System.Security;

namespace Daybreak;

internal interface ITaskbarState
{
    bool? ReadAutoHide();
    bool SetAutoHide(bool enabled);
}

// The Windows setting belongs to the user and survives process exit. Only
// undo a change made by this session. A sidebar rebuild is not a session end.
internal sealed class TaskbarSession(ITaskbarState windows, string folder)
{
    internal const string FileName = "taskbar-restore.json";
    private const string Record = """{"version":1,"previousAutoHide":false}""";
    private const string Unavailable = "Windows couldn’t confirm the taskbar setting. Check Windows taskbar settings.";
    private const string RestoreError = "Daybreak couldn’t restore the Windows taskbar. Check Windows taskbar settings.";
    private const string FileError = "Check taskbar-restore.json in Daybreak’s settings folder. Windows taskbar management is paused.";
    private readonly string _file = Path.Combine(folder, FileName);
    private bool _ownsChange;
    internal bool Active { get; private set; }
    internal bool RecoveryPending => !_ownsChange && File.Exists(_file);

    internal string? Enable()
    {
        if (Active) return null;
        if (RecoveryPending) return FileError;
        bool? hidden = windows.ReadAutoHide();
        if (hidden == null) return Unavailable;
        if (!hidden.Value)
        {
            // Never change Windows unless recovery is possible. Do not replace
            // unknown data or follow a link in the settings directory.
            if (!_ownsChange)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    using var output = new FileStream(_file, FileMode.CreateNew, FileAccess.Write);
                    output.Write(System.Text.Encoding.UTF8.GetBytes(Record));
                    output.Flush(true);
                    _ownsChange = true;
                }
                catch (Exception e) when (StorageFailure(e)) { return FileError; }
            }
            if (!windows.SetAutoHide(true))
            {
                // Even an unconfirmed request might have taken effect.
                return Release() ?? Unavailable;
            }
        }
        Active = true;
        return null;
    }

    // If someone turns auto-hide off in Windows, respect it. Never fight
    // the user's change by re-enabling it on a display or layout refresh.
    internal bool ChangedInWindows() => Active && windows.ReadAutoHide() == false;

    internal string? Release()
    {
        Active = false;
        if (!_ownsChange) return null;
        bool? hidden = windows.ReadAutoHide();
        if (hidden == null || (hidden.Value && !windows.SetAutoHide(false))) return RestoreError;
        _ownsChange = false;
        return Forget();
    }

    // A crash can leave auto-hide on. After a restart, ask before changing
    // a preference that may now be intentional. Never act on a damaged file.
    internal string? Recover(Func<bool> confirmRestore)
    {
        if (!RecoveryPending || Active) return null;
        if (!KnownRecord()) return FileError;
        bool? hidden = windows.ReadAutoHide();
        if (hidden == null) return RestoreError;
        if (!hidden.Value || !confirmRestore()) return Forget();
        _ownsChange = true;
        return Release();
    }

    private bool KnownRecord()
    {
        try
        {
            var info = new FileInfo(_file);
            return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 &&
                info.Length == Record.Length && File.ReadAllText(_file) == Record;
        }
        catch (Exception e) when (StorageFailure(e)) { return false; }
    }

    private string? Forget()
    {
        if (!File.Exists(_file)) return null;
        if (!KnownRecord()) return FileError;
        try { File.Delete(_file); return null; }
        catch (Exception e) when (StorageFailure(e)) { return FileError; }
    }

    private static bool StorageFailure(Exception e) =>
        e is UnauthorizedAccessException or IOException or SecurityException or NotSupportedException;
}
