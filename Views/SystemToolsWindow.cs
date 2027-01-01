using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ControlCentre
{
    internal Action? OpenSystem {get;init;}
    internal Func<bool>? SystemAccess {get;init;}
    private bool HasSystemAccess=>!_closed && (!_shell || SystemAccess?.Invoke()==true);
    private SystemToolsWindow? _toolsWindow;
    private void SystemToolsClick(object sender,RoutedEventArgs e)=>ShowSystemTools();
    internal void ShowSystemTools()
    {
        if(!HasSystemAccess)return;
        if(OpenSystem!=null){OpenSystem();return;}
        if(!IsLoaded){Dispatcher.InvokeAsync(()=>{if(IsLoaded)ShowSystemTools();},System.Windows.Threading.DispatcherPriority.Loaded);return;}
        if(_toolsWindow==null)
        {
            _toolsWindow=new SystemToolsWindow(()=>HasSystemAccess,_shell){Owner=this};
            _toolsWindow.Closed+=(_,_)=>_toolsWindow=null;
            _toolsWindow.Show();
        }
        if(_toolsWindow.WindowState==WindowState.Minimized)_toolsWindow.WindowState=WindowState.Normal;
        _toolsWindow.Activate();
    }
}

internal sealed partial class SystemToolsWindow:Window
{
    private readonly ResourceDictionary _styles=new(){Source=new Uri("pack://application:,,,/Harten.Daybreak;component/Views/SystemToolStyles.xaml")};
    private readonly TextBlock _placeholder=new(){Foreground=Theme.Muted,Margin=new Thickness(12,0,0,10),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    private readonly TextBox _query=new(){FontSize=15,Padding=new Thickness(9,7,9,7),Background=Theme.Card,
        Foreground=Theme.Ink,CaretBrush=Theme.Ink,BorderBrush=Theme.Line,Margin=new Thickness(0,0,0,10)};
    private readonly TextBlock _info=new(){TextWrapping=TextWrapping.Wrap,Foreground=Theme.Muted,Margin=new Thickness(0,10,0,0),MaxHeight=88};
    private readonly ListBox _rows=new(){Foreground=Theme.Ink,Background=Theme.Card,BorderThickness=new Thickness(0)};
    private readonly Button[] _tabs=[new(){Content="Tools"},new(){Content="Services"},new(){Content="Processes"}];
    private readonly Button _open=new(){Content="Open",MinWidth=84};
    private readonly Func<bool> _allowed;
    private readonly bool _shell;
    private SystemRow[] _data=[];
    private int _page,_generation;
    private bool _closed;
    internal SystemToolsWindow(Func<bool> allowed,bool shell)
    {
        _allowed=allowed;_shell=shell;
        Title="System tools · Harten Daybreak";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(730,SystemParameters.WorkArea.Width);Height=Math.Min(655,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(400,Width);MinHeight=Math.Min(335,Height);
        Background=Theme.Surface;Foreground=Theme.Ink;FontSize=14;
        var body=new DockPanel{Margin=new Thickness(18)};
        var header=new TextBlock{Text="System tools",FontSize=24,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,12)};
        var tabs=new WrapPanel{Margin=new Thickness(0,0,0,10)};
        var refresh=new Button{Content="Refresh",ToolTip="Refresh · F5"};
        foreach(var b in _tabs.Append(refresh).Append(_open))
        {
            b.Style=(Style)FindResource("Pill");b.Padding=new Thickness(11,6,11,6);b.Margin=new Thickness(0,0,5,4);
            if(b!=_open)tabs.Children.Add(b);
            b.Click+=(_,_)=>{
                if(b==_open)Run();
                else LoadPage(b==refresh?_page:Array.IndexOf(_tabs,b));
            };
        }
        var search=new Grid{Children={_query,_placeholder}};
        foreach(FrameworkElement top in new FrameworkElement[]{header,tabs,search})
        {DockPanel.SetDock(top,Dock.Top);body.Children.Add(top);}
        var footer=new DockPanel();
        DockPanel.SetDock(footer,Dock.Bottom);
        DockPanel.SetDock(_open,Dock.Right);
        _open.Margin=new Thickness(8,8,0,0);
        _open.Background=Theme.Accent;_open.Foreground=Theme.AccentInk;
        _open.VerticalAlignment=VerticalAlignment.Center;
        footer.Children.Add(_open);footer.Children.Add(_info);body.Children.Add(footer);
        _rows.ItemContainerStyle=(Style)_styles["ToolRow"];
        AutomationProperties.SetName(_query,"Filter system tools and processes");
        AutomationProperties.SetName(_rows,"Results");
        _rows.SelectionChanged+=(_,_)=>Detail();
        _rows.MouseDoubleClick+=(_,e)=>{
            if(e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(_rows,origin) is ListBoxItem)Run();
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_rows,ScrollBarVisibility.Disabled);
        _query.TextChanged+=(_,_)=>Filter();
        _query.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Down && _rows.SelectedIndex>=0)
            {
                _rows.ScrollIntoView(_rows.SelectedItem);
                _rows.UpdateLayout();
                if(_rows.ItemContainerGenerator.ContainerFromIndex(_rows.SelectedIndex) is ListBoxItem first)
                    e.Handled=first.Focus();
            }
        };
        body.Children.Add(_rows);Content=body;
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape)Close();
            else if(e.Key==Key.F5 && !e.IsRepeat)LoadPage(_page);
            else if(e.Key==Key.Enter && !e.IsRepeat && (_rows.IsKeyboardFocusWithin || _query.IsKeyboardFocusWithin))Run();
            else if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){_query.Focus();_query.SelectAll();}
            else return;
            e.Handled=true;
        };
        Closed+=(_,_)=>{_closed=true;_generation++;_data=[];};
        Loaded+=(_,_)=>{LoadPage(0);_query.Focus();};
    }
    private async void LoadPage(int page)
    {
        if(_closed || !_allowed())return;
        var current=++_generation;
        if(page!=_page)_query.Clear();
        _page=page;_data=[];_rows.ItemsSource=null;
        _open.Content=page==0?"Open":page==1?"Manage…":"Details…";
        foreach(var b in _tabs){b.Background=b==_tabs[page]?Theme.Accent:Theme.Soft;b.Foreground=b==_tabs[page]?Theme.AccentInk:Theme.Ink;}
        _info.Text="Reading snapshot…";
        try
        {
            if(page!=0)
            {
                var data=await Task.Run(()=>SystemTools.Inventory(page==1));
                if(current!=_generation || !_allowed())return;
                _data=data;
            }
            Filter();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {if(current==_generation)_info.Text="Could not read this snapshot. "+ex.Message;}
    }
    private void Filter()
    {
        string query=_query.Text.Trim();
        _placeholder.Text=_page switch{0=>"Search tools and settings",1=>"Search services or host PID",_=>"Search processes, parents or PID"};
        _placeholder.Visibility=_query.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        if(_page==0)
        {
            _rows.ItemTemplate=(DataTemplate)_styles["ToolAction"];
            _rows.ItemsSource=SystemTools.Actions.Where(x=>SystemTools.Matches(x.Title,x.Group,query) &&
                (!_shell || x.Target is not ("clipboard" or "snip" or "record"))).ToArray();
        }
        else
        {
            _rows.ItemTemplate=(DataTemplate)_styles["ToolSnapshot"];
            _rows.ItemsSource=_data.Where(x=>SystemTools.Matches(x.Name,x.Detail,query)).ToArray();
        }
        _rows.SelectedIndex=_rows.Items.Count>0?0:-1;Detail();
    }
    private void Detail()
    {
        _open.IsEnabled=_rows.SelectedItem!=null;
        string prefix=$"{_rows.Items.Count:N0} results · ";
        _info.Text=prefix+(_rows.SelectedItem switch {
            SystemAction a=>a.Group+" · "+(a.Group=="Session"?"Confirmation required.":"Open with Windows"),
            SystemRow row=>(_page==1?"Working set per host, shared services grouped. ":"Working set, including shared pages. ")+row.Detail,
            _=>"No matches"});
    }
    private void Run()
    {
        if(_closed || !_allowed())return;
        if(_rows.SelectedItem is SystemRow row)
        {
            if(row.Services.Length>0)ManageServices(row);
            else if(row.Process is {} process)ProcessDetails(process);
            return;
        }
        if(_rows.SelectedItem is not SystemAction action)return;
        try
        {
            if(action.Group=="Session")
            {
                if(ShellTrial.Hosted){_info.Text="Session actions are unavailable during checks.";return;}
                if(action.Target!="lock" && (DesktopIcons.ActivePastes>0 || Application.Current.Windows.OfType<FilesWindow>().Any(w=>w.Writing)))
                {_info.Text="Finish the active file transfer first.";return;}
                string text=action.Target=="lock"?"Lock this PC?":action.Title+" now? Save your work first. Apps, transfers and scans can be interrupted.";
                if(MessageBox.Show(this,text,"System tools",MessageBoxButton.YesNo,MessageBoxImage.Warning,
                    MessageBoxResult.No)!=MessageBoxResult.Yes || !_allowed())return;
            }
            if(action.Target=="lock"){if(!SystemTools.LockWorkStation())_info.Text="Windows declined the lock request.";return;}
            if(SystemTools.Program(action.Target) is {} start)
            {
                using var process=Process.Start(start);
                _info.Text="Requested "+action.Title+".";
                return;
            }
            if(!SystemTray.Request(action.Target))_info.Text="Shortcut unavailable. Release modifier keys and try again.";
        }
        catch(Exception ex) when(FilesWindow.Expected(ex)){_info.Text="Windows could not open this tool. "+ex.Message;}
    }
}
