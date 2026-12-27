using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

internal sealed record FilesFrame(string Device, WorkspaceBounds Area, WorkspaceBounds Bounds, string State)
{
    internal bool Valid => Device is { Length: >0 and <=256 } && !Device.Any(char.IsControl) &&
        Area.Valid && Bounds.Valid && State is "Normal" or "Minimized" or "Maximized";
}

// A session has either Windows app identities or the shell's small catalogue.
// There is deliberately no launch command, environment or arbitrary URI field.
internal sealed record DesktopSession(Guid Id, string Name, DateTimeOffset Saved, AppSession? Apps,
    FilesSession? Files, ShellSession? Shell)
{
    public FilesFrame? Frame { get; init; }
    public Guid Desktop { get; init; }
    public string? WorkspaceId { get; init; }
    public bool Personalise { get; init; }
    internal FilesSession? Tabs => Shell?.Files ?? Files;
    internal int Count => Shell?.Count ?? ((Apps?.Count ?? 0) + (Files != null ? 1 : 0));
    internal static bool ValidName(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length<=70 &&
        text.Trim()==text && !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);

    internal bool Valid(bool shell) => Id!=Guid.Empty && Saved!=default && ValidName(Name) &&
        (shell ? Shell is { Valid:true } && Apps==null && Files==null && Frame==null && Desktop==Guid.Empty &&
             WorkspaceId==null && !Personalise :
         Shell==null && Apps is { Valid:true } && Count>0 &&
             (Files==null ? Frame==null : Files.Valid && (Frame==null || Frame.Valid)) &&
             (WorkspaceId==null ? !Personalise : Guid.TryParseExact(WorkspaceId,"D",out var id) && id!=Guid.Empty));

    internal DesktopSession Select(HashSet<string> chosen, HashSet<int> tabNumbers, bool look)
    {
        FilesSession? result=null;
        if (Tabs is { } files)
        {
            var indices=Enumerable.Range(0,files.Tabs.Length).Where(tabNumbers.Contains).ToArray();
            if (indices.Length!=0)
                result=new(indices.Select(i=>files.Tabs[i]).ToArray(), Math.Max(0,Array.IndexOf(indices,files.ActiveTab)),
                    files.LargeThumbnails);
        }
        if (Shell is { } shell)
            return this with { Shell=shell with
            {
                Windows=shell.Windows.Where(w=>w.Key=="files" ? result!=null : chosen.Contains(w.Key)).ToArray(),
                Look=look ? shell.Look : null, Files=result
            }};
        return this with { Apps=Apps!.Select(chosen), Files=result, Frame=result==null ? null : Frame };
    }

    internal bool SameLayout(DesktopSession other) =>
        WorkspaceId==other.WorkspaceId && Personalise==other.Personalise && Desktop==other.Desktop &&
        Frame==other.Frame && Apps!=null && other.Apps!=null &&
        Apps.Windows.SequenceEqual(other.Apps.Windows) && Apps.Launchers.SequenceEqual(other.Apps.Launchers) &&
        SameTabs(Files,other.Files);

    internal static bool SameTabs(FilesSession? first,FilesSession? second) =>
        first==second || (first!=null && second!=null && first.ActiveTab==second.ActiveTab &&
            first.LargeThumbnails==second.LargeThumbnails && first.Tabs.SequenceEqual(second.Tabs));
}

internal sealed record SessionBook
{
    internal const int Limit = 32;
    public int Version { get; init; } = 1;
    public string Mode { get; init; } = "Off";
    public DesktopSession? Latest { get; init; }
    public DesktopSession? Recovery { get; init; }
    public DesktopSession? Interrupted { get; init; }
    public DesktopSession[] Desktops { get; init; } = [];
    public DesktopSession[] Named { get; init; } = [];

    internal string SignInPlan(bool requested, bool allowed, bool registered, bool disabled, bool recoveredOrBusy)
    {
        if (!requested || !allowed || !registered || disabled || Latest==null || Mode=="Off") return "Off";
        return Mode=="Automatic" && !recoveredOrBusy ? "Automatic" : "Review";
    }

    internal IEnumerable<DesktopSession> All()
    {
        if (Latest!=null) yield return Latest;
        if (Recovery!=null) yield return Recovery;
        if (Interrupted!=null) yield return Interrupted;
        foreach (var desktop in Desktops) yield return desktop;
        foreach (var item in Named) yield return item;
    }

