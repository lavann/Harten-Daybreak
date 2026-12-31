using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal sealed record QuotaWindow(int Minutes, double Remaining, DateTimeOffset Reset)
{
    internal string Period => Minutes switch
    {
        10080 => "Weekly", 1440 => "Daily", _ when Minutes%60==0 => $"{Minutes/60} hours", _ => $"{Minutes} minutes"
    };

    internal string Description => $"{Period} · {Remaining:0.#}% left\nResets {Reset.LocalDateTime:ddd d MMM, HH:mm}";
}

internal sealed record CodexQuota(DateTimeOffset Reported, QuotaWindow? Primary, QuotaWindow? Secondary)
{
    internal IEnumerable<QuotaWindow> Active(DateTimeOffset now) =>
        new[] { Primary, Secondary }.OfType<QuotaWindow>().Where(w => w.Reset > now).OrderBy(w => w.Remaining);

    // Only inspect token_count envelopes. Never retain conversation text or account details.
    internal static CodexQuota? Parse(ReadOnlyMemory<byte> line, DateTimeOffset now)
    {
        if (line.Length > 32768 || line.Span.IndexOf("\"rate_limits\""u8)<0 ||
            line.Span.IndexOf("\"token_count\""u8)<0) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.GetProperty("type").GetString() != "event_msg" ||
                !root.GetProperty("timestamp").TryGetDateTimeOffset(out var at) || at > now.AddMinutes(1)) return null;
            var payload = root.GetProperty("payload");
            if (payload.GetProperty("type").GetString() != "token_count" ||
                !payload.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object ||
                (limits.TryGetProperty("limit_id",out var id) && id.GetString() != "codex")) return null;
            QuotaWindow? Window(string key)
            {
                if (!limits.TryGetProperty(key,out var w) || w.ValueKind != JsonValueKind.Object ||
                    !w.TryGetProperty("window_minutes",out var period) || !period.TryGetInt32(out int minutes) || minutes <= 0 ||
                    !w.TryGetProperty("used_percent",out var percent) || !percent.TryGetDouble(out var used) ||
                    !double.IsFinite(used) || used is < 0 or > 100 ||
                    !w.TryGetProperty("resets_at",out var epoch) || !epoch.TryGetInt64(out long reset) ||
                    reset is < 1 or > 253402300799) return null;
                return new(minutes,100-used,DateTimeOffset.FromUnixTimeSeconds(reset));
            }
            var result = new CodexQuota(at,Window("primary"),Window("secondary"));
            return result.Primary == null && result.Secondary == null ? null : result;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    // A single bounded sample for all displays. Use dated directories rather
    // than crawling the archive or starting a Codex process on each tick.
    internal static CodexQuota? Read(string home, DateTimeOffset now)
    {
        var root = Path.Combine(home,"sessions");
        if (!Path.IsPathFullyQualified(home) || Path.GetPathRoot(home) is not {Length:3} drive ||
            new DriveInfo(drive).DriveType != DriveType.Fixed) return null;
        static bool Local(FileSystemInfo item) => item.Exists &&
            (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;
        if (!Local(new DirectoryInfo(home)) || !Local(new DirectoryInfo(root))) return null;
        var entries = new List<FileInfo>();
        for (int i=0;i<15;i++)
        {
            var day = now.UtcDateTime.Date.AddDays(1-i);
            var folder = new DirectoryInfo(Path.Combine(root,day.ToString("yyyy/MM/dd",System.Globalization.CultureInfo.InvariantCulture)));
            if (!Local(folder.Parent!.Parent!) || !Local(folder.Parent) || !Local(folder)) continue;
            foreach (var file in folder.EnumerateFiles("rollout-*.jsonl").Take(256))
                if (Local(file)) entries.Add(file);
        }
        CodexQuota? latest = null;
        const int bound=256*1024;
        var buffer=ArrayPool<byte>.Shared.Rent(bound);
        try
        {
            foreach (var file in entries.OrderByDescending(f=>f.LastWriteTimeUtc).Take(8))
            {
                if (latest != null && file.LastWriteTimeUtc < latest.Reported.UtcDateTime.AddSeconds(-2)) break;
                try
                {
                    using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    long length=stream.Length;
                    stream.Position=Math.Max(0,length-bound);
                    int end=(int)Math.Min(bound,length);
                    stream.ReadExactly(buffer,0,end);
                    while (end>0)
                    {
                        int start=buffer.AsSpan(0,end).LastIndexOf((byte)'\n')+1;
                        if (start==0 && length>bound) break;
                        if (Parse(buffer.AsMemory(start,end-start),now) is { } sample)
                        {
                            if (latest==null || sample.Reported>latest.Reported) latest=sample;
                            break;
                        }
                        end=start-1;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return latest;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
    }
}
