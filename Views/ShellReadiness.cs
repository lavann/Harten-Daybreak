using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private static IEnumerable<T> VisibleControls<T>(DependencyObject root) where T:FrameworkElement
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T item && item.IsVisible)yield return item;
            foreach(var nested in VisibleControls<T>(child))yield return nested;
        }
    }

    internal async Task ExerciseReadinessAsync()
    {
        if (!_trial || !ShellTrial.Hosted || !CanUseShellShortcuts) throw new InvalidOperationException();
        var fixture=Directory.CreateTempSubdirectory("DaybreakShell-");
        string file=Path.Combine(fixture.FullName,"Studio notes.txt");
        File.WriteAllText(file,"A river sketch for the exhibition");
        try
        {
            ShowStart();
            await Task.Delay(100);
            if (_start?.IsOpen!=true || !ShellQuery.IsVisible || string.IsNullOrEmpty(AutomationProperties.GetName(ShellQuery)))
                throw new InvalidOperationException("Start search unavailable.");
            MenuRows.Exercise();
            StartChoices.Exercise();
            ShellQuery.Text="reminders";
            if (MenuRows.Items.FirstOrDefault()?.Key != "reminders")
                throw new InvalidOperationException("Tool search failed.");
            ShellQuery.Clear();
            if (!_menuTools.All(b=>!string.IsNullOrWhiteSpace(b.Name)) ||
                !ReturnButton.IsVisible || !ReturnButton.Focusable || !DockFrame.Focusable || !StartButton.IsEnabled ||
                !DockFrame.Ordered.Contains(StartButton))
                throw new InvalidOperationException("Missing accessible controls.");
            CloseStart();

            OpenTool("notes");
            if (Tool("notes") is not { } notes) throw new InvalidOperationException();
            notes.UpdateLayout();
            var text=VisibleControls<TextBox>(notes).Single();
            text.Text="Illustrate the cover";
            notes.Close();
            OpenTool("reminders");
            var tasks=Tool("reminders")!;
            tasks.UpdateLayout();
            VisibleControls<TextBox>(tasks).Single().Text="Confirm paper";
            VisibleControls<Button>(tasks).Single(b=>Equals(b.Content,"Add")).RaiseEvent(new(Button.ClickEvent));
            tasks.Close();
            if (_dashboard.NoteText.Text!="Illustrate the cover" || _dashboard.ReminderCount.Text!="1")
                throw new InvalidOperationException("Desktop did not update.");
            foreach (string key in new[]{"calendar","settings","weather"})
            {
                OpenTool(key);
                if (Tool(key) is not {IsVisible:true} panel)throw new InvalidOperationException(key);
                panel.Close();
            }
            if (_forecastJob!=null||_organiser.Weather)throw new InvalidOperationException("Unexpected weather request.");

            await ExerciseNameSearchAsync();
            OpenTool("search");
            if (Tool("search") is not ShellSearch search)throw new InvalidOperationException();
            var scope=new SearchFolders { Roots=[fixture.FullName],ContentRoots=[fixture.FullName] };
            search.ApplyFolders(scope);
            search.TextOnly.IsChecked=true;
            search.Find("exhibition");
            for(int i=0;i<85 && search.Results.Items.Count!=1;i++)await Task.Delay(70);
            if (search.Results.SelectedItem is not FileHit { InContents:true } hit || hit.File.FullPath!=file)
                throw new InvalidOperationException("Content search failed.");
            search.Close();
            if (!ReturnButton.IsVisible || _usable.Count==0 || _usable.Any(s=>!s.Area.Valid))
                throw new InvalidOperationException("Recovery controls unavailable.");
        }
        finally
        {
            _searchScope=new();
            _organiser=new Profile{CommandCentre=true};
            RefreshOrganiser();
            File.Delete(file);
            fixture.Delete();
        }
    }

    internal async Task ExerciseEnduranceAsync(TrialApps apps)
    {
        if (!_trial || !ShellTrial.Hosted || !CanUseShellShortcuts || apps.ProcessId("notepad")<=0)
            throw new InvalidOperationException("Expected a supervised VM.");
        int id=apps.ProcessId("notepad");
        string[] keys=["calc","monitor","calendar","notes","reminders","settings"];
        int displays=_usable.Count;
        for(int i=0;i<36;i++)
        {
            string key=keys[i%keys.Length];
            OpenTool(key);
            await Task.Delay(250);
            if (Tool(key) is not {IsVisible:true} window)throw new InvalidOperationException("Missing tool.");
            window.WindowState=WindowState.Minimized;
            await Task.Delay(100);
            OpenTool(key);
            if (!window.IsVisible || window!=Tool(key))throw new InvalidOperationException("Failed to reuse tool.");
            window.Close();
            if (i%6==0) { ToggleAgentSidebar(); ToggleAgentSidebar(); }
            if (i%3==0) { ShowStart(); await Task.Delay(60); CloseStart(); }
            if (_closing || !CanUseShellShortcuts || !ReturnButton.IsVisible || apps.ProcessId("notepad")!=id ||
                apps.Count!=1 || _usable.Count!=displays || Tool(key)!=null)
                throw new InvalidOperationException("Trial lifetime changed.");
            await Task.Delay(3300);
        }
    }
}
