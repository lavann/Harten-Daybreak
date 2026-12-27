using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private ShellNotebook? _savedNotes;
    private Action? _updateNote, _updateReminders, _updateForecast;

    private Window ShellPanel(string name, double width,double height,out StackPanel body)
    {
        var area=SystemParameters.WorkArea;
        var main=body=new StackPanel{ Margin=new Thickness(22,17,22,20) };
        main.Children.Add(new TextBlock{Text=name,FontWeight=FontWeights.SemiBold,FontSize=24,Margin=new Thickness(0,0,0,12)});
        var window=new Window { Title=name+" · Daybreak Shell", Width=Math.Min(width,area.Width),Height=Math.Min(height,area.Height),
            MinWidth=Math.Min(345,area.Width), MinHeight=Math.Min(300,area.Height),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=new FontFamily("Segoe UI"),FontSize=14,
            UseLayoutRounding=true,Background=Theme.Surface,Foreground=Theme.Ink,
            Content=new ScrollViewer { Content=main,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=Theme.Surface } };
        window.PreviewKeyDown+=(_,e)=>{if (e.Key==Key.Escape && Keyboard.Modifiers==ModifierKeys.None){e.Handled=true;window.Close();}};
        return window;
    }

    private Border ShellCard(Panel parent,UIElement child)
    {
        var card=new Border { Background=Theme.Card,BorderBrush=Theme.Line,BorderThickness=new(1),
            CornerRadius=new(11),Padding=new(14,11,14,11),Margin=new(0,0,0,10),Child=child };
        parent.Children.Add(card);
        return card;
    }

    private static TextBlock Help(string text) => new() { Text=text,Foreground=Theme.Muted,FontSize=13,
        LineHeight=19,TextWrapping=TextWrapping.Wrap,Margin=new(0,3,0,9) };

    private Button ToolAction(string title,Action command,bool primary=false)
    {
        var button=new Button{ Content=title,Style=(Style)FindResource("Pill"),Foreground=primary?Theme.AccentInk:Theme.Ink,
            Background=primary?Theme.Accent:Theme.Soft,Margin=new(0,3,7,5),Padding=new(12,8,12,8) };
        button.Click+=(_,_)=>command();
        return button;
    }

    private static TextBox Field(string name,int limit,string text="")
    {
        var box=new TextBox { Text=text,MaxLength=limit,Background=Theme.Card,Foreground=Theme.Ink,CaretBrush=Theme.Ink,
            BorderBrush=Theme.Line,BorderThickness=new(1),SelectionBrush=Theme.Accent,Padding=new(10,8,10,8),
            Margin=new(0,2,0,8),VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(box,name);
        return box;
    }

    private Window OrganiserTool(string key)
    {
        if(key=="calendar")return CalendarTool();
        if(key=="weather")return WeatherTool();
        var window=ShellPanel(ToolName(key),530,514,out var root);
        if(ShellAgentProfile.PulsePrivate)
        {
            root.Children.Add(Help("Leave Private display to use the notebook."));
            return window;
        }
        var hint=Help("Kept for this shell session. Save to this PC stores both Notes and Reminders together.");
        AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
        if(key=="notes")
        {
            var edit=Field("Shell note",Profile.NoteLimit,_organiser.Note);
            edit.TextWrapping=TextWrapping.Wrap;
            edit.AcceptsReturn=true;
            edit.VerticalContentAlignment=VerticalAlignment.Top;
            edit.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            edit.Height=254;
            bool setting=false;
            _updateNote=()=>{ setting=true; edit.Text=_organiser.Note; setting=false; };
            edit.TextChanged+=(_,_)=>{
                if(setting || _closing || ShellAgentProfile.PulsePrivate)return;
                _organiser=_organiser with { Note=edit.Text, Edited=DateTimeOffset.Now };
                hint.Text="In memory · "+edit.Text.Length+" of "+Profile.NoteLimit+" characters";
                RefreshOrganiser();
            };
            root.Children.Add(edit);
            window.Loaded+=(_,_)=>edit.Focus();
            window.Closed+=(_,_)=>_updateNote=null;
        }
        else
        {
            var box=Field("New reminder",Profile.ItemLength);
            var list=new StackPanel();
            void Rebuild()
            {
                list.Children.Clear();
                if (_organiser.Tasks.Count==0) list.Children.Add(Help("All clear. Add a reminder above."));
                for(int n=0;n<_organiser.Tasks.Count;n++)
                {
                    int index=n;
                    string item=_organiser.Tasks[n];
                    var done=new CheckBox{Content=new TextBlock{Text=item,Foreground=Theme.Ink,TextWrapping=TextWrapping.Wrap},
                        VerticalContentAlignment=VerticalAlignment.Center,Padding=new(8,0,0,0)};
                    AutomationProperties.SetName(done,"Complete "+item);
                    done.Click+=(_,_)=>{
                        if (index>=_organiser.Tasks.Count || _organiser.Tasks[index]!=item)return;
                        _organiser.Tasks.RemoveAt(index);
                        Rebuild();
                        hint.Text="Completed · Save to this PC to update your saved list.";
                        RefreshOrganiser();
                    };
                    ShellCard(list,done);
                }
            }
            void Add()
            {
                string item=box.Text.ReplaceLineEndings(" ").Trim();
                if(item.Length==0||item.Any(char.IsControl)) { hint.Text="Enter a reminder on one line."; return; }
                if(_organiser.Tasks.Count>=Profile.ItemLimit){hint.Text="Complete a reminder to make space.";return;}
                _organiser.Tasks.Add(item);
                box.Clear();
                box.Focus();
                Rebuild();
                hint.Text="Added to this session.";
                RefreshOrganiser();
            }
            var row=new DockPanel();
            var add=ToolAction("Add",Add,true);
            DockPanel.SetDock(add,Dock.Right);
            add.Margin=new(8,2,0,8);
            row.Children.Add(add);
            row.Children.Add(box);
            box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Add();}};
            _updateReminders=Rebuild;
            Rebuild();
            root.Children.Add(row);
            root.Children.Add(list);
            window.Loaded+=(_,_)=>box.Focus();
            window.Closed+=(_,_)=>_updateReminders=null;
        }
        root.Children.Add(hint);
        void Save()
        {
            if(_closing||ShellAgentProfile.PulsePrivate)return;
            try
            {
                var draft=new ShellNotebook(_organiser.Note,_organiser.Tasks.ToArray(),DateTimeOffset.UtcNow);
                draft.Save(Profile.Folder,_savedNotes);
                _savedNotes=draft;
                hint.Text="Saved Notes and Reminders to the local shell notebook.";
            }
            catch(Exception e) when(SessionLibrary.Expected(e))
            {hint.Text="Couldn’t save. If a notebook exists or changed, load it first. Your current text is still here.";}
        }
        void Load()
        {
            if (_closing || ShellAgentProfile.PulsePrivate)return;
            if ((_organiser.Note.Length>0 || _organiser.Tasks.Count>0) &&
                MessageBox.Show(window,"Replace this session’s Notes and Reminders with the saved notebook?",
                    "Load notebook",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try
            {
                var value=ShellNotebook.Load(Profile.Folder);
                _savedNotes=value;
                _organiser=_organiser with {Note=value.Note, Tasks=value.Tasks.ToList(), Edited=value.Edited};
                _updateNote?.Invoke();
                _updateReminders?.Invoke();
                RefreshOrganiser();
                hint.Text="Loaded the saved notebook.";
            }
            catch(Exception e) when(SessionLibrary.Expected(e)){ hint.Text="No readable shell notebook on this PC."; }
        }
        root.Children.Add(new WrapPanel { Children={ToolAction("Save to this PC",Save,true),ToolAction("Load saved…",Load),
            ToolAction(key=="notes"?"Reminders":"Notes",()=>OpenTool(key=="notes"?"reminders":"notes"))} });
        root.Children.Add(Help("The notebook is separate from Command Centre. Unsaved changes disappear on return to Explorer."));
        return window;
    }

    private Window CalendarTool()
    {
        var window=ShellPanel("Calendar",445,486,out var body);
        var pick=new System.Windows.Controls.Calendar {SelectedDate=DateTime.Today,DisplayDate=DateTime.Today};
        var date=Help(DateTime.Today.ToString("D"));
        pick.SelectedDatesChanged+=(_,_)=>date.Text=pick.SelectedDate?.ToString("D")??"Choose a date";
        ShellCard(body,new Viewbox{ Child=pick,Height=252,Stretch=Stretch.Uniform });
        body.Children.Add(date);
        body.Children.Add(new WrapPanel { Children={
            ToolAction("Today",()=>{pick.SelectedDate=pick.DisplayDate=DateTime.Today;},true),
            ToolAction("Reminders",()=>OpenTool("reminders")),ToolAction("Notes",()=>OpenTool("notes")) }});
        return window;
    }

    private Window WeatherTool()
    {
        var window=ShellPanel("Weather",498,529,out var body);
        if(ShellAgentProfile.PulsePrivate){body.Children.Add(Help("Leave Private display to use weather."));return window;}
        var state=Help("");
        state.FontSize=17; state.Foreground=Theme.Accent;
        _updateForecast=()=>state.Text=_organiser.Weather ? _organiser.City+"   ·   "+_dashboard.Temperature.Text+
            "  "+_dashboard.Condition.Text : "Weather is off";
        _updateForecast();
        window.Closed+=(_,_)=>_updateForecast=null;
        ShellCard(body,state);
        body.Children.Add(Help("Enter coordinates for a place. Enabling weather sends rounded coordinates to Open-Meteo now and every 30 minutes in this shell session. The local label stays here."));
        body.Children.Add(Help("Place label"));
        var name=Field("Place label",70,_organiser.City);
        body.Children.Add(name);
        var lat=Field("Latitude",20,_organiser.Latitude.ToString(CultureInfo.InvariantCulture));
        var lon=Field("Longitude",20,_organiser.Longitude.ToString(CultureInfo.InvariantCulture));
        var grid=new UniformGrid{Columns=2};
        var a=new StackPanel{ Margin=new(0,0,6,0),Children={Help("Latitude  ·  −90 to 90"),lat}};
        var b=new StackPanel{ Margin=new(6,0,0,0),Children={Help("Longitude  ·  −180 to 180"),lon}};
        grid.Children.Add(a);grid.Children.Add(b);body.Children.Add(grid);
        void Enable()
        {
            if(!double.TryParse(lat.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double y)||!double.IsFinite(y)||Math.Abs(y)>90||
                !double.TryParse(lon.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double x)||!double.IsFinite(x)||Math.Abs(x)>180||
                string.IsNullOrWhiteSpace(name.Text))
            {state.Text="Check the place and coordinates. Use a decimal point.";return;}
            _organiser=_organiser with {Weather=true,City=name.Text.Trim(),Latitude=y,Longitude=x};
            _forecast=null;
            _nextWeather=0;
            CheckForecast();
            RefreshOrganiser();
        }
        void Disable()
        {
            _forecastJob?.Cancel();
            _organiser=_organiser with {Weather=false};
            _forecast=null;
            RefreshOrganiser();
        }
        body.Children.Add(new WrapPanel{Children={ToolAction("Enable for this session",Enable,true),ToolAction("Turn off",Disable)}});
        body.Children.Add(Help("Weather data by Open-Meteo · open-meteo.com"));
        return window;
    }
}
