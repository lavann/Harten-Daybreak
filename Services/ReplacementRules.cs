using System;
using System.IO;
using Microsoft.Win32;

namespace Daybreak;

// The Rust sign-in supervisor mirrors these policy and timeout rules.
// This code is shared by the desktop and the VM-only managed reference.
internal static class ReplacementRules
{
    internal const string Launcher = "Daybreak.Shell.exe";
    internal const string Instance = @"Local\Harten.Daybreak.SignInShell.3";
    internal const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    internal static string Marker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Harten", "Daybreak", "explorer-only.flag");

    internal static bool Matches(string path, object? command) =>
        !string.IsNullOrWhiteSpace(path) && path.Length>3 && path[1]==':' && path[2]=='\\' &&
        Path.GetFileName(path).Equals(Launcher, StringComparison.OrdinalIgnoreCase) &&
        command is string value && value.Equals("\""+path+"\"", StringComparison.OrdinalIgnoreCase);

    internal static bool Selected(string path)
    {
        using var key=Registry.CurrentUser.OpenSubKey(PolicyKey);
        return key!=null && Matches(path,key.GetValue("Shell",null,RegistryValueOptions.DoNotExpandEnvironmentNames)) &&
            key.GetValueKind("Shell")==RegistryValueKind.String;
    }

    internal static bool Expired(bool started, long sinceBeat) => sinceBeat >= (started ? 12000 : 45000);

    internal static void Suspend()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Marker)!);
        if (!File.Exists(Marker)) File.Open(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.Read).Dispose();
    }
}
