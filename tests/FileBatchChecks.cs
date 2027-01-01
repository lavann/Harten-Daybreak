using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static class FileBatchChecks
{
    internal static void Run(string folder, Action<bool,string> expect)
    {
        string home = Directory.CreateDirectory(Path.Combine(folder, "batch-" + Guid.NewGuid().ToString("N"))).FullName;
        static bool Rejected(Action operation)
        {
            try { operation(); return false; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or
                UnauthorizedAccessException or ArgumentException) { return true; }
        }
        try
        {
            var history = new FileBatch();
            var incoming=Directory.CreateDirectory(Path.Join(home,"Incoming")).FullName;
            var library=Directory.CreateDirectory(Path.Join(home,"Library")).FullName;
            string project=Directory.CreateDirectory(Path.Join(incoming,"dev")).FullName;
            string original=Directory.CreateDirectory(Path.Join(library,"dev")).FullName;
            File.WriteAllText(Path.Join(project,"version.txt"),"incoming");
            File.WriteAllText(Path.Join(original,"version.txt"),"existing");
            string cv=Path.Join(incoming,"example.person.cv.docx");
            string prior=Path.Join(library,Path.GetFileName(cv));
            File.WriteAllText(cv,"later");File.WriteAllText(prior,"earlier");
            File.WriteAllText(Path.Join(library,"example.person.cv-1-reconcile.docx"),"occupied");
            var ledger=Path.Join(home,"transfer.json");
            var receipt=new TransferReceipt([cv,project],library,false,1,true);
            receipt=(receipt with {Next=0}).Save(ledger) with {Next=1};
            receipt.Checkpoint(ledger);
            var restored=TransferReceipt.Read(ledger);
            expect(restored.Next==1 && restored.KeepBoth && restored.Sources.SequenceEqual(receipt.Sources)
                && restored.Destination==library && !restored.Move,"recover transfer position and collision preference");
            expect(!(receipt with {Destination=Path.Join(project,"sub")}).Valid &&
                !(receipt with {Next=-1}).Valid && !(receipt with {Sources=[cv,cv]}).Valid,
                "reject recursive transfers, corrupt checkpoints and duplicate selections");
            File.WriteAllBytes(ledger+".step",BitConverter.GetBytes(9));
            bool corrupt=false;
            try { TransferReceipt.Read(ledger); } catch(InvalidDataException) { corrupt=true; }
            expect(corrupt,"refuse a damaged resume position");
            TransferReceipt.Forget(ledger);
            expect(!File.Exists(ledger) && !File.Exists(ledger+".step") && File.Exists(cv),"forget only the job files");
            using(var firstClaim=TransferReceipt.Claim(ledger))
                expect(Rejected(()=>{using var duplicate=TransferReceipt.Claim(ledger);}),"only one transfer owner");
            var replaySource=Path.Join(home,"replay-src");
            File.WriteAllText(replaySource,"A");
            var savedJob=new TransferReceipt([replaySource],library,false,0,true).Save(ledger);
            File.Move(replaySource,replaySource+".old");
            File.WriteAllText(replaySource,"B");
            expect(Rejected(()=>TransferReceipt.Read(ledger).BeginItem(ledger,true)),"block a replaced source before dispatch");
            TransferReceipt.Forget(ledger);
            var replayTarget=Directory.CreateDirectory(Path.Join(home,"replay-dst")).FullName;
            savedJob=new TransferReceipt([project],replayTarget,false,0,true).Save(ledger);
            Directory.Move(replayTarget,replayTarget+".old");
            Directory.CreateDirectory(replayTarget);
            expect(Rejected(()=>savedJob.BeginItem(ledger,true)),"block a replaced destination");
            TransferReceipt.Forget(ledger);
            savedJob=new TransferReceipt([project],replayTarget,false,0,true).Save(ledger);
            savedJob.BeginItem(ledger,false);
            expect(WindowsTransfer.Run(project,replayTarget,false,true).GetAwaiter().GetResult(),"simulate interrupted confirmation");
            var pending=TransferReceipt.Read(ledger);
            expect(pending.Uncertain && Rejected(()=>pending.BeginItem(ledger,true)) &&
                Rejected(()=>savedJob.Recheck(ledger)) && Directory.GetDirectories(replayTarget).Length==1,"never replay uncertain copy");
            TransferReceipt.Forget(ledger);
            var treeRoot=Directory.CreateDirectory(Path.Join(home,"checked")).FullName;
            var checkedFolder=Directory.CreateDirectory(Path.Join(treeRoot,"nested")).FullName;
            var leaf=Path.Join(checkedFolder,"example.txt");
            File.WriteAllText(leaf,"one");
            File.SetAttributes(leaf,FileAttributes.Hidden);
            var tracked=new TransferReceipt([treeRoot],library,false){CheckContents=true}.Save(ledger);
            var firstDigest=TransferSnapshot.Capture(treeRoot,default);
            expect(firstDigest==tracked.Snapshots![0],"snapshot is reproducible");
            var modified=File.GetLastWriteTimeUtc(leaf);
            using(var update=File.Open(leaf,FileMode.Open,FileAccess.Write))update.Write("two"u8);
            File.SetLastWriteTimeUtc(leaf,modified);
            expect(firstDigest!=TransferSnapshot.Capture(treeRoot,default) &&
                Rejected(()=>TransferReceipt.Read(ledger).BeginItem(ledger,true)) && !TransferReceipt.Read(ledger).Uncertain,
                "changed hidden descendant with same size and timestamp blocks recovery");
            expect(Rejected(()=>TransferSnapshot.Capture(treeRoot,new CancellationToken(true))),"snapshot cancellation");
            File.Delete(ledger+".step");
            bool missingStep=false;
            try{TransferReceipt.Read(ledger);}catch(InvalidDataException){missingStep=true;}
            expect(missingStep,"missing checkpoint cannot rewind a transfer");
            TransferReceipt.Forget(ledger);
            string staging=Directory.CreateDirectory(Path.Join(home,"stage")).FullName;
            string staged=Path.Join(staging,Path.GetFileName(cv));
            expect(WindowsTransfer.Run(cv,staging,false).GetAwaiter().GetResult() &&
                File.ReadAllText(staged)=="later" && File.Exists(cv),"Windows shell copies disposable file");
            expect(WindowsTransfer.Run(prior,staging,false,true).GetAwaiter().GetResult() &&
                Directory.GetFiles(staging).Length==2 && File.ReadAllText(staged)=="later",
                "keep both preserves existing destination");
            string shellMoved=Directory.CreateDirectory(Path.Join(home,"moved")).FullName;
            expect(WindowsTransfer.Run(staged,shellMoved,true).GetAwaiter().GetResult() && !File.Exists(staged)
                && File.ReadAllText(Path.Join(shellMoved,Path.GetFileName(cv)))=="later","Windows moves disposable file");
            string shellTree=Directory.CreateDirectory(Path.Join(home,"tree")).FullName;
            string hiddenShell=Path.Join(shellTree,"hidden.txt");
            File.WriteAllText(hiddenShell,"inside");
            File.SetAttributes(hiddenShell,FileAttributes.Hidden);
            expect(WindowsTransfer.Run(shellTree,staging,false).GetAwaiter().GetResult() &&
                File.ReadAllText(Path.Join(staging,"tree","hidden.txt"))=="inside","Windows copies hidden descendants");
            var collisionRows=new[]{FileBatch.Pick(project),FileBatch.Pick(cv)};
            var planned=FileShares.MoveTargets(collisionRows,library,default);
            expect(planned.SequenceEqual([Path.Join(library,"dev-1-reconcile"),Path.Join(library,"example.person.cv-2-reconcile.docx")]),
                "keep entire folders and preserve the last file extension");
            File.WriteAllText(planned[0],"claimed after preview");
            expect(Rejected(()=>history.Transfer(collisionRows,library,true,reviewed:planned)) &&
                File.ReadAllText(planned[0])=="claimed after preview" && Directory.Exists(project) && File.Exists(cv),
                "stale preview cannot redirect the move");
            File.Delete(planned[0]);
            var actual=history.Transfer(collisionRows,library,true,reviewed:planned);
            expect(actual.SequenceEqual(planned) && history.Relocations[project]==planned[0] &&
                File.ReadAllText(Path.Join(planned[0],"version.txt"))=="incoming" &&
                File.ReadAllText(Path.Join(original,"version.txt"))=="existing" &&
                File.ReadAllText(prior)=="earlier" && File.ReadAllText(planned[1])=="later",
                "colliding moves preserve both versions without merging");
            history.Undo();
            expect(Directory.Exists(project) && File.Exists(cv) && !Path.Exists(planned[0]) &&
                !Path.Exists(planned[1]) && File.Exists(prior),"undo restores source names and leaves existing files");
            history.Redo();
            expect(actual.All(Path.Exists) && !Path.Exists(project) && !Path.Exists(cv),"redo uses the chosen names");
            history.Undo();
            expect(Rejected(()=>history.Transfer(collisionRows,incoming,true)) &&
                Rejected(()=>history.Transfer([collisionRows[0]],project,true)),"self and descendant moves remain blocked");
            var also=Path.Join(incoming,"dev-1-reconcile");
            File.WriteAllText(also,"reserved");
            var multi=FileShares.MoveTargets([collisionRows[0],FileBatch.Pick(also)],library,default);
            expect(multi[0]==Path.Join(library,"dev-2-reconcile") && multi[1]==planned[0],
                "automatic names do not consume another incoming item's original name");
            expect(FileShares.ReconcileName(".profile",false,1)==".profile-1-reconcile" &&
                FileShares.ReconcileName("Studio.v2",true,1)=="Studio.v2-1-reconcile" &&
                FileShares.ReconcileName(new string('x',250)+".jpeg",false,1).Length==255,
                "hidden-style names, dotted folders and long extensions");
            string source = history.CreateFolder(home, "Source").Single();
            string destination = history.CreateFolder(home, "Destination").Single();
            string branch = FileOperations.CreateFolder(source, "Folder");
            string nested = FileOperations.CreateFolder(branch, "Nested");
            string empty = FileOperations.CreateFolder(branch, "Empty");
            string a = Path.Join(source, "First.txt"), b = Path.Join(source, "Second.csv");
            File.WriteAllText(a, "hello");
            File.WriteAllText(b, "sample");
            File.WriteAllText(Path.Join(nested, "Contents.txt"), "Example");
            var first = FileBatch.Pick(a);
            var second = FileBatch.Pick(b);
            var tree = FileBrowser.Read(source, default).Items.Single(i => i.Path == branch);
            expect(FileBatch.RenameSeries([first, second, tree], "Sample").SequenceEqual(
                new[] { "Sample (1).txt", "Sample (2).csv", "Sample (3)" }) &&
                FileBatch.RenameSeries([first], "Exact.bin").Single() == "Exact.bin",
                "number a batch, preserve each extension and accept an exact single leaf");
            expect(Rejected(() => history.Rename([first, second], ["One.txt", "one.TXT"])) &&
                Rejected(() => history.Rename([first, second], ["One.txt", @"..\invalid"])) &&
                File.Exists(a) && File.Exists(b), "reject duplicate and unsafe targets before changing any item");
            var names = history.Rename([first, second], ["One.txt", "Two.csv"]);
            expect(File.ReadAllText(names[0]) == "hello" && File.ReadAllText(names[1]) == "sample" &&
                history.CanUndo && !history.CanRedo, "batch rename returns input order");
            history.Undo();
            expect(File.Exists(a) && File.Exists(b) && history.CanRedo, "undo one batch");
            File.WriteAllText(names[1], "unrelated");
            expect(Rejected(() => history.Redo()) && File.Exists(a) && File.ReadAllText(names[1]) == "unrelated",
                "replay validates every destination before touching any source");
            File.Delete(names[1]);
            history.Redo();
            expect(names.All(File.Exists), "redo after removing collision");
            history.Undo();
            expect(Rejected(() => history.Transfer([tree], nested, false)) &&
                Rejected(() => history.Transfer([tree, FileBatch.Pick(nested)], destination, false)),
                "avoid descendant copies and overlapping selections");
            expect(Rejected(() => history.Transfer([first], destination, false, new CancellationToken(true))) &&
                !Directory.EnumerateFileSystemEntries(destination).Any(), "cancel before writing");
            var copied = history.Transfer([tree, first, second], destination, false);
            expect(copied.Length == 3 && File.ReadAllText(Path.Join(copied[0], "Nested", "Contents.txt")) == "Example" &&
                Directory.Exists(Path.Join(copied[0], "Empty")) && File.Exists(a) && !history.CanRedo,
                "copy folders, nested files and empty subfolders together");
            expect(Rejected(() => history.Transfer([first], destination, false)) && File.ReadAllText(copied[1]) == "hello",
                "copies cannot overwrite existing files");
            expect(!Rejected(() => history.CheckUndo()), "unchanged recursive copies are eligible for undo");

            // Deliberately change a descendant. The whole operation must fail at
            // preflight before any shell calls; never recycle a fixture locally.
            File.AppendAllText(Path.Join(copied[0], "Nested", "Contents.txt"), " edited");
            expect(Rejected(() => history.CheckUndo()) && copied.Skip(1).All(File.Exists) && Directory.Exists(copied[0]),
                "undo refuses to recycle changed outputs");
            var moved = history.Transfer([tree, first, second], home, true);
            expect(moved.All(Path.Exists) && history.Relocations[branch] == moved[0], "batch move updates folder locations");
            history.Undo();
            expect(Directory.Exists(branch) && File.Exists(a) && File.Exists(b) && history.Relocations[moved[0]] == branch,
                "undo move returns every source and maps folders");
            history.Redo();
            expect(moved.All(Path.Exists), "redo move");
            File.AppendAllText(moved[1], " changed");
            expect(Rejected(() => history.Undo()) && moved.All(Path.Exists), "undo cannot retarget a changed file");
            expect(!FileRecycle.MayRecycle(0) && !FileRecycle.MayRecycle(0x40) && FileRecycle.MayRecycle(0x80),
                "refuse permanent deletion without the shell recycle flag");
            string sample = @"C:\Example\Test.txt";
            var info = new byte[28 + 2 * (sample.Length + 1)];
            BinaryPrimitives.WriteInt64LittleEndian(info, 2);
            BinaryPrimitives.WriteInt64LittleEndian(info.AsSpan(16), DateTime.UtcNow.ToFileTimeUtc());
            BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(24), sample.Length + 1);
            Encoding.Unicode.GetBytes(sample).CopyTo(info.AsSpan(28));
            expect(FileRecycle.Metadata(info).Path == sample && Rejected(() => FileRecycle.Metadata(info[..^1])),
                "read verified original name and reject incomplete recycle metadata");
            expect(Rejected(() => FileRecycle.CheckDrive(@"\\server\share\item.txt")) &&
                Rejected(() => FileRecycle.CheckDrive(@"C:\$Recycle.Bin\item.txt")),
                "only selected ordinary local items can be recycled");
        }
        finally { Directory.Delete(home, recursive: true); }
    }
}
