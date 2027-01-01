using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static class FileShareChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        const string share = @"\\example.invalid\Shared project";
        const string server = @"\\example.invalid";
        string child = share + @"\Design plans";
        expect(FileBrowser.Handoff("--select",child)==(share,child) &&
            FileBrowser.Handoff("--files",share)==(share,null),"explicit folder and selection handoff");
        expect(FileBrowser.Handoff("--select",@"C:\Files\program.exe")==(@"C:\Files",@"C:\Files\program.exe"),
            "program handoff selects rather than launching it");
        expect(Rejected(()=>FileBrowser.Handoff("--select",@"C:\")) &&
            Rejected(()=>FileBrowser.Handoff("--files","relative")),"no selection handoff for drive roots or ambiguous paths");
        expect(FileShares.ChildPath(share,"Design plans")==child,"new SMB item stays under its parent");
        foreach(string leaf in new[]{"..","NUL","a/b","a\\b","a:stream","."})
        {
            bool invalidLeaf=false;
            try{FileShares.ChildPath(share,leaf);}catch(ArgumentException){invalidLeaf=true;}
            expect(invalidLeaf,"reject invalid SMB child "+leaf);
        }
        expect(FileShares.Normalize("//example.invalid/Shared project/") == share &&
            FileShares.Normalize(child) == child && FileBrowser.Parent(child) == share &&
            FileBrowser.Parent(share) == server && FileShares.LabelFor(share) == "Shared project" &&
            FileShares.LabelFor(child) == "Design plans", "Up from a share returns to its server");
        expect(FileShares.ForNavigation("//example.invalid/")==server && FileBrowser.Parent(server)==null &&
            FileShares.LabelFor(server)=="example.invalid" && FileShares.Address("192.0.2.18")==@"\\192.0.2.18" &&
            FileShares.IsServer(server) && !FileShares.IsServer(share),"server-only addresses are navigation targets");
        expect(FileShares.ShareRow(server,"Shared project",0) is {IsFolder:true,Path:share,ModifiedLabel:""} &&
            FileShares.ShareRow(server,"C$",0)==null && FileShares.ShareRow(server,"Printer",1)==null &&
            FileShares.ShareRow(server,"Special",0x80000000)==null && FileShares.ShareRow(server,"IPC$",3)==null &&
            FileShares.ShareRow(server,@"Data\Other",0)==null && FileShares.ShareRow(server,"..",0)==null,
            "list only visible, well-formed disk shares");
        foreach(string invalid in new[]{@"\\.",@"\\?",@"\\host:80",@"\\name@server",@"\\server\\",@"\\..","123.4.5.999"})
            expect(Rejected(()=>FileShares.Address(invalid)),"reject device, malformed and ambiguous server addresses");
        expect(FileShares.CombineMapping(@"Y:\", share) == share &&
            FileShares.CombineMapping(@"y:\Design plans\", share + "\\") == child,
            "mapped addresses retain the selected share identity");
        expect(!FileShares.IsShare(@"C:\Example") && !FileShares.IsShare(null) &&
            new FileItem(child, "Design plans", true, 0, DateTime.UtcNow).OnShare,
            "a share item is separate from local drives");
        var history = new FolderHistory();
        history.Visit(server);
        history.Visit(share);
        history.Visit(child);
        history.Previous();
        expect(history.Current == share && history.Back==server && history.Forward == child,
            "back and forward work without probing a shared folder");
        foreach (string bad in new[] { @"\\", @"\\server", @"\\server\", @"\\.\pipe\test", @"\\?\UNC\server\public",
            @"\\bad@server\share", @"\\host:80\share", @"\\..\share", @"\\\bad\share", @"\\one\.",
            @"\\one\IPC$", @"\\one\pipe\x", @"\\one\MAILSLOT\x", @"\\one\share\NUL.txt", @"\\one\s\\x",
            @"\\one\share\folder.", @"\\one\share\..\other", @"\\one\share\name:stream", @"\\one\s\bad " })
            expect(Rejected(() => FileShares.Normalize(bad)), "reject invalid UNC addresses before any access");
        expect(Rejected(() => FileBrowser.Normalize(share)) && !FileInventory.SafeRoot(child) &&
            !WorkspaceTarget.AvailableFolder(child) && !new FileFavourites(null).Contains(child),
            "explicit share browsing cannot make network paths trusted by local-only features");
        var cancel = new CancellationToken(true);
        expect(Cancelled(() => FileBrowser.Browse(child, cancel)) && Cancelled(()=>FileShares.ListServer(server,cancel)) &&
            Cancelled(() => FileShares.Copy([], child, cancel, null)),
            "already cancelled requests never access the network");
        CheckLargePlan(expect);

        // Exercise the native SMB-compatible directory record and copy path
        // against a disposable local fixture. Never open a network connection.
        string temp = Directory.CreateDirectory(Path.Combine(folder, "shares-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string source = Directory.CreateDirectory(Path.Join(temp, "Source")).FullName;
            string target = Directory.CreateDirectory(Path.Join(temp, "Target")).FullName;
            string nested = Directory.CreateDirectory(Path.Join(source, "Nested")).FullName;
            string path = Path.Join(source, "Example.txt");
            File.WriteAllText(path, "Local test");
            File.WriteAllText(Path.Join(nested, "Inside.txt"), "Nested test");
            using (var handle = DirectoryHandle(source, 1, FileShare.ReadWrite | FileShare.Delete,
                0, 3, 0x02000000, 0))
            {
                var listing = FileShares.ListPinned(handle, child, default);
                expect(!listing.Truncated && listing.Skipped == 0 && listing.Items.Length == 2 &&
                    listing.Items.All(row => row.OnShare && row.FileId != Guid.Empty) &&
                    listing.Items.Any(row => row.Path == child + @"\Example.txt" && row.Size == 10 && !row.IsFolder) &&
                    listing.Items.Any(row => row.Name == "Nested" && row.IsFolder),
                    "the network directory decoder returns names, sizes, kinds and stable identities");
            }
            var selected = FileBrowser.Read(source, default).Items;
            var streamed=0;
            var streamedListing=FileBrowser.ReadBounded(source,default,1,_=>streamed++);
            expect(!streamedListing.Truncated && streamedListing.Items.Length==0 && streamed==2 &&
                FileBrowser.ReadBounded(source,default,1).Truncated,"transfer pages do not inherit display limits");
            var hidden=Path.Join(nested,"Hidden.txt");
            File.WriteAllText(hidden,"Retain");
            File.SetAttributes(hidden,FileAttributes.Hidden);
            var hiddenTree=Directory.CreateDirectory(Path.Join(nested,"Hidden folder"));
            File.WriteAllText(Path.Join(hiddenTree.FullName,"Outside.txt"),"Retain");
            hiddenTree.Attributes|=FileAttributes.Hidden;
            var copied = FileShares.Transfer(selected,target,false,default,null,out int omitted,out _);
            expect(omitted==2 && File.Exists(hidden) && !File.Exists(Path.Join(target,"Nested","Hidden.txt")) &&
                !Directory.Exists(Path.Join(target,"Nested","Hidden folder")),"ignore hidden files and whole hidden subtrees");
            using(var project=new FileShares.TransferPlan())
            {
                string separate=Path.Join(temp,"Another target");
                FileShares.BuildPlan([FileOperations.Pick(source)],temp,[separate],true,project,default,null,out int left,true);
                expect(left==0 && project.Count==7 && project.Read(false).All(e=>!e.Keep) &&
                    project.Read(true).Any(s=>s.Source.Name=="Outside.txt"),"opt-in plan includes hidden folders and files");
            }
            string deep=Directory.CreateDirectory(Path.Join(temp,"Deep")).FullName;
            string leaf=deep;
            for(int n=0;n<40;n++)leaf=Directory.CreateDirectory(Path.Join(leaf,"A")).FullName;
            File.WriteAllText(Path.Join(leaf,"Leaf.txt"),"Nested");
            FileShares.Copy([FileOperations.Pick(deep)],target,default,null);
            expect(File.ReadAllText(Path.Join(target,"Deep",Path.GetRelativePath(deep,leaf),"Leaf.txt"))=="Nested",
                "a real transfer can cross the former 32-level limit");
            expect(Rejected(()=>FileShares.Transfer(selected,server,true,default,null,out _,out _)) &&
                Rejected(()=>FileShares.Transfer([new FileItem(child,"Design plans",true,0,default)],share,true,default,null,out _,out _)),
                "never remove network sources or write to server-only views");
            expect(copied.Length == 2 && File.ReadAllText(Path.Join(target, "Example.txt")) == "Local test" &&
                File.ReadAllText(Path.Join(target, "Nested", "Inside.txt")) == "Nested test",
                "the share transfer engine copies files and complete trees");
            File.WriteAllText(Path.Join(target, "Example.txt"), "Keep me");
            expect(Rejected(() => FileShares.Copy(selected, target, default, null)) &&
                File.ReadAllText(Path.Join(target, "Example.txt")) == "Keep me",
                "share copies never overwrite an existing destination");
            expect(Rejected(() => FileShares.Copy([FileOperations.Pick(source)], nested, default, null)),
                "reject a folder copied inside itself");
            var stale = selected.Single(row => !row.IsFolder);
            File.WriteAllText(path, "New length");
            expect(Rejected(() => FileShares.Copy([stale with { FileId = Guid.NewGuid() }], nested, default, null)) &&
                !File.Exists(Path.Join(nested, "Example.txt")), "never transfer a changed source");
            // Test the local removal boundary with a pinned fixture standing in
            // for an uploaded file. The hosted Windows check also exercises SMB.
            var original=FileOperations.Pick(path);
            var destination=Path.Join(target,"Example.txt");
            File.WriteAllText(destination,"Bad length");
            using(var output=File.OpenHandle(destination))
            {
                expect(Rejected(()=>FileOperations.CompleteUpload(original,output,default)) && File.Exists(path),
                    "same-length content mismatch retains the source");
            }
            File.Copy(path,destination,true);
            using(var output=File.OpenHandle(destination))
            {
                expect(Cancelled(()=>FileOperations.CompleteUpload(original,output,cancel)) && File.Exists(path),
                    "cancellation retains the source");
                expect(Rejected(()=>FileOperations.CompleteUpload(original with { FileId=Guid.NewGuid() },output,default)) &&
                    File.Exists(path),"never remove a replaced source");
                FileOperations.CompleteUpload(original,output,default);
                expect(!File.Exists(path) && File.ReadAllText(destination)=="New length","remove only a byte-verified original");
            }
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void CheckLargePlan(Action<bool,string> expect)
    {
        // Exceed the old 50,000-item and 32 Mi-character budgets without
        // creating that many files on a developer's PC or accessing a share.
        const int count=115_000;
        var date=DateTime.UnixEpoch;
        string prefix=@"C:\Samples\"+new string('p',153)+@"\";
        using var plan=new FileShares.TransferPlan();
        using var receipts=new FileShares.TransferPlan();
        long mark=0,bytes=0;
        for(int i=0;i<count;i++)
        {
            string name=$"Item-{i:D6}";
            var source=new FileItem(prefix+name,name,i==0,i,date)
                {FileId=new Guid(i,0,0,new byte[8]),Volume=17,LegacyId=true};
            long position=plan.Append(source,@"\\example.invalid\Disk\"+source.Path[3..]);
            if(i==0)mark=position;
            bytes+=i;
        }
        plan.Keep(mark);
        expect(plan.Count==count && plan.Spilled && plan.Bytes==bytes,"large plans spill with exact totals");
        int index=0;
        foreach(var step in plan.Read(false))
        {
            if(step.Source.Size!=index || step.Keep!=(index==0) || step.Created!=null ||
               !step.Source.LegacyId || step.Source.Volume!=17 || step.Source.ModifiedUtc!=date)
                throw new InvalidDataException("Large transfer plan did not round-trip.");
            receipts.Append(step.Source,step.Target,step.Keep,step.Source with {Path=step.Target,Volume=18,LegacyId=false});
            index++;
        }
        expect(index==count && receipts.Spilled && receipts.Count==count,"complete receipt journal");
        foreach(var step in receipts.Read(true))
        {
            if(step.Source.Size!=--index || step.Created is not {Volume:18,LegacyId:false} ||
               step.Created.Path!=step.Target || step.Source.FileId!=step.Created.FileId || step.Keep!=(index==0))
                throw new InvalidDataException("Large move verification order changed.");
        }
        expect(index==0,"large receipt replay reaches the first directory last");
    }

    private static bool Rejected(Action act)
    {
        try { act(); return false; }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException) { return true; }
    }
    private static bool Cancelled(Action act)
    {
        try { act(); return false; }
        catch (OperationCanceledException) { return true; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle DirectoryHandle(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);
}