    internal bool Valid(bool shell)
    {
        if (Version!=1 || Mode is not ("Off" or "Review" or "Automatic") ||
            (shell && (Mode!="Off" || Latest!=null || Recovery!=null || Interrupted!=null || Desktops is not {Length:0})) ||
            Named is not {Length:<=Limit} || Desktops is not {Length:<=8} ||
            !All().All(d=>d!=null && d.Valid(shell))) return false;
        var linked=Named.Where(s=>s.WorkspaceId!=null).ToList();
        return Named.DistinctBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).Count()==Named.Length &&
            linked.DistinctBy(s=>s.WorkspaceId,StringComparer.OrdinalIgnoreCase).Count()==linked.Count &&
            Desktops.All(s=>s.Desktop!=Guid.Empty && s.Desktop!=Latest?.Desktop) &&
            Desktops.DistinctBy(s=>s.Desktop).Count()==Desktops.Length && All().DistinctBy(s=>s.Id).Count()==All().Count();
    }

    internal DesktopSession? Linked(string? id) => id==null ? null :
        Named.FirstOrDefault(s=>string.Equals(s.WorkspaceId,id,StringComparison.OrdinalIgnoreCase));

    internal SessionBook Put(DesktopSession item)
    {
        if (!DesktopSession.ValidName(item.Name) || Named.Any(s=>s.Id!=item.Id &&
            string.Equals(s.Name,item.Name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Choose a unique name of up to 70 characters.");
        if (Linked(item.WorkspaceId) is { } linked && linked.Id!=item.Id)
            throw new InvalidDataException("This workspace already has a session. Replace it or choose another workspace.");
        var list=Named.Where(s=>s.Id!=item.Id).Prepend(item).ToArray();
        if (list.Length>Limit) throw new InvalidDataException("Remove a saved session before adding another.");
        return this with { Named=list };
    }

    internal SessionBook Forget(Guid id) => this with
    {
        Named=Named.Where(s=>s.Id!=id).ToArray(), Desktops=Desktops.Where(s=>s.Id!=id).ToArray(),
        Latest=Latest?.Id==id ? null : Latest, Recovery=Recovery?.Id==id ? null : Recovery,
        Interrupted=Interrupted?.Id==id ? null : Interrupted
    };

    internal SessionBook Remember(DesktopSession item)
    {
        if (!item.Valid(false)) throw new InvalidDataException("No eligible windows or tabs.");
        if (Latest?.SameLayout(item)==true) return this;
        var previous=Desktops.Where(s=>s.Desktop!=item.Desktop);
        if (Latest is { } last && last.Desktop!=Guid.Empty && last.Desktop!=item.Desktop)
            previous=previous.Prepend(last with { Id=Guid.NewGuid(),Name="Other desktop" });
        return this with { Latest=item with { Name="Last session" },Desktops=previous.Take(8).ToArray() };
    }

    // Freeze the pre-login state before the first restore attempt. Automatic
    // refreshes cannot overwrite this rescue copy during the current login.
    internal SessionBook Checkpoint() => Latest==null ? this :
        this with { Recovery=Latest with { Id=Guid.NewGuid(),Name="Before sign-in" } };

    internal SessionBook KeepInterrupted() => Latest==null ? this :
        this with { Interrupted=Latest with { Id=Guid.NewGuid(),Name="Before app exit" } };
}

internal sealed class SessionLibrary
{
    private const int MaxBytes=8*1024*1024;
    private static readonly JsonSerializerOptions Json=new()
    {
        MaxDepth=20, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations=true, RespectRequiredConstructorParameters=true
    };
    private readonly string _folder, _file;
    private byte[]? _original;
    internal bool Shell { get; }
    internal string? Error { get; }
    internal SessionBook Book { get; private set; } = new();
    internal SessionLibrary(string folder,bool shell)
    {
        Shell=shell;
        _folder=folder;
        _file=Path.Combine(folder,shell ? "shell-sessions.json" : "sessions.json");
        try
        {
            _original=Read();
            if (_original==null) return;
            var data=JsonSerializer.Deserialize<SessionBook>(_original,Json);
            if (data==null || !data.Valid(shell)) throw new InvalidDataException();
            Book=data;
        }
        catch (Exception ex) when (Expected(ex))
        { Error="Saved sessions could not be verified. The original file has been kept."; }
    }

    internal static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or InvalidOperationException or ArgumentException or NotSupportedException or InvalidDataException
        or System.Security.SecurityException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException
        or TimeoutException or OverflowException;

    private byte[]? Read()
    {
        if (!Directory.Exists(_folder)) return null;
        if (!WorkspaceTarget.AvailableFolder(_folder)) throw new IOException();
        try
        {
            if ((File.GetAttributes(_file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0) throw new IOException();
            using var stream=new FileStream(_file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if (stream.Length is <1 or >MaxBytes) throw new InvalidDataException();
            byte[] bytes=new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
    }

    internal void Save(SessionBook next)
    {
        if (Error!=null || !next.Valid(Shell)) throw new InvalidDataException("Invalid session. Existing data was kept.");
        if (ReferenceEquals(next,Book)) return;
        var data=JsonSerializer.SerializeToUtf8Bytes(next,Json);
        if (data.Length>MaxBytes) throw new InvalidDataException("Reduce the number of saved sessions.");
        Directory.CreateDirectory(_folder);
        if (!WorkspaceTarget.AvailableFolder(_folder)) throw new IOException();
        using var guard=new FileStream(_file+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        if (!Read().AsSpan().SequenceEqual(_original)) throw new IOException("Sessions changed elsewhere. Reopen Daybreak.");
        var temp=Path.Combine(_folder,Path.GetRandomFileName());
        var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using (stream) { stream.Write(data); stream.Flush(true); }
            File.Move(temp,_file,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        _original=data;
        Book=next;
    }
}
