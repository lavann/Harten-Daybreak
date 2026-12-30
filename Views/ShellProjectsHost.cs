using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private readonly ShellProjects _projects = new();
    internal string? ShellProjectName => ShellAgentProfile.PulsePrivate ? null : _projects.Current?.Name;
    internal string? ShellProfileName => ShellAgentProfile.PulsePrivate ? null : _projects.Active?.Name;
    internal int ShellMeterSeconds => _projects.Active?.MeterSeconds ?? 1;
    internal int ShellPulseSeconds => _projects.Active?.PulseSeconds ?? 5;
    internal bool ShellWeatherPaused => _projects.Active?.PauseWeather == true;

    private void RefreshProjectAgents()
    {
        if(Tool("projects") is ShellProjectsWindow projects) projects.RefreshAgents();
    }

    private Window CreateProjectsWindow()
    {
        _projects.Changed=()=>
        {
            if (_activityTimer!=null) _activityTimer.Interval=TimeSpan.FromSeconds(ShellPulseSeconds);
            RefreshOrganiser();
            _meterSchedule.Reset();
        };
        DesktopSession[] Sessions()
        {
            _shellSessions??=new SessionLibrary(Profile.Folder,true);
            if(_shellSessions.Error!=null) throw new InvalidDataException();
            return _shellSessions.Book.Named;
        }
        string? ActiveFolder()
        {
            if(Tool("files") is not FilesWindow { SessionBusy:false } browser ||
                browser.CaptureSession() is not {} state) return null;
            var page=state.Tabs[state.ActiveTab];
            return (page.RightActive ? page.Right : page.Left)?.Folder;
        }
        string Summary(Guid? id)
        {
            if(id==null) return "Use Edit project to link a saved shell session.";
            var linked=_shellSessions?.Book.Named.FirstOrDefault(s=>s.Id==id);
            if(linked?.Shell==null) return "Linked session · review its details before restoring.";
            int count=linked.Shell.Windows.Count(w=>w.External ? RunningApps().Contains(w.Key) : Tool(w.Key)!=null);
            return $"{linked.Name}   ·   {count} of {linked.Shell.Count} windows open   ·   {linked.Tabs?.Tabs.Length??0} saved tabs";
        }
        async Task<string> Restore(Guid id)
        {
            if(_closing || ShellAgentProfile.PulsePrivate ||
                Sessions().FirstOrDefault(s=>s.Id==id)?.Shell is not {} state) return "Session unavailable.";
            return await RestoreShellSessionAsync(state);
        }
        return new ShellProjectsWindow(_projects,new ShellProjectTools(()=>ShellAgentProfile.PulsePrivate,
            ()=>ShellPulseSnapshot,()=>ShellAttentionSnapshot,OpenTool,OpenDesktopItem,ActiveFolder,Sessions,Restore,Summary));
    }

    internal async Task ExerciseProjectsAsync()
    {
        if(!_trial || !ShellTrial.Hosted || _projects.Items.Count!=0 || ShellAgentProfile.PulsePrivate)
            throw new InvalidOperationException("Expected an unused trial workspace.");
        OpenTool("projects");
        if(Tool("projects") is not ShellProjectsWindow view) throw new InvalidOperationException("Missing Project Centre.");
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            Press(view.New);
            view.DraftName.Text="Design studio";
            view.DraftNote.Text="Review the icons.";
            view.DraftReminders.Text="Check typography";
            Press(view.Confirm);
            for(int i=0;i<40 && _projects.Current==null;i++) await Task.Delay(50);
            if(ShellProjectName!="Design studio" || view.Note.Text!="Review the icons." || view.Reminders.Children.Count!=1)
                throw new InvalidOperationException("Project journal did not update.");
            var sample=_projects.Current!;
            var profile=WorkProfile.Defaults.Single(p=>p.Name=="Gaming");
            _projects.Select(ShellProject.New("Gallery") with { ProfileId=profile.Id });
            if(ShellProfileName!="Gaming" || ShellPulseSeconds!=30 || ShellMeterSeconds!=10 || !ShellWeatherPaused)
                throw new InvalidOperationException("Project work profile did not apply.");
            _projects.Remove();
            if(_projects.Current?.Id!=sample.Id || ShellProfileName!=null || ShellMeterSeconds!=1 || ShellWeatherPaused)
                throw new InvalidOperationException("The previous workspace was not restored.");
        }
        finally
        {
            while(_projects.Current!=null) _projects.Remove();
            view.Close();
        }
    }
}
