using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class PermanentChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var root=Directory.CreateTempSubdirectory("Daybreak-remove-").FullName;
        string tree=Path.Join(root,"Project"),nested=Path.Join(tree,".git");
        string hidden=Path.Join(nested,"test.data"),normal=Path.Join(root,"one.txt"),other=Path.Join(root,"two.txt");
        string late=Path.Join(tree,"new.txt");
        var batch=new FileBatch();
        try
        {
            Directory.CreateDirectory(nested);
            File.WriteAllText(hidden,"test fixture");
            File.SetAttributes(hidden,FileAttributes.ReadOnly|FileAttributes.Hidden|FileAttributes.System);
            File.SetAttributes(nested,FileAttributes.Hidden);
            File.WriteAllText(normal,"first");
            File.WriteAllText(other,"second");
            var a=FileOperations.Pick(normal);
            var b=FileOperations.Pick(other);
            var project=FileOperations.Pick(tree);
            bool Stops(params FileItem[] rows)
            {
                try{batch.PermanentDelete(rows);return false;}
                catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException){return true;}
            }
            expect(Stops(a,a) && Stops(a,a with {Path=Path.GetPathRoot(normal)!,Name=""}) &&
                Stops(a,b with {Cloud=true}) && Stops(a,b with {FileId=Guid.NewGuid()}),"reject duplicate, root, placeholder and replaced selections");
            using(var hold=File.Open(other,FileMode.Open,FileAccess.Read,FileShare.None))
                expect(Stops(a,b) && File.Exists(normal),"a locked second item leaves the first in place");
            try{batch.PermanentDelete([a],new CancellationToken(true));throw new Exception("Ignored cancellation");}
            catch(OperationCanceledException){expect(File.Exists(normal),"cancel before deletion");}
            File.AppendAllText(other,"changed");
            expect(Stops(a,b)&&File.Exists(normal)&&File.Exists(other),"changed file blocks the entire selection");
            var changed=FileOperations.Pick(other);
            batch.PermanentDelete([a,project]);
            expect(!File.Exists(normal)&&!Directory.Exists(tree)&&File.Exists(other)&&batch.RecycledFolders.Contains(tree),
                "remove exactly the confirmed file and nested hidden, system and read-only tree");
            expect(!batch.CanUndo&&!batch.CanRedo,"permanent delete never adds an undo entry");
            Directory.CreateDirectory(tree);
            var empty=FileOperations.Pick(tree);
            File.WriteAllText(late,"keep this new child");
            bool blocked=false;
            try{FileOperations.DeleteChecked(empty,true,default);}
            catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException){blocked=true;}
            expect(blocked && File.Exists(late),"empty-directory disposition cannot delete a new child");
            batch.PermanentDelete([changed]);
            expect(!File.Exists(other),"permanently remove one file");
        }
        finally
        {
            if(File.Exists(hidden))File.SetAttributes(hidden,FileAttributes.Normal);
            foreach(var path in new[]{normal,other,hidden,late})if(File.Exists(path))File.Delete(path);
            foreach(var path in new[]{nested,tree,root})if(Directory.Exists(path))Directory.Delete(path);
        }
    }
}
