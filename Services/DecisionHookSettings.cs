using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Daybreak;

// Only the provider's user file is editable here. Hook trust, policy, project
// settings and the provider's normal approval preferences belong to the provider.
internal sealed class DecisionHookSettings
{
    private const string Event = "PermissionRequest";
    private const int MaxBytes = 256 * 1024;
    private readonly string _home, _exe;
    private readonly JsonElement _group;
    private string? _observed;
    internal string PathName { get; }
    internal JsonElement Handler => _group.GetProperty("hooks")[0];

    internal DecisionHookSettings(string provider, string exe, string? home = null)
    {
        if (provider is not ("codex" or "claude")) throw new ArgumentException("Unknown provider.");
        bool codex = provider == "codex";
        _home = FileBrowser.Normalize(home ?? (codex ? AgentPulse.LocalHome : ClaudeCodeProvider.LocalHome));
        _exe = FileBrowser.Normalize(exe);
        if (_home.Length <= 3 || !_exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(_exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            _exe.Any(c => !char.IsLetterOrDigit(c) && !"\\: ._-()".Contains(c)))
            throw new InvalidDataException("Use the packaged Daybreak EXE in a local path without shell syntax.");
        PathName = Path.Combine(_home,codex ? "hooks.json" : "settings.json");
        // Codex invokes the user's Windows PowerShell. A pipeline keeps a GUI
        // executable's output attached. Claude's exec form needs no shell quoting.
        object command = codex
            ? new { type="command", command=$"& '{_exe}' --decision-hook codex | Out-String -Stream", timeout=75 }
            : new { type="command", command=_exe, args=new[]{"--decision-hook","claude"}, timeout=75 };
        string matcher=codex ? "^Bash$" : "^(Bash|PowerShell|Read)$";
        _group = JsonSerializer.SerializeToElement(new { matcher, hooks = new[]{command} });
    }

    internal bool Installed()
    {
        using var pins = new FileOperations.DirectoryPins();
        bool exists = PinHome(pins,create:false);
        var bytes = exists ? Read() : null;
        bool present = Inspect(bytes,out _,out _);
        _observed = Revision(bytes);
        return present;
    }

    internal void Enable() => Apply(true);
    internal void Disable() => Apply(false);

    private bool PinHome(FileOperations.DirectoryPins pins,bool create)
    {
        if (new DriveInfo(_home[..3]).DriveType != DriveType.Fixed)
            throw new IOException("Use a local provider settings folder.");
        string parent = Path.GetDirectoryName(_home)!;
        pins.Add(parent);
        if (!Directory.Exists(_home))
        {
            if (!create) return false;
            FileOperations.CreateFolder(parent,Path.GetFileName(_home));
        }
        pins.Add(_home);
        return true;
    }

    private static string Revision(byte[]? bytes) =>
        bytes == null ? "absent" : Convert.ToHexString(SHA256.HashData(bytes));

    private byte[]? Read()
    {
        try { _ = File.GetAttributes(PathName); }
        catch (FileNotFoundException) { return null; }
        // Read through a verified handle with a size cap, rejecting reparse
        // points, extra hard links, cloud placeholders and changed identities.
        return FileOperations.ClaudeData(FileOperations.Pick(PathName),complete:true);
    }

    private static void Unique(JsonElement node)
    {
        // JsonDocument validates the encoding of string values lazily.
        if (node.ValueKind==JsonValueKind.String) _=node.GetString();
        if (node.ValueKind==JsonValueKind.Array)
            foreach (var child in node.EnumerateArray()) Unique(child);
        if (node.ValueKind!=JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in node.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate provider setting.");
            Unique(property.Value);
        }
    }

    private static bool Field(JsonElement node,string field,JsonValueKind kind,out JsonElement value)
    {
        if (node.TryGetProperty(field,out value) && value.ValueKind==kind) return true;
        if (node.EnumerateObject().Any(p=>p.Name.Equals(field,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Invalid hook setting. Review it in the provider.");
        return false;
    }

    private bool Inspect(byte[]? bytes,out bool hasHooks,out bool hasOthers,bool enabling=false)
    {
        hasHooks=hasOthers=false;
        if (bytes==null) return false;
        using var document=JsonDocument.Parse(bytes.AsMemory(Bom(bytes)),new JsonDocumentOptions{MaxDepth=64});
        var root=document.RootElement;
        if (root.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("Expected a provider settings object.");
        Unique(root);
        if (enabling && root.TryGetProperty("disableAllHooks",out var disabled) && disabled.ValueKind!=JsonValueKind.False)
            throw new InvalidDataException("Hooks are disabled. Manage this setting in the provider.");
        hasHooks=Field(root,"hooks",JsonValueKind.Object,out var hooks);
        if (!hasHooks) return false;
        foreach (var entry in hooks.EnumerateObject())
            if (entry.Value.ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("An existing hook event is malformed. Review the file in the provider.");
        hasOthers=hooks.EnumerateObject().Any(p=>p.Name!=Event);
        if (!Field(hooks,Event,JsonValueKind.Array,out var requests)) return false;
        if (requests.GetArrayLength()!=1 || !JsonElement.DeepEquals(requests[0],_group) ||
            !requests[0].GetProperty("hooks")[0].GetProperty("timeout").TryGetInt32(out _))
            throw new InvalidDataException("A different PermissionRequest hook is configured. Review it in the provider.");
        return true;
    }

    private static int Bom(byte[] bytes) => bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;

    // Splice one property, retaining all unrelated bytes, including number
    // representations, escape sequences, whitespace and the original BOM.
    private byte[] Edit(byte[]? original,bool enable,bool hasHooks,bool hasOthers)
    {
        byte[] bytes=original ?? "{}"u8.ToArray();
        int bom=Bom(bytes);
        var r=new Utf8JsonReader(bytes.AsSpan(bom));
        r.Read();
        bool inside=enable ? hasHooks : hasOthers;
        if (inside)
        {
            while (r.Read() && r.TokenType==JsonTokenType.PropertyName)
            {
                bool match=r.ValueTextEquals("hooks"u8);
                r.Read();
                if (match) break;
                r.Skip();
            }
        }
        string key=inside ? Event : "hooks";
        int start=bom+(int)r.BytesConsumed;
        if (enable)
        {
            string item=$"\"{Event}\":[{_group.GetRawText()}]";
            if (!inside) item="\"hooks\":{"+item+"}";
            if (r.Read() && r.TokenType==JsonTokenType.PropertyName) item+=",";
            return [..bytes.AsSpan(0,start),..Encoding.UTF8.GetBytes(item),..bytes.AsSpan(start)];
        }
        int previous=-1;
        while (r.Read() && r.TokenType==JsonTokenType.PropertyName)
        {
            start=bom+(int)r.TokenStartIndex;
            bool match=r.GetString()==key;
            r.Read();
            r.Skip();
            int end=bom+(int)r.BytesConsumed;
            if (match)
            {
                if (previous>=0) start=previous;
                else if (r.Read() && r.TokenType==JsonTokenType.PropertyName)
                    end=Array.IndexOf(bytes,(byte)',',end)+1;
                return [..bytes.AsSpan(0,start),..bytes.AsSpan(end)];
            }
            previous=end;
        }
        throw new InvalidDataException("The provider settings changed. Check the hook again.");
    }

    private void Apply(bool enable)
    {
        using var pins = new FileOperations.DirectoryPins();
        if (enable)
        {
            if (new DriveInfo(_exe[..3]).DriveType!=DriveType.Fixed)
                throw new IOException("Use Daybreak on a fixed local drive.");
            pins.Add(Path.GetDirectoryName(_exe)!);
            if (FileOperations.Pick(_exe).IsFolder) throw new InvalidDataException("Daybreak EXE unavailable.");
        }
        if (!PinHome(pins,create:enable)) return;
        using var guard=new FileStream(PathName+".daybreak.lock",FileMode.CreateNew,FileAccess.Write,
            FileShare.None,1,FileOptions.DeleteOnClose);
        var current=Read();
        if (_observed!=null && Revision(current)!=_observed) throw Changed();
        if (Inspect(current,out bool hooks,out bool others,enabling:enable)==enable)
        {
            _observed=Revision(current);
            return;
        }
        var next=Edit(current,enable,hooks,others);
        if (next.Length>MaxBytes || Inspect(next,out _,out _)!=enable)
            throw new InvalidDataException("Could not validate the new provider settings.");

        var temp=Path.Combine(_home,Path.GetRandomFileName());
        bool created=false;
        try
        {
            using (var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                output.Write(next);
                output.Flush(true);
            }
            if (current==null) File.Move(temp,PathName);
            else
            {
                using var held=new FileStream(PathName,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if (Read() is not { } latest || !latest.AsSpan().SequenceEqual(current)) throw Changed();
                File.Replace(temp,PathName,null);
            }
            created=false;
            var saved=Read();
            if (saved==null || !saved.AsSpan().SequenceEqual(next)) throw Changed();
            _observed=Revision(saved);
        }
        finally { if (created) File.Delete(temp); }
    }

    private static IOException Changed() => new("Provider settings changed. Refresh before changing the hook.");
}
