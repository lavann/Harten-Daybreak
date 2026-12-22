using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// Only use the CLI installed with the current user's registered Windows app.
// Never search a checkout, working directory or PATH for a command to run.
internal sealed class CodexProcess : ICodexRpc, IDisposable
{
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    private readonly Process _child;
    private readonly Stream _stdout;
    private readonly byte[] _buffer = new byte[8192];
    private int _pos, _end, _request;
    private const int InsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] nint[]? names,
        ref uint chars, [Out] char[]? buffer);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string name, ref uint length, [Out] char[]? path);

    internal static string? InstalledCli()
    {
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(Family, ref count, null, ref length, null) != InsufficientBuffer ||
            count is 0 or > 128 || length is 0 or > 65536) return null;
        var names = new char[length];
        if (GetPackagesByPackageFamily(Family, ref count, new nint[count], ref length, names) != 0) return null;
        foreach (var name in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(n => n.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) &&
                n.EndsWith("__2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => Version.TryParse(n.Split('_')[1], out var v) ? v : null))
        {
            uint size = 0;
            if (GetPackagePathByFullName(name, ref size, null) != InsufficientBuffer || size is 0 or > 32768) continue;
            var chars = new char[size];
            if (GetPackagePathByFullName(name, ref size, chars) != 0) continue;
            string path = Path.Combine(new string(chars).TrimEnd('\0'), "app", "resources", "codex.exe");
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        return null;
    }

    internal CodexProcess(string home)
    {
        string cli = InstalledCli() ?? throw new FileNotFoundException("The installed Codex app is unavailable.");
        var info = new ProcessStartInfo(cli)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(cli)!,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), ArgumentList = { "app-server", "--stdio" }
        };
        info.Environment["CODEX_HOME"] = home;
        _child = Process.Start(info) ?? throw new Win32Exception();
        _stdout = _child.StandardOutput.BaseStream;
        _ = _child.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }

    // No command-line arguments, log files or clipboard entries contain the reply.
    public async Task<JsonElement> Request(string method, object parameters, CancellationToken stop)
    {
        using var interrupt = stop.Register(StopChild);
        int id = ++_request;
        await Write(new { id, method, @params = parameters }, stop).ConfigureAwait(false);
        for (int i = 0; i < 128; i++)
        {
            using var doc = await Read(stop).ConfigureAwait(false);
            var response = doc.RootElement;
            if (!response.TryGetProperty("id", out var request)) continue; // Notification.
            if (response.TryGetProperty("method", out _) || !request.TryGetInt32(out int replyId) ||
                replyId != id || !response.TryGetProperty("result", out var result) ||
                response.TryGetProperty("error", out _)) throw new InvalidDataException();
            if (method == "initialize") await Write(new { method = "initialized" }, stop).ConfigureAwait(false);
            return result.Clone();
        }
        throw new InvalidDataException();
    }

    private async Task Write(object value, CancellationToken stop)
    {
        string json = JsonSerializer.Serialize(value);
        await _child.StandardInput.WriteLineAsync(json.AsMemory(), stop).ConfigureAwait(false);
        await _child.StandardInput.FlushAsync(stop).ConfigureAwait(false);
    }

    private async Task<JsonDocument> Read(CancellationToken stop)
    {
        using var line = new MemoryStream();
        while (line.Length < 4 * 1024 * 1024)
        {
            if (_pos == _end)
            {
                _end = await _stdout.ReadAsync(_buffer, stop).ConfigureAwait(false);
                if (_end == 0) throw new EndOfStreamException();
                _pos = 0;
            }
            int newline = Array.IndexOf(_buffer, (byte)'\n', _pos, _end - _pos);
            int next = newline < 0 ? _end : newline;
            line.Write(_buffer, _pos, next - _pos);
            _pos = next;
            if (newline < 0) continue;
            _pos++;
            line.Position = 0;
            return JsonDocument.Parse(line);
        }
        throw new InvalidDataException();
    }

    private void StopChild()
    {
        try { if (!_child.HasExited) _child.Kill(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
    }

    public void Dispose()
    {
        try
        {
            try { _child.StandardInput.Close(); }
            catch (IOException) { }
            if (!_child.WaitForExit(1500)) StopChild();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { }
        finally { _child.Dispose(); }
    }
}
