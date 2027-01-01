using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Daybreak;

// A logical command. No WPF visual, HWND, template or event handlers on the input stack.
internal sealed class BarItem
{
    internal BarItem(string tag,string name,string glyph="",string label="",double width=46)
    {
        Tag=tag;
        Name=ToolTip=name;
        Glyph=glyph;
        Label=label;
        Width=width;
    }
    internal string Tag {get;}
    internal string Name {get;set;}
    internal string ToolTip {get;set;}
    internal string Help="",Shortcut="",Status="",Glyph,Label,Detail="",Badge="";
    internal bool Visible=true,IsEnabled=true,Running,Minimised,Active,Pinned,LabelVisible,Preview;
    internal double Width,LabelWidth,MinWidth,LabelThreshold;
    internal Brush? Ink;
    internal ImageSource? Icon;
    internal double? Progress;
    internal void FileProgress(double? value)
    {
        if(Progress==value)return;
        Progress=value;
        if(Parent!=null)Parent.InvalidateBar();
    }
    internal SwitchGroup? Group;
    internal TaskbarSurface? Parent;
    internal Rect Bounds=Rect.Empty;
    internal bool IsVisible=>Visible && Parent is {IsVisible:true} && !Bounds.IsEmpty;
    internal bool IsMouseOver=>Parent?.Hover==this;
    internal double ActualWidth=>Bounds.Width;
    internal double ActualHeight=>Bounds.Height;
    internal Action? BuildMenu;
    internal ContextMenu? ContextMenu;
    internal event RoutedEventHandler? Click;
    internal Action? Enter,Leave,RaiseTarget,Another;
    internal void Describe(string value)=>Name=ToolTip=value;
    internal void Invoke()
    {
        if(IsEnabled && IsVisible && Parent!.IsEnabled)Click?.Invoke(this,new RoutedEventArgs());
    }
    internal void BringIntoView()=>Parent?.Reveal(this);
    internal Point PointToScreen(Point p)
    {
        if(Parent==null || Bounds.IsEmpty)throw new InvalidOperationException("Taskbar target unavailable.");
        return Parent.PointToScreen(new Point(Bounds.X+p.X,Bounds.Y+p.Y));
    }
    internal void CalendarMenu()
    {
        BuildMenu=()=>{
            var calendar=new Calendar{SelectedDate=DateTime.Today,DisplayDate=DateTime.Today,Foreground=System.Windows.Media.Brushes.Black};
            var menu=new ContextMenu{Background=Theme.Card,Foreground=Theme.Ink};
            menu.Items.Add(new MenuItem{Header=calendar,StaysOpenOnClick=true});
            var today=new MenuItem{Header="Today"};
            today.Click+=(_,_)=>{calendar.DisplayDate=DateTime.Today;calendar.SelectedDate=DateTime.Today;};
            today.StaysOpenOnClick=true;
            menu.Items.Add(today);
            menu.Closed+=(_,_)=>{ContextMenu=null;CalendarMenu();};
            ContextMenu=menu;
        };
    }
    internal ContextMenu? Menu()
    {
        var build=BuildMenu;
        BuildMenu=null;
        build?.Invoke();
        return ContextMenu;
    }
    internal bool OpenMenu(bool keyboard)
    {
        if(!IsEnabled || !IsVisible || Menu() is not {} menu || Parent==null)return false;
        Parent.HidePreviews?.Invoke();
        menu.PlacementTarget=Parent;
        menu.PlacementRectangle=Bounds;
        menu.Placement=keyboard?(Parent.Top?PlacementMode.Bottom:PlacementMode.Top):PlacementMode.MousePoint;
        menu.IsOpen=true;
        return true;
    }
    internal void Detach()
    {
        if(ContextMenu?.IsOpen==true)ContextMenu.IsOpen=false;
        Parent=null;
        Bounds=Rect.Empty;
    }
}
