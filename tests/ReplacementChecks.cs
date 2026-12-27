using System;

namespace Daybreak;

internal static class ReplacementChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        const string path=@"C:\Program Files\Daybreak\Daybreak.Shell.exe";
        const string own="\""+path+"\"";
        expect(ReplacementRules.Matches(path,own),"portable launcher exact opt-in");
        expect(ReplacementRules.Matches(path,own.ToLowerInvariant()),"Windows path case");
        foreach (object? value in new object?[]{null,"",path,own+" --other",own+" ",1,"explorer.exe","\"D:\\Daybreak.Shell.exe\""})
            expect(!ReplacementRules.Matches(path,value),"no takeover of third-party or malformed policy");
        expect(!ReplacementRules.Matches("Daybreak.Shell.exe","\"Daybreak.Shell.exe\""),"no PATH-based shell");
        expect(!ReplacementRules.Expired(false,44999) && ReplacementRules.Expired(false,45000),"bounded sign-in grace");
        expect(!ReplacementRules.Expired(true,11999) && ReplacementRules.Expired(true,12000),"supervisor heartbeat deadline");
    }
}
