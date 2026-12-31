using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    internal static void BuildPlan(IReadOnlyList<FileItem> items,string destination,string[] targets,bool move,
        TransferPlan plan,CancellationToken token,IProgress<string>? progress,out int omitted,bool project=false)
    {
        token.ThrowIfCancellationRequested();
        var sources=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped=0;
        foreach(var item in items)
            if(!sources.Add(item.Path))throw new IOException("An item was selected twice.");
        for(int i=0;i<items.Count;i++)
        {
            var item=items[i];
            for(string? ancestor=Path.GetDirectoryName(item.Path);ancestor!=null;ancestor=Path.GetDirectoryName(ancestor))
                if(sources.Contains(ancestor))throw new IOException("Select the folder or its contents, not both.");
            if(!move)targets[i]=Normalize(Path.Join(destination,item.Name));
            if(!reserved.Add(targets[i]))throw new IOException("Two items have the same destination.");
            if(File.Exists(targets[i]) || Directory.Exists(targets[i]))
                throw new IOException("That name already exists in the destination.");
            Visit(item,targets[i],0);
        }
        omitted=skipped;

        void Visit(FileItem item,string target,int depth)
        {
            token.ThrowIfCancellationRequested();
            if(depth>=128)throw new IOException("This tree exceeds 128 nested levels. Choose a folder further down.");
            if(item.FileId==Guid.Empty || item.Name.Length==0 || Normalize(item.Path)!=item.Path ||
               Path.GetDirectoryName(item.Path)==null || Path.GetFileName(item.Path)!=item.Name)
                throw new IOException(Changed);
            if(target.Equals(item.Path,StringComparison.OrdinalIgnoreCase) ||
               (item.IsFolder && target.StartsWith(item.Path+"\\",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose a destination outside the source folder.");
            if(item.IsFolder)
            {
                var current=item.OnShare?Pick(item.Path):FileOperations.PickForTransfer(item.Path,project);
                if(item with {ModifiedUtc=current.ModifiedUtc}!=current)throw new IOException(Changed);
                item=current;
            }
            long position=plan.Append(item,target);
            if(plan.Count%256==0)progress?.Report($"Checking {plan.Count:N0} items · {DriveSpace.Size(plan.Bytes)}");
            if(!item.IsFolder)return;
            // Consume one native directory page at a time, independently of
            // the UI's entry and path-display budgets.
            int before=skipped;
            void Child(FileItem child)=>Visit(child,Normalize(Path.Join(target,child.Name)),depth+1);
            var children=item.OnShare?List(item.Path,token,Child):
                FileBrowser.ReadBounded(item.Path,token,FileBrowser.Limit,Child,project);
            if(children.Truncated)throw new IOException("The folder listing is incomplete.");
            skipped=checked(skipped+children.Skipped);
            if(before!=skipped)plan.Keep(position);
        }
    }

    // The UI's row limit is independent of the number of descendants in a
    // transfer. Keep small plans in memory and spill only metadata to a
    // private, delete-on-close local file. No file contents go into the plan.
    internal sealed class TransferPlan : IDisposable
    {
        private const int MemoryLimit=1024*1024;
        private static readonly Encoding Utf8=new UTF8Encoding(false,true);
        private Stream _store=new MemoryStream();
        private BinaryWriter _writer;
        internal int Count {get;private set;}
        internal long Bytes {get;private set;}
        internal bool Spilled=>_store is FileStream;
        internal TransferPlan()=>_writer=new BinaryWriter(_store,Utf8,true);

        private void Spill()
        {
            var directory=Path.GetTempPath();
            if(IsMapped(directory) || !FileBrowser.Local(new DriveInfo(directory).DriveType))
                throw new IOException("Large transfers need a local temporary folder.");
            var file=new FileStream(Path.Join(directory,Path.GetRandomFileName()),FileMode.CreateNew,
                FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose);
            try
            {
                _writer.Flush();
                _store.Position=0;
                _store.CopyTo(file);
                _writer.Dispose();
                _store.Dispose();
                _store=file;
                _writer=new BinaryWriter(_store,Utf8,true);
            }
            catch{file.Dispose();throw;}
        }

        private void Metadata(FileItem row)
        {
            _writer.Write(row.IsFolder);
            _writer.Write(row.Size);
            _writer.Write(row.ModifiedUtc.ToBinary());
            _writer.Write(row.Volume);
            Span<byte> id=stackalloc byte[16];
            row.FileId.TryWriteBytes(id);
            _writer.Write(id);
            _writer.Write(row.LegacyId);
        }
        private static FileItem Metadata(BinaryReader reader,string path)
        {
            return new FileItem(path,Path.GetFileName(path),reader.ReadBoolean(),reader.ReadInt64(),
                DateTime.FromBinary(reader.ReadInt64()))
            {
                Volume=reader.ReadUInt64(), FileId=new Guid(reader.ReadBytes(16)), LegacyId=reader.ReadBoolean()
            };
        }

        internal long Append(FileItem source,string target,bool keep=false,FileItem? created=null)
        {
            if(_store.Position>=MemoryLimit && !Spilled)Spill();
            if(created!=null && created.Path!=target)throw new IOException(Changed);
            long position=_store.Position;
            _writer.Write(keep);
            _writer.Write(source.Path);
            _writer.Write(target);
            Metadata(source);
            _writer.Write(created!=null);
            if(created!=null)Metadata(created);
            // A trailing length allows reverse traversal without an offset
            // per entry. The receipt phase removes children before parents.
            _writer.Write(checked((int)(_store.Position-position)+sizeof(int)));
            Count=checked(Count+1);
            Bytes=checked(Bytes+source.Size);
            return position;
        }

        internal void Keep(long position)
        {
            long end=_store.Position;
            _store.Position=position;
            _writer.Write(true);
            _store.Position=end;
        }

        internal IEnumerable<(FileItem Source,string Target,bool Keep,FileItem? Created)> Read(bool reverse)
        {
            _writer.Flush();
            using var reader=new BinaryReader(_store,Utf8,true);
            long next=reverse?_store.Length:0;
            for(int i=0;i<Count;i++)
            {
                if(reverse)
                {
                    _store.Position=next-sizeof(int);
                    next-=reader.ReadInt32();
                }
                _store.Position=next;
                bool keep=reader.ReadBoolean();
                string original=reader.ReadString(),target=reader.ReadString();
                var source=Metadata(reader,original);
                var created=reader.ReadBoolean()?Metadata(reader,target):null;
                if(reader.ReadInt32()!=_store.Position-next)throw new InvalidDataException("Incomplete transfer plan.");
                if(!reverse)next=_store.Position;
                yield return (source,target,keep,created);
            }
        }

        public void Dispose()
        {
            try{_writer.Dispose();}
            finally{_store.Dispose();}
        }
    }
}
