using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

// No real provider, session or command is involved. The two child processes
// exercise the released WinExe's redirected streams with a random fixture
// identity. Only the isolated queue below can supply a synthetic response.
internal static class DecisionExercise
{
    private static IEnumerable<T> All<T>(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var item=VisualTreeHelper.GetChild(root,i);
            if (item is T hit) yield return hit;
            foreach (var child in All<T>(item)) yield return child;
        }
    }

    internal static async Task Run(ShellHome? shell)
    {
        bool Here()=>ShellTrial.Hosted && TrialDesktop.ConsoleAvailable() &&
            (shell==null ? TrialDesktop.Explorer()!=0 : shell.ReplacementActive);
        if (!Here()) throw new InvalidOperationException("Hosted UI required.");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(36));
        var id=Guid.NewGuid().ToString("D");
        var queue=new DecisionQueue(()=>{});
        using var server=new DecisionPipe(queue.Offer);
        if(!server.Running) throw new InvalidOperationException("No fixture listener.");
        var owner=new AttentionDetails(null,false,shell:shell!=null);
        try
        {
            if (shell!=null) owner.ShowInTaskbar=false;
            owner.Show();
            owner.Activate();
            foreach(string provider in new[]{"codex","claude"})
            {
                var key=provider=="codex"?id:"claude:"+id;
                string json=JsonSerializer.Serialize(new { hook_event_name="PermissionRequest",session_id=id,
                    permission_mode="default",cwd=@"C:\Studio",tool_name="Bash",
                    tool_input=new {command="echo Daybreak-fixture"} });
                var prompt=HookProtocol.Parse(provider,json)??throw new InvalidOperationException("Invalid hook fixture.");
                var pulse=new PulseSnapshot([new(key,"Studio","Active","Working",DateTimeOffset.UtcNow)],DateTimeOffset.UtcNow,null);
                var inbox=new AttentionSnapshot([],pulse.Checked,null,false,0);
                queue.Configure(new Profile{PulseThreads=[key]},pulse,true,true);
                if(!Here()) throw new InvalidOperationException("Guest desktop lost.");
                var pending=Client(provider,json,limit.Token);
                while (queue.Count==0 && !pending.IsCompleted) await Task.Delay(40,limit.Token);
                var state=queue.Include(inbox);
                if (state.Items is not [var ticket] || ticket.PermissionId is not { } token ||
                    queue.Inspect(token)!=prompt || ticket.Agent.Id!=key)
                    throw new InvalidOperationException("No verified live request from "+provider+".");
                owner.Update(state);
                owner.UpdateLayout();
                Exception? failure=null;
                bool handled=false;
                string expected=provider=="codex" ? "deny" : "allow";
                owner.ReviewPermission=item=>
                {
                    if (item!=ticket || queue.Inspect(token)!=prompt || !Here()) return;
                    var review=new PermissionReview(owner,prompt,"Studio",()=>queue.Seconds(token),decision=>
                    {
                        if (!Here() || queue.Inspect(token)!=prompt || decision!=expected) return false;
                        return handled=queue.Respond(token,decision);
                    });
                    review.ContentRendered+=async (_,_)=>{
                        try
                        {
                            for(int i=0;i<40 && !review.IsActive;i++)
                            {
                                review.Activate();
                                await Task.Delay(45,limit.Token);
                            }
                            var details=All<ScrollViewer>(review).First();
                            details.ScrollToEnd();
                            await Task.Delay(130,limit.Token);
                            void Click(string label)
                            {
                                if (!Here() || !review.IsActive || queue.Inspect(token)!=prompt)
                                    throw new InvalidOperationException("Unexpected permission target.");
                                All<Button>(review).Single(b=>b.IsEnabled && b.IsVisible && Equals(b.Content,label))
                                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            if(expected=="allow")
                            {
                                Click("Allow once");
                                if (pending.IsCompleted || handled) throw new InvalidOperationException("First click approved a request.");
                                await Task.Delay(120,limit.Token);
                                Click("Confirm allow once");
                            }
                            else Click("Deny");
                        }
                        catch(Exception e){failure=e;}
                        finally { if(review.IsVisible) review.Close(); }
                    };
                    review.ShowDialog();
                };
                owner.Activate();
                All<Button>(owner).Single(b=>b.IsVisible && Equals(b.Content,"Review permission"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(failure!=null || !handled || await pending!=HookProtocol.Response(provider,expected) || queue.Count!=0)
                    throw new InvalidOperationException("Permission fixture failed for "+provider+" "+failure?.GetType().Name+".");
                owner.Update(inbox);
                queue.Clear();
                if (await Client(provider,json,limit.Token)!="") throw new InvalidOperationException("Unselected hook sent a decision.");
            }
        }
        finally {queue.Clear();owner.Close();}
    }

    private static async Task<string> Client(string provider,string input,CancellationToken token)
    {
        var exe=Environment.ProcessPath??throw new InvalidOperationException();
        var handler=new DecisionHookSettings(provider,exe).Handler;
        var start=new ProcessStartInfo
        {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false), StandardOutputEncoding=new UTF8Encoding(false),
            WorkingDirectory=Path.GetDirectoryName(exe)!,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        if(provider=="codex")
        {
            start.FileName=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
            foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",
                "[Console]::In.ReadLine() | "+handler.GetProperty("command").GetString()}) start.ArgumentList.Add(arg);
        }
        else
        {
            start.FileName=handler.GetProperty("command").GetString()!;
            foreach(var arg in handler.GetProperty("args").EnumerateArray()) start.ArgumentList.Add(arg.GetString()!);
        }
        using var child=Process.Start(start)??throw new InvalidOperationException();
        var output=child.StandardOutput.ReadToEndAsync(token);
        var errors=child.StandardError.ReadToEndAsync(token);
        await child.StandardInput.WriteLineAsync(input);
        child.StandardInput.Close();
        await child.WaitForExitAsync(token);
        if (child.ExitCode!=0 || (await errors).Length!=0) throw new InvalidOperationException("Hook process failed.");
        return (await output).Trim();
    }
}
