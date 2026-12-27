using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

// Profiles deliberately model only refresh cadence and weather. No process
// priorities, launch targets, links or commands are deserialised here.
internal sealed record ShellProject(Guid Id, string Name, ProjectJournal Journal,
    string[] Agents, string? ProfileId = null, Guid? LayoutId = null)
{
    internal WorkProfile? Profile => WorkProfile.Defaults.FirstOrDefault(p => p.Id == ProfileId);
    internal static ShellProject New(string name) => new(Guid.NewGuid(),name,new("",[],[]),[]);
    internal ShellProject Checked()
    {
        if (Id == Guid.Empty || !DesktopSession.ValidName(Name) || Journal == null ||
            Agents is not { Length: <=100 } || Agents.Any(id => !AgentProviders.ValidId(id)) ||
            Agents.Distinct(StringComparer.Ordinal).Count()!=Agents.Length ||
            (ProfileId!=null && Profile==null) || LayoutId==Guid.Empty)
            throw new InvalidDataException("Check the project name, profile and agent selection.");
        return this with { Journal = Journal.Validate() };
    }
}

internal sealed class ShellProjects
{
    internal const int Limit = 24;
    private readonly List<ShellProject> _items = [];
    internal IReadOnlyList<ShellProject> Items => _items;
    internal ShellProject? Current { get; private set; }
    internal WorkProfile? Active { get; private set; }
    internal Action? Changed { get; set; }

    internal void Select(ShellProject? value)
    {
        if (value != null)
        {
            var item = value.Checked();
            if (_items.Any(p=>p.Id!=item.Id && p.Name.Equals(item.Name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Use a different project name.");
            if (_items.Count>=Limit && !_items.Any(p=>p.Id==item.Id))
                throw new InvalidDataException("Remove a project from this session first.");
            _items.RemoveAll(p=>p.Id==item.Id);
            _items.Insert(0,item);
            Current=item;
        }
        else Current=null;
        UseProfile(Current?.ProfileId);
    }

    internal void Remove()
    {
        _items.RemoveAll(p=>p.Id==Current?.Id);
        Select(_items.FirstOrDefault());
    }

    internal void UseProfile(string? id)
    {
        Active = id==null ? null : WorkProfile.Defaults.First(p=>p.Id==id);
        Changed?.Invoke();
    }
}

// Constructed only when the user asks to save or load. Choosing a project
// does not itself create a file or open any saved shell session.
internal sealed class ShellProjectStore
{
    internal const string FileName = "shell-projects.json";
    private const int MaxBytes=2*1024*1024;
    private sealed record Document(int Version,ShellProject[] Items);
    private readonly string _root, _path;
    internal ShellProject[] Items { get; private set; }
    private readonly byte[]? _before;
    private static readonly JsonSerializerOptions Format = new()
    {
        MaxDepth = 8, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal ShellProjectStore(string root)
    {
        _root=root;
        _path=Path.Combine(root,FileName);
        _before=Read();
        if (_before==null) { Items=[]; return; }
        var saved=JsonSerializer.Deserialize<Document>(_before,Format);
        if (saved is not {Version:1,Items.Length:<= ShellProjects.Limit} || saved.Items.Any(item=>item==null) ||
            saved.Items.DistinctBy(p=>p.Id).Count()!=saved.Items.Length ||
            saved.Items.DistinctBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Count()!=saved.Items.Length)
            throw new InvalidDataException("Check the saved shell projects.");
        Items=saved.Items.Select(project=>project.Checked()).ToArray();
    }

    private byte[]? Read()
    {
        if (!Directory.Exists(_root)) return null;
        if (!WorkspaceTarget.AvailableFolder(_root)) throw new IOException();
        try
        {
            if ((File.GetAttributes(_path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new IOException();
            using var input=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if (input.Length is <1 or >MaxBytes) throw new InvalidDataException();
            var bytes=new byte[input.Length];
            input.ReadExactly(bytes);
            return bytes;
        }
        catch(FileNotFoundException) { return null; }
    }

    internal void Save(ShellProject project)
    {
        var item=project.Checked();
        var items=Items.Where(p=>p.Id!=item.Id).Prepend(item).ToArray();
        if (items.Length>ShellProjects.Limit || items.DistinctBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Count()!=items.Length)
            throw new InvalidDataException("Choose a unique name or remove another saved project.");
        Write(items);
    }

    internal void Forget(Guid id) => Write(Items.Where(p=>p.Id!=id).ToArray());

    private void Write(ShellProject[] items)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new Document(1,items),Format);
        if(bytes.Length>MaxBytes) throw new InvalidDataException("Shell projects are too large to save.");
        Directory.CreateDirectory(_root);
        if(!WorkspaceTarget.AvailableFolder(_root)) throw new IOException();
        using var guard=new FileStream(_path+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        if(!Read().AsSpan().SequenceEqual(_before)) throw new IOException("Saved projects changed.");
        var temp=Path.Combine(_root,Path.GetRandomFileName());
        var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using (output) { output.Write(bytes); output.Flush(true); }
            File.Move(temp,_path,true);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
        Items=items;
    }
}
