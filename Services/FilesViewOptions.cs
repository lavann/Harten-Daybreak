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

// Explicit snapshots only. No path history or filenames in the settings file.
internal sealed record FolderView(int Mode,string Sort,bool Descending,bool Group)
{
    internal bool Valid=>Mode is >=0 and <=2 && Sort is "Name" or "Type" or "Modified" or "Size";
    private const string Filename="folder-views.json";
    private static readonly object Gate=new();
    private static string Key(string folder)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(FileShares.Normalize(folder).ToUpperInvariant())));
    private static System.Collections.Generic.Dictionary<string,FolderView> Read(string root)
    {
        var path=Path.Join(root,Filename);
        if(!File.Exists(path))return [];
        try
        {
            var data=JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string,FolderView>>(LaptopProfiles.ReadBounded(path,65536));
            if(data==null || data.Count>256)throw new InvalidDataException();
            foreach(var entry in data)
                if(entry.Key.Length!=64 || entry.Value?.Valid!=true)throw new InvalidDataException();
            return data;
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid folder view settings.",ex);}
    }
    internal static FolderView? Load(string root,string folder)
    {
        lock(Gate)return Read(root).TryGetValue(Key(folder),out var view)?view:null;
    }
    internal static void Store(string root,string folder,FolderView? view)
    {
        lock(Gate)
        {
            var data=Read(root);string key=Key(folder);
            if(view==null)data.Remove(key);
            else if(!view.Valid)throw new ArgumentException("Invalid folder view.");
            else data[key]=view;
            if(data.Count>256)throw new IOException("Forget an older folder view first.");
            LaptopProfiles.Atomic(root,Filename,JsonSerializer.SerializeToUtf8Bytes(data));
        }
    }
}
