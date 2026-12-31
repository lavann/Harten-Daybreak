using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal static class CodexQuotaChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var now = new DateTimeOffset(2026,9,17,12,0,0,TimeSpan.Zero);
        var reset = now.AddHours(2).ToUnixTimeSeconds();
        string Event(double primary=91, string id="codex", int age=0) => JsonSerializer.Serialize(new
        {
            timestamp = now.AddMinutes(-age),
            type = "event_msg",
            payload = new { type="token_count", rate_limits=new
            {
                limit_id=id,
                primary=new {used_percent=primary,window_minutes=10080,resets_at=reset},
                secondary=new {used_percent=60,window_minutes=300,resets_at=reset+3600}
            }}
        });
        CodexQuota? Parse(string text) => CodexQuota.Parse(Encoding.UTF8.GetBytes(text),now);
        var sample = Parse(Event())!;
        expect(sample.Active(now).First() is { Remaining:9, Period:"Weekly" } &&
            sample.Active(now).Last() is { Remaining:40, Minutes:300 }, "quota shows remaining limits with actual window lengths");
        expect(sample.Active(now.AddHours(2)).Single().Remaining==40 &&
            !sample.Active(now.AddHours(3)).Any(), "expired quota does not invent a fresh allowance");
        expect(Parse(Event(100))!.Active(now).First().Remaining==0 &&
            Parse(Event(0))!.Active(now).Last().Remaining==100,"full and empty quota extremes");
        expect(Parse(Event(102))!.Primary==null && Parse(Event(-5))!.Primary==null &&
            Parse(Event(id:"other"))==null && Parse(Event(age:-10))==null &&
            Parse(Event().Replace("event_msg","user_message"))==null &&
            Parse(Event()[..^7])==null,"ignore corrupt, future, non-Codex and message payloads");
        var home=Path.Combine(folder,"quota");
        expect(CodexQuota.Read(home,now)==null,"missing sessions do not require login");
        var dir=Directory.CreateDirectory(Path.Combine(home,"sessions","2026","09","17")).FullName;
        string a=Path.Join(dir,"rollout-one.jsonl"), b=Path.Join(dir,"rollout-two.jsonl");
        File.WriteAllText(a,new string('x',350000)+"\n"+Event(15,age:15)+"\n"+Event()+"\n"+Event()[..^8]);
        File.WriteAllText(b,Event(20,age:5)+"\n"+Event(id:"other"));
        expect(CodexQuota.Read(home,now)==sample,"pick the most recent quota from complete reports under a partial write");
        File.WriteAllText(a,Event()+"\n"+new string('x',300000));
        expect(CodexQuota.Read(home,now)?.Primary?.Remaining==80,"do not scan beyond the bounded tail");
        var saved=Path.Join(folder,"quota-profile");
        expect(!Profile.Load(saved).ShowCodexQuota,"quota is opt-in");
        new Profile {ShowCodexQuota=true}.Save(saved);
        expect(Profile.Load(saved).ShowCodexQuota,"remember quota on restart");
        File.Delete(Path.Join(saved,"state.json"));
        Directory.Delete(saved);
        File.Delete(a);
        File.Delete(b);
        Directory.Delete(dir);
        Directory.Delete(Path.Join(home,"sessions","2026","09"));
        Directory.Delete(Path.Join(home,"sessions","2026"));
        Directory.Delete(Path.Join(home,"sessions"));
        Directory.Delete(home);
    }
}
