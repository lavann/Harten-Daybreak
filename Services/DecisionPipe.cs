using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// A request owns one connection until the provider disconnects, the user
// responds or the deadline expires. No command execution or replay channel.
internal sealed class DecisionPipe : IDisposable
{
    private const int MaxBytes=HookProtocol.MaxBytes;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly CancellationTokenSource _stop=new();
    private readonly Func<PermissionPrompt,CancellationToken,Task<string>> _offer;
    private readonly string _name;
    private readonly int _timeout;
    private volatile bool _running;
    internal bool Running=>_running;
    private static readonly int Session=SessionNumber();
    private static int SessionNumber() { using var self=Process.GetCurrentProcess(); return self.SessionId; }
    private static string DefaultName=>"Harten.Daybreak.Decisions.1."+Session;

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe,out int session);

    private static bool SameImage(PipeStream pipe,bool client)
    {
        int pid;
        if (client && (!GetNamedPipeClientSessionId(pipe.SafePipeHandle,out int session) || session!=Session)) return false;
        if (!(client ? GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) :
            GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid)) || pid<=0 || Session==0) return false;
        using var peer=Process.GetProcessById(pid);
        return Environment.ProcessPath is string path && peer.SessionId==Session && !peer.HasExited &&
            string.Equals(peer.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase);
    }

    internal DecisionPipe(Func<PermissionPrompt,CancellationToken,Task<string>> offer,
        string? testName=null,int timeout=60000)
    {
        _offer=offer;
        _name=testName??DefaultName;
        _timeout=timeout;
        _=Listen(_stop.Token);
    }

    private async Task Listen(CancellationToken stop)
    {
        bool first=true;
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe=null;
            try
            {
                var options=PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly;
                if (first) options|=PipeOptions.FirstPipeInstance;
                pipe=new NamedPipeServerStream(_name,PipeDirection.InOut,12,PipeTransmissionMode.Byte,options,4096,4096);
                first=false;
                _running=true;
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                _=Serve(pipe,stop);
                pipe=null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _running=false;
                if (first || stop.IsCancellationRequested) break;
                await Task.Delay(300).ConfigureAwait(false);
            }
            finally { pipe?.Dispose(); }
        }
        _running=false;
    }

    private async Task Serve(NamedPipeServerStream pipe,CancellationToken stop)
    {
        using (pipe)
        using (var life=CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            try
            {
                if (!SameImage(pipe,true)) return;
                life.CancelAfter(2000);
                byte[] header=new byte[5];
                await pipe.ReadExactlyAsync(header,life.Token).ConfigureAwait(false);
                int length=BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length is <=0 or >MaxBytes || header[4] is not (1 or 2)) return;
                byte[] data=new byte[length];
                await pipe.ReadExactlyAsync(data,life.Token).ConfigureAwait(false);
                string provider=header[4]==1 ? "codex":"claude";
                if (HookProtocol.Parse(provider,Utf8.GetString(data)) is not { } prompt) return;
                life.CancelAfter(_timeout);
                var disconnected=pipe.ReadAsync(new byte[1].AsMemory(),life.Token).AsTask();
                var response=_offer(prompt,life.Token);
                if (await Task.WhenAny(disconnected,response).ConfigureAwait(false)!=response ||
                    disconnected.IsCompleted || life.IsCancellationRequested) return;
                byte decision=(await response.ConfigureAwait(false)) switch { "allow"=>1,"deny"=>2,_=>(byte)0 };
                await pipe.WriteAsync(new byte[]{decision},life.Token).ConfigureAwait(false);
                await pipe.FlushAsync(life.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* Provider retains the decision. */ }
            finally { life.Cancel(); }
        }
    }

    // The WinExe receives redirected stdin/stdout from the provider. Return a
    // successful empty response whenever this app cannot decide. Never print
    // an exception, transcript, request or prompt to either stream.
    internal static async Task RunHook(string provider)
    {
        try
        {
            if (provider is not ("codex" or "claude") || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                return;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(66));
            using var input=Console.OpenStandardInput();
            var data=new byte[MaxBytes+1];
            int n=0;
            while(n<data.Length)
            {
                int take=await input.ReadAsync(data.AsMemory(n),timeout.Token).ConfigureAwait(false);
                if(take==0) break;
                n+=take;
            }
            if(n is <=0 or >MaxBytes) return;
            string decision=await Exchange(provider,Utf8.GetString(data,0,n).TrimStart('\uFEFF'),timeout.Token)
                .ConfigureAwait(false);
            string output=HookProtocol.Response(provider,decision);
            if (output.Length==0) return;
            using var stdout=Console.OpenStandardOutput();
            await stdout.WriteAsync(Utf8.GetBytes(output+Environment.NewLine),timeout.Token).ConfigureAwait(false);
            await stdout.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    internal static async Task<string> Exchange(string provider,string json,CancellationToken token,string? testName=null)
    {
        try
        {
            if (json.Length>MaxBytes || HookProtocol.Parse(provider,json)==null) return "";
            using var pipe=new NamedPipeClientStream(".",testName??DefaultName,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(350,token).ConfigureAwait(false);
            if (!SameImage(pipe,false)) return "";
            byte[] body=Utf8.GetBytes(json);
            if (body.Length>MaxBytes) return "";
            byte[] header=new byte[5];
            BinaryPrimitives.WriteInt32LittleEndian(header,body.Length);
            header[4]=provider=="codex" ? (byte)1:(byte)2;
            await pipe.WriteAsync(header,token).ConfigureAwait(false);
            await pipe.WriteAsync(body,token).ConfigureAwait(false);
            var answer=new byte[1];
            await pipe.ReadExactlyAsync(answer,token).ConfigureAwait(false);
            return answer[0] switch {1=>"allow",2=>"deny",_=>""};
        }
        catch(Exception ex) when (ex is not OutOfMemoryException) {return "";}
    }

    public void Dispose()
    {
        _running=false;
        _stop.Cancel();
        _stop.Dispose();
    }
}
