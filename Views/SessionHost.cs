using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace Daybreak;

public partial class App
{
    private SessionLibrary? _sessionLibrary;
    private SessionsWindow? _sessionWindow;
    private readonly CancellationTokenSource _sessionLife = new();
    private readonly SemaphoreSlim _sessionGate = new(1,1);
    private AppSession? _lastApps;
    private bool _sessionPending, _restoring, _sessionStopping;
    private long _nextSave, _checkTabs;

    private bool SessionAllowed => !_terminating && !_sessionStopping && Desktop && _profile.CommandCentre &&
        !_profile.PrivateWindows;

    private void SyncWorkspaceLibrary()
    {
        var linked=_sessionLibrary?.Book.Linked(_activity.Id);
        ApplySessionLibrary(_profile.CommandCentre && !_profile.PrivateWindows &&
            linked?.Personalise==true ? linked.WorkspaceId : null);
    }

    private async void StartSessions(bool signingIn,bool recovered)
    {
        _sessionLibrary=new SessionLibrary(Profile.Folder,false);
        SessionEnding+=(_,_)=>StopSessionCapture();
        _nextSave=Environment.TickCount64+30000;
        if (_sessionLibrary.Error!=null)
        {
            _notices.Post("sessions-error","Sessions",_sessionLibrary.Error,"sessions");
            return;
        }
        var book=_sessionLibrary.Book;
        if (book.Mode=="Off" || !signingIn || !SessionAllowed) return;
        _sessionPending=true;
        try
        {
            var startup=SessionStartup.Local();
            if (!startup.Registered || startup.Disabled) { _sessionPending=false; return; }
            // Allow Explorer and other startup apps to publish their windows
            // before deciding which launch targets are missing.
            await Task.Delay(TimeSpan.FromSeconds(7),_sessionLife.Token);
            if (!_sessionPending || !SessionAllowed || _sessionLibrary.Book!=book) return;
            string plan=book.SignInPlan(signingIn,SessionAllowed,startup.Registered,startup.Disabled,
                recovered || _dialogOpen || _sessionWindow!=null || _start?.Busy==true);
            if (plan=="Off" || book.Latest==null) { _sessionPending=false; return; }
            _sessionLibrary.Save(book.Checkpoint());
            if (plan=="Review")
            {
                ShowSessions();
                _sessionWindow?.Report(recovered ? "After recovery, review your windows before restoring." :
                    "Review your last session. Close to continue without restoring.");
                return;
            }
            string status=await RestoreSession(book.Latest,true,true);
            if (!_terminating) _notices.Post("session-restore","Session recovery",status,"sessions");
            _sessionPending=false;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (SessionLibrary.Expected(ex))
        {
            _notices.Post("session-restore","Review your session",
                "Automatic restore stopped. Review the saved session before retrying.","sessions");
        }
        finally
        {
            _nextSave=Environment.TickCount64+60000;
            if (_sessionWindow==null) _sessionPending=false;
        }
    }

    // Sign-out can close apps in any order. Keep the last stable set of
    // windows. Only update tabs still open and ready on this same desktop.
    private void StopSessionCapture()
    {
        bool canSave=SessionAllowed && !_restoring && !_sessionPending;
        _sessionStopping=true;
        _sessionLife.Cancel();
        if (!canSave || _sessionLibrary is not {Error:null} library || library.Book.Mode=="Off" ||
            library.Book.Latest is not { } last || _files is not {IsVisible:true,SessionBusy:false} files ||
            !_sessionGate.Wait(0)) return;
        try
        {
            var tabs=files.CaptureSession();
            if (tabs==null || DesktopSession.SameTabs(last.Files,tabs) ||
                WorkspaceWindows.CurrentDesktop(new WindowInteropHelper(files).Handle)!=last.Desktop) return;
            library.Save(library.Book.Remember(last with {Id=Guid.NewGuid(),Saved=DateTimeOffset.UtcNow,Files=tabs}));
        }
        catch(Exception ex) when (SessionLibrary.Expected(ex)) { /* Keep the last completed checkpoint. */ }
        finally { _sessionGate.Release(); }
    }

    private void ShowSessions(bool options=false)
    {
        if (_sessionLibrary==null || _terminating) return;
        if (_profile.PrivateWindows)
        {
            MessageBox.Show("Session details are hidden. Turn off Private display and numbered windows to review sessions.",
                "Sessions");
            return;
        }
        if (_sessionWindow==null)
        {
            var window=new SessionsWindow(_sessionLibrary,CaptureChoice,
                (entry,reopen)=>RestoreSession(entry,reopen,false),ConfigureSignIn,SyncWorkspaceLibrary);
            _sessionWindow=window;
            window.Closed+=(_,_)=>{_sessionWindow=null;_sessionPending=false;};
            window.Show();
        }
        _sessionWindow?.BringForward(options);
    }

    private async Task<DesktopSession?> CaptureChoice(bool _)
    {
        if (!SessionAllowed) throw new InvalidOperationException("Enable Command Centre and leave private display to capture a session.");
        await _sessionGate.WaitAsync(_sessionLife.Token);
        try { return await CaptureDesktop(); }
        finally { _sessionGate.Release(); }
    }

    private async Task<DesktopSession?> CaptureDesktop()
    {
        if (!SessionAllowed || _restoring || _files?.SessionBusy==true) return null;
        var desktop=WorkspaceWindows.CurrentDesktop(WorkspaceWindows.Foreground);
        var apps=await AppSessionWindows.CaptureAsync(_sessionLife.Token,_lastApps);
        if (!SessionAllowed || _files?.SessionBusy==true || !apps.Valid) return null;
        var now=WorkspaceWindows.CurrentDesktop(WorkspaceWindows.Foreground);
        if (desktop!=Guid.Empty && now!=Guid.Empty && desktop!=now) return null;
        if (desktop==Guid.Empty) desktop=now;
        FilesSession? tabs=null;
        FilesFrame? frame=null;
        if (_files is { IsVisible:true } files)
        {
            nint handle=new WindowInteropHelper(files).Handle;
            var here=WorkspaceWindows.CurrentDesktop(handle);
            if (here!=Guid.Empty && (desktop==Guid.Empty || desktop==here))
            {
                tabs=files.CaptureSession();
                desktop=here;
                if (tabs!=null && WindowPlacement.Inspect(handle,()=>_files==files) is { } pose)
                {
                    var screen=SnapLayout.Current(pose.Bounds,WorkspaceWindows.Screens());
                    frame=new(screen.Device,screen.Area,pose.Bounds,pose.State);
                }
            }
        }
        if (tabs==null && apps.Count==0) return null;
        return new DesktopSession(Guid.NewGuid(),"Last session",DateTimeOffset.UtcNow,apps,tabs,null)
        { Frame=frame, Desktop=desktop, WorkspaceId=_activity.Id };
    }

    private async Task<string> ConfigureSignIn(string mode)
    {
        if (_sessionLibrary==null || _terminating) throw new InvalidOperationException("Sessions unavailable.");
        if (mode!="Off" && !SessionAllowed) throw new InvalidOperationException("Use Command Centre outside private display to enable sign-in.");
        await _sessionGate.WaitAsync(_sessionLife.Token);
        try
        {
            var book=_sessionLibrary.Book with { Mode=mode };
            if (mode!="Off" && await CaptureDesktop() is { } current)
            {
                book=book.Remember(current);
                _lastApps=current.Apps;
            }
            if (_terminating || (mode!="Off" && !SessionAllowed)) throw new OperationCanceledException();
            SessionStartup.Local().Configure(_sessionLibrary,book);
            _sessionPending=false;
            _nextSave=Environment.TickCount64+30000;
            if (mode=="Off") { _lastApps=null; return "Manual only. Daybreak’s sign-in entry has been removed."; }
            return (mode=="Review" ? "Review enabled." : "Automatic restore enabled.") +
                (book.Latest==null ? " Waiting for an eligible window." : " Saved this desktop for your next sign-in.");
        }
        finally { _sessionGate.Release(); }
    }

    private async void CheckSession()
    {
        if (!SessionAllowed || _sessionPending || _sessionLibrary is not {Error:null} library ||
            library.Book.Mode=="Off" || _restoring || _sessionWindow?.Editing==true ||
            _start?.Busy==true || _files?.SessionBusy==true || _dialogOpen || _move!=null || _resize!=null) return;
        long now=Environment.TickCount64;
        if (now<_nextSave)
        {
            if (now<_checkTabs || _files==null || _lastApps==null) return;
            _checkTabs=now+5000;
            if (DesktopSession.SameTabs(library.Book.Latest?.Files,_files.CaptureSession())) return;
        }
        if (!_sessionGate.Wait(0)) return;
        _nextSave=now+30000;
        try
        {
            var previous=_lastApps;
            var current=await CaptureDesktop();
            if (!SessionAllowed || _restoring || _sessionPending || _sessionWindow?.Editing==true) return;
            var book=library.Book;
            var failed=previous==null ? [] : AppSessionWindows.UnexpectedExits(previous);
            if (failed.Length>0)
            {
                book=book.KeepInterrupted();
                _notices.Post("session-exit","App exited with an error code",
                    "Review your previous session if you need to reopen the app.","sessions");
            }
            _lastApps=current?.Apps;
            var next=current==null ? book : book.Remember(current);
            if (ReferenceEquals(next,library.Book)) return;
            library.Save(next);
            _sessionWindow?.Reload();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (SessionLibrary.Expected(ex))
        {
            _nextSave=Environment.TickCount64+120000;
            _notices.Post("session-save","Sessions","Couldn’t update the saved session. Previous copies are unchanged.","sessions");
        }
        finally { _sessionGate.Release(); }
    }

    private async Task<string> RestoreSession(DesktopSession data,bool reopen,bool automatic)
    {
        if (!data.Valid(false) || !SessionAllowed || _restoring || _start?.Busy==true)
            throw new InvalidOperationException("Wait for the desktop to be ready and leave private display.");
        var token=_sessionLife.Token;
        await _sessionGate.WaitAsync(token);
        try
        {
            _restoring=true;
            if (!SessionAllowed) throw new OperationCanceledException();
            var result=await AppSessionWindows.RestoreAsync(data.Apps!,reopen,token,automatic);
            token.ThrowIfCancellationRequested();
            string tabs=data.Files!=null && SessionAllowed ? await RestoreFiles(data.Files,data.Frame) : "";
            if (data.WorkspaceId!=null && SessionAllowed)
            {
                var project=WorkspaceStore.Load(Profile.Folder).Items.FirstOrDefault(w=>w.Id==data.WorkspaceId);
                if (project!=null) _activity.FromSession(project);
            }
            _sessionPending=false;
            _lastApps=data.Apps;
            return string.Join("   ·   ",new[] {data.Apps!.Count>0 ? result.Summary : "",tabs}.Where(s=>s!=""));
        }
        finally
        {
            _nextSave=Environment.TickCount64+45000;
            _restoring=false;
            _sessionGate.Release();
        }
    }

    private async void RestoreWorkspaceTabs(string id)
    {
        if (!SessionAllowed || _sessionLibrary?.Book.Linked(id) is not {Files:{ } files} linked || _restoring) return;
        try
        {
            string message=await RestoreFiles(files,linked.Frame);
            _notices.Post("workspace-files","Workspace tabs",message,"daybreak-files");
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex))
        { _notices.Post("workspace-files","Workspace tabs","Check the linked session and available drives.","sessions"); }
    }

    private async Task<string> RestoreFiles(FilesSession tabs,FilesFrame? frame)
    {
        if (_files?.SessionBusy==true) return "Files is busy. Retry after the current operation.";
        bool existing=_files!=null;
        if (_files==null) OpenFilesWindow(new FilesWindow(false,tabs.StartFolder) { SessionStart=true, ShowActivated=false });
        var files=_files!;
        nint handle=new WindowInteropHelper(files).Handle;
        if (existing && WorkspaceWindows.CurrentDesktop(handle)==Guid.Empty)
            return "Files is on another desktop. Switch desktops and retry.";
        string message=await files.RestoreSessionAsync(tabs);
        if (frame!=null && _files==files && !files.SessionBusy && message.StartsWith("Files · ",StringComparison.Ordinal))
        {
            var screens=WorkspaceWindows.Screens();
            var screen=screens.FirstOrDefault(s=>s.Device==frame.Device) ?? screens.First(s=>s.Primary);
            var target=SnapLayout.Move(frame.Bounds,frame.Area,screen.Area);
            if (!await WindowPlacement.ApplyAsync(handle,()=>_files==files && !files.SessionBusy,target,frame.State))
                message+=" · Check Files placement";
        }
        return message;
    }
}

internal sealed partial class ShellHome
{
    private SessionLibrary? _shellSessions;
    private SessionsWindow SessionToolWindow()
    {
        _shellSessions??=new SessionLibrary(Profile.Folder,true);
        return new SessionsWindow(_shellSessions,look =>
        {
            var session=CaptureShellSession(look);
            return Task.FromResult(session==null ? null :
                new DesktopSession(Guid.NewGuid(),"Shell session",DateTimeOffset.UtcNow,null,null,session));
        },(session,_)=>RestoreShellSessionAsync(session.Shell!)) { Trial=_trial };
    }
}
