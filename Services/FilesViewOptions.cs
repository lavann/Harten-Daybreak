using System;
using System.IO;
using System.Text.Json;

namespace Daybreak;

// Shared by Command Centre and the independent desktop. No listing paths,
// names or calculated totals are stored. A missing preference is opt-out.
internal sealed record FilesViewOptions(bool ShowFolderSizes=false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowHidden {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int ThumbnailSize {get;init;}
    internal const string FileName="files-view.json";
    internal static FilesViewOptions Load(string folder)
    {
        var path=Path.Combine(folder,FileName);
        if(!File.Exists(path))return new();
        if(new FileInfo(path).Length>4096)throw new InvalidDataException();
        try {return JsonSerializer.Deserialize<FilesViewOptions>(File.ReadAllBytes(path))??throw new InvalidDataException();}
        catch(JsonException e){throw new InvalidDataException("Invalid Files preferences.",e);}
    }

    internal void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,FileName);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
