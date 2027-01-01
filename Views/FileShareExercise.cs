using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// Exercise the runner's own files over an existing loopback share. Never
// create a mapping or share, edit ACLs, or supply credentials.
internal static class FileShareExercise
{
    internal static async Task<string> Run()
    {
        if (!ShellTrial.Hosted || !OperatingSystem.IsWindows() ||
            !TrialDesktop.On(TrialDesktop.Home) || !TrialDesktop.Active(TrialDesktop.Home))
            throw new InvalidOperationException("The share exercise requires the disposable Windows VM.");
        return await Task.Run(Verify);
    }

    private static string Verify()
    {
        const string skipped = "skipped · no accessible existing localhost administrative share for the VM fixture";
        string parent = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        if (!WorkspaceTarget.AvailableFolder(parent)) return skipped;
        string root = Directory.CreateTempSubdirectory("Daybreak-share-").FullName;
        string published = Path.Join(root, "Shared");
        string outgoing = Path.Join(root, "Upload.txt");
        string incoming = Path.Join(published, "Download.txt");
        string received = Path.Join(root, "Download.txt");
        string sent = Path.Join(published, "Upload.txt");
        string localMove=Path.Join(root,"Move.txt");
        string remoteMove=Path.Join(published,"Move.txt");
        string reconciled=Path.Join(published,"Move-1-reconcile.txt");
        string project=Path.Join(root,"Project");
        string uploadedProject=Path.Join(published,"Project");
        string history=Path.Join(project,".git");
        string uploadedHistory=Path.Join(uploadedProject,".git");
        string pack=Path.Join(history,"fixture.pack");
        string uploadedPack=Path.Join(uploadedHistory,"fixture.pack");
        string seed = Guid.NewGuid().ToString("N");
        byte[] sample = Encoding.UTF8.GetBytes("Fictional project notes " + seed);
        byte[] change = Encoding.UTF8.GetBytes("Example design review " + seed);
        static void Write(string path, byte[] bytes)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            stream.Write(bytes);
        }
        static bool Matches(string path, byte[] expected)
        {
            if (FileInventory.ExcludedAttributes(File.GetAttributes(path))) return false;
            using var stream = File.OpenRead(path);
            if (stream.Length != expected.Length) return false;
            byte[] bytes = new byte[expected.Length];
            stream.ReadExactly(bytes);
            return bytes.AsSpan().SequenceEqual(expected);
        }
        static void Clean(string path, byte[] value)
        {
            if (!File.Exists(path)) return;
            if (!Matches(path, value)) throw new IOException("Unexpected VM fixture contents.");
            File.Delete(path);
        }
        string step = "setup";
        try
        {
            if (!WorkspaceTarget.AvailableFolder(root) ||
                !parent.Equals(Path.GetDirectoryName(root), StringComparison.OrdinalIgnoreCase)) return skipped;
            Directory.CreateDirectory(published);
            Write(incoming, sample);
            Write(outgoing, change);
            string share = @"\\localhost\" + root[0] + "$" + published[2..];
            try
            {
                // Prove this address reaches precisely our fresh local fixture
                // independently from the code under test, before any SMB write.
                if (!Matches(Path.Join(share, "Download.txt"), sample)) return skipped;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or
                NotSupportedException or System.Security.SecurityException) { return skipped; }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = deadline.Token;
            step = "browse";
            var listing = FileBrowser.Browse(share, token);
            if (listing.Truncated || listing.Items is not [{ Name: "Download.txt", OnShare: true } row])
                throw new IOException("Loopback folder was not listed correctly.");
            step = "preview";
            if (!FileBrowser.IsCurrent(row) || FileBrowser.Preview(row, token) != Encoding.UTF8.GetString(sample))
                throw new IOException("Network preview did not match the source.");
            step = "download";
            if (FileShares.Copy([row], root, token, null).Single() != received || !Matches(received, sample))
                throw new IOException("The local copy did not match the source.");
            step = "upload";
            var source = FileOperations.Pick(outgoing);
            string uploaded = FileShares.Copy([source], share, token, null).Single();
            if (uploaded != Path.Join(share, "Upload.txt") || !Matches(sent, change))
                throw new IOException("The network copy did not match the source.");
            step = "collision";
            bool rejected = false;
            try { FileShares.Copy([source], share, token, null); }
            catch (IOException) { rejected = true; }
            if (!rejected || !Matches(sent, change)) throw new IOException("Expected a rejected duplicate.");
            step = "verified move";
            Write(localMove,sample);
            var transfer=new FileBatch();
            var moved=transfer.Transfer([FileOperations.Pick(localMove)],share,true,token).Single();
            if(moved!=Path.Join(share,"Move.txt") || File.Exists(localMove) || !Matches(remoteMove,sample) ||
                transfer.CanUndo)throw new IOException("Verified move failed.");
            step="network move collision";
            Write(localMove,change);
            var next=transfer.Transfer([FileOperations.Pick(localMove)],share,true,token).Single();
            if(next!=Path.Join(share,"Move-1-reconcile.txt") || File.Exists(localMove) ||
                !Matches(remoteMove,sample) || !Matches(reconciled,change))
                throw new IOException("Move collision did not preserve both files.");
            step="project move";
            Directory.CreateDirectory(history);
            File.SetAttributes(history,FileAttributes.Hidden);
            Write(pack,change);
            File.SetAttributes(pack,FileAttributes.ReadOnly);
            transfer.Transfer([FileOperations.Pick(project)],share,true,token,project:true);
            if(Directory.Exists(project) || !Matches(uploadedPack,change) ||
                !File.GetAttributes(uploadedPack).HasFlag(FileAttributes.ReadOnly) ||
                !File.GetAttributes(uploadedHistory).HasFlag(FileAttributes.Hidden))
                throw new IOException("Project metadata did not survive the transfer.");
            step="permanent deletion of uploaded fixture";
            var disposable=FileShares.Pick(Path.Join(share,"Project"));
            new FileBatch().PermanentDelete([disposable],token);
            if(Directory.Exists(uploadedProject) || !Matches(incoming,sample))throw new IOException("Wrong permanent deletion result.");
            step="network folder creation and rename";
            var added=FileShares.MakeDirectory(share,"Created",token).Single();
            var changed=FileShares.RenameOne(FileShares.Pick(added),"Renamed",token).Single();
            if(Directory.Exists(added)||!Directory.Exists(changed))throw new IOException("Rename did not take effect.");
            new FileBatch().PermanentDelete([FileShares.Pick(changed)],token);
            return "localhost SMB browse, preview, upload, download, verified move, auto-rename, hidden project and read-only files verified · permanent deletion verified · new folder and rename verified";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"Loopback share check failed during {step} ({e.GetType().Name}): {e.Message}", e);
        }
        finally
        {
            // Only named local fixtures, each verified against its unique content.
            if (!WorkspaceTarget.AvailableFolder(root) ||
                (Directory.Exists(published) && !WorkspaceTarget.AvailableFolder(published)))
                throw new IOException("VM fixture folder changed.");
            Clean(sent, change);
            Clean(received, sample);
            Clean(incoming, sample);
            Clean(outgoing, change);
            if(File.Exists(localMove))Clean(localMove,Matches(localMove,sample)?sample:change);
            Clean(remoteMove,sample);
            Clean(reconciled,change);
            foreach(string path in new[]{pack,uploadedPack})
            {
                if(!File.Exists(path))continue;
                if(!Matches(path,change))throw new IOException("Changed project fixture.");
                File.SetAttributes(path,FileAttributes.Normal);
                File.Delete(path);
            }
            foreach(string directory in new[]{history,uploadedHistory,project,uploadedProject})
                if(Directory.Exists(directory))Directory.Delete(directory);
            if (Directory.Exists(published)) Directory.Delete(published);
            Directory.Delete(root);
        }
    }
}
