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
            // Use Explorer's registered shell verbs on the disposable runner, never on a user's desktop.
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
            dynamic source=shell.NameSpace(dir.FullName);
            string target=Directory.CreateDirectory(Path.Join(dir.FullName,"out")).FullName;
            dynamic destination=shell.NameSpace(target);
            Forms.Clipboard.Clear();
            source.ParseName(Path.GetFileName(paths[0])).InvokeVerb("copy");
            WaitUntil(()=>FileClipboard.Paths().SequenceEqual(paths.Take(1)) && !FileClipboard.RequestedMove(),
                "Explorer copy to Daybreak");
            FileClipboard.Publish(paths,false);
            destination.Self.InvokeVerb("paste");
            WaitUntil(()=>paths.All(path=>File.Exists(Path.Join(target,Path.GetFileName(path))) &&
                File.ReadAllText(Path.Join(target,Path.GetFileName(path)))=="fixture"),"Daybreak to Explorer paste");
        }
        finally { Forms.Clipboard.Clear();dir.Delete(true); }
    }

    private static void WaitUntil(Func<bool> test,string label)
    {
        for(int i=0;i<120;i++)
        {
            Forms.Application.DoEvents();
            try { if(test()){Console.WriteLine(label+" passed.");return;} }
            catch(Exception ex) when(ex is IOException or System.Runtime.InteropServices.ExternalException) {}
            System.Threading.Thread.Sleep(50);
        }
        throw new TimeoutException(label);
    }
}
