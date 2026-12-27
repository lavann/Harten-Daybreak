using Microsoft.Win32;
using System;
using System.IO;

namespace Daybreak;

// One visible Windows Startup Apps entry, scoped to the signed-in user.
// Never change Explorer's approval data or repurpose another registration.
internal sealed class SessionStartup(RegistryKey user, string executable)
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    internal const string Label = "Harten Daybreak";
    internal const string Argument = "--sign-in";
    internal static SessionStartup Local() => new(Registry.CurrentUser, Environment.ProcessPath ?? "");
    internal static string Command(string path)
    {
        if (path.Length is < 5 or > 240 || !Path.IsPathFullyQualified(path) ||
            !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\' || path[3..].Contains(':') ||
            path.Contains('"') || path.Contains('%') || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the installed Daybreak EXE from a stable local location.");
        return $"\"{path}\" {Argument}";
    }

    private string? Current()
    {
        using var key=user.OpenSubKey(Run);
        var value=key?.GetValue(Label,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value==null ? null : value as string ?? "";
    }

    internal bool Registered => string.Equals(Current(),Command(executable),StringComparison.OrdinalIgnoreCase);

    internal bool Disabled
    {
        get
        {
            using var key=user.OpenSubKey(Approval);
            var data=key?.GetValue(Label);
            return data!=null && (data is not byte[] { Length:12 } bytes ||
                BitConverter.ToInt32(bytes) is not (2 or 6));
        }
    }

    internal void Apply(bool enable)
    {
        string command=Command(executable);
        var current=Current();
        if (current!=null && !string.Equals(current,command,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Another Daybreak installation owns this startup entry. Windows settings were left alone.");
        if (enable)
        {
            if (Disabled) throw new InvalidOperationException("Enable Harten Daybreak in Windows Startup Apps first.");
            if (current!=null) return;
            if (!File.Exists(executable) || !WorkspaceTarget.AvailableFolder(Path.GetDirectoryName(executable)!) ||
                File.GetAttributes(executable).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Use a stable local copy of Daybreak.");
            using var key=user.CreateSubKey(Run,true);
            key.SetValue(Label,command,RegistryValueKind.String);
        }
        else if (current!=null)
        {
            using var key=user.OpenSubKey(Run,true);
            if (key!=null && string.Equals(key.GetValue(Label) as string,command,StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(Label,false);
        }
        if (Registered!=enable) throw new IOException("Windows did not confirm the change.");
    }

    internal void Configure(SessionLibrary library, SessionBook next)
    {
        if (library.Shell || library.Error!=null || !next.Valid(false)) throw new InvalidDataException();
        bool old=Registered;
        try
        {
            Apply(next.Mode!="Off");
            library.Save(next);
        }
        catch
        {
            if (old!=Registered) Apply(old);
            throw;
        }
    }
}
