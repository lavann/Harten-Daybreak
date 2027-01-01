using System;
using System.IO;
using System.Linq;
using Daybreak;
using Forms=System.Windows.Forms;

internal static class ClipboardCheck
{
    [STAThread]
    static void Main()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
            throw new InvalidOperationException("Requires a disposable hosted runner.");
        var dir=Directory.CreateTempSubdirectory("Daybreak-clip");
        var paths=new[]{Path.Join(dir.FullName,"one file.txt"),Path.Join(dir.FullName,"two Δ.txt")};
        foreach(var path in paths)File.WriteAllText(path,"fixture");
        try
        {
            foreach(bool move in new[]{false,true})
            {
                FileClipboard.Publish(paths,move);
                if(!Forms.Clipboard.GetFileDropList().Cast<string>().SequenceEqual(paths) ||
                   FileClipboard.RequestedMove()!=move)throw new Exception("File drop or effect mismatch.");
            }
            var files=new System.Collections.Specialized.StringCollection();
            files.AddRange(paths);
            Forms.Clipboard.SetFileDropList(files);
            if(!FileClipboard.Paths().SequenceEqual(paths)||FileClipboard.RequestedMove())
                throw new Exception("Incoming file list mismatch.");
            Console.WriteLine("Cross-framework file drop and preferred effect passed.");
        }
        finally { Forms.Clipboard.Clear();dir.Delete(true); }
    }
}
