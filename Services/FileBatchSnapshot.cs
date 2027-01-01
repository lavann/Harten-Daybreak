using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Daybreak;

// Optional local source snapshot. Persist only a digest for each selection.
internal static class TransferSnapshot
{
    internal static string Capture(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(FileShares.IsMapped(path))throw new IOException("Content checks require a local source.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[128*1024];
        void Visit(string current,int depth)
        {
            token.ThrowIfCancellationRequested();
            if(depth>128)throw new IOException("Source exceeds the snapshot depth limit.");
            var flags=File.GetAttributes(current);
            if((flags&(FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x440000))!=0)
                throw new IOException("Cannot snapshot a link or cloud placeholder. No files transferred.");
            var name=Encoding.Unicode.GetBytes(Path.GetFileName(current));
            hash.AppendData(BitConverter.GetBytes(name.Length));
            hash.AppendData(name);
            hash.AppendData(BitConverter.GetBytes((int)flags));
            if(flags.HasFlag(FileAttributes.Directory))
            {
                var children=Directory.EnumerateFileSystemEntries(current).Select(child=>{
                    token.ThrowIfCancellationRequested();return child;
                }).OrderBy(child=>child,StringComparer.Ordinal).ToArray();
                hash.AppendData(BitConverter.GetBytes(children.Length));
                foreach(var child in children)Visit(child,depth+1);
                return;
            }
            using var input=new FileStream(current,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.SequentialScan);
            hash.AppendData(BitConverter.GetBytes(input.Length));
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int n=input.Read(buffer);
                if(n==0)break;
                hash.AppendData(buffer,0,n);
            }
        }
        Visit(path,0);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
