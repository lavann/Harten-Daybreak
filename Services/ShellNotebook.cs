using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

// The optional notebook contains only a note and the outstanding checklist.
// Opening the shell never reads a notebook or reuses Command Centre data.
internal sealed record ShellNotebook(string Note,string[] Tasks,DateTimeOffset Edited)
{
    internal const string FileName="shell-notebook.json";
    internal bool Valid => Edited!=default && Note is {Length:<=Profile.NoteLimit} &&
        Tasks is {Length:<=Profile.ItemLimit} && Tasks.All(t=>!string.IsNullOrWhiteSpace(t) &&
            t.Length<=Profile.ItemLength && !t.Any(char.IsControl));
    internal static ShellNotebook Load(string folder)
    {
        string path=Path.Combine(folder,FileName);
        if(!WorkspaceTarget.AvailableFolder(folder) || (File.GetAttributes(path)&
            (FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Directory))!=0)
            throw new InvalidDataException();
        using var stream=new FileStream(path, FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length is <1 or >262144)throw new InvalidDataException();
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        var data=JsonSerializer.Deserialize<ShellNotebook>(bytes,new JsonSerializerOptions {
            MaxDepth=6, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters=true, RespectNullableAnnotations=true });
        return data is {Valid:true}?data:throw new InvalidDataException();
    }

    internal void Save(string folder, ShellNotebook? expected)
    {
        if(!Valid)throw new InvalidDataException();
        Directory.CreateDirectory(folder);
        if(!WorkspaceTarget.AvailableFolder(folder))throw new IOException();
        var dest=Path.Combine(folder,FileName);
        using var sync=new FileStream(dest+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        if(expected!=null)
        {
            var prior=Load(folder);
            if (expected.Note!=prior.Note || expected.Edited!=prior.Edited || !expected.Tasks.SequenceEqual(prior.Tasks))
                throw new IOException("The notebook changed.");
        }
        string temp=Path.Combine(folder,Path.GetRandomFileName());
        var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using(output)JsonSerializer.Serialize(output,this);
            File.Move(temp,dest,expected!=null);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
}
