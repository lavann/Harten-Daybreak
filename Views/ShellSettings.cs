using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private Window CreateShellSettings()
    {
        var window=ShellPanel("Shell settings",650,724,out var root);
        var intro=Help(_replacement ? "Daybreak is your desktop. Return to Explorer suspends replacement for future sign-ins. Press Ctrl+Shift+F11 for emergency recovery." :
            _trial ? "This temporary desktop returns to Explorer automatically. Use Ctrl+Shift+F11 to leave at any time." :
            "Windowed preview · Windows keeps its desktop and system shortcuts. Changes here apply to this preview.");
        root.Children.Add(intro);
        StackPanel Section(string title)
        {
            var group=new StackPanel();
            ShellCard(root,group);
            group.Children.Add(new TextBlock {Text=title, FontSize=17, FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,8)});
            return group;
        }

        var ui=Section("Appearance");
        bool separate=_trial || Application.Current.MainWindow==this;
        if (separate)
        {
            var palettes=new UniformGrid {Columns=4};
            ui.Children.Add(palettes);
            foreach(string name in new[]{"Daybreak","Harten","Light","Dark"})
            {
                var button=ToolAction(name,()=>
                {
                    if (name==Theme.Name)return;
                    if (_tools.Count>1)
                    {
                        intro.Text="Close the other built-in tools before switching theme. Save any work you want to keep.";
                        intro.Foreground=Theme.Warning;
                        return;
                    }
                    Theme.Apply(name);
                    ApplyShellColours();
                    window.Close();
                    OpenTool("settings");
                });
                button.BorderThickness=new(2);
                button.BorderBrush=name==Theme.Name ? Theme.Accent:Theme.Swatch(name,"Line");
                button.Background=Theme.Swatch(name,"Card");
                button.Foreground=Theme.Swatch(name,"Ink");
                button.Padding=new(3,8,3,8);
                AutomationProperties.SetItemStatus(button,name==Theme.Name?"Selected":"");
                palettes.Children.Add(button);
            }
        }
        else ui.Children.Add(Help("This preview follows Command Centre’s theme. The standalone preview and VM have independent theme controls."));
        ui.Children.Add(new WrapPanel {Children={
            ToolAction("Personalise",OpenPersonalise),ToolAction("Widget gallery",OpenShellGallery),
            ToolAction("Weather",()=>OpenTool("weather")) }});

        var tools=Section("Windows and shortcuts");
        CheckBox Switch(Panel group,string label,bool enabled)
        {
            var option=new CheckBox {Content=new TextBlock{Text=label,Foreground=Theme.Ink,TextWrapping=TextWrapping.Wrap},
                IsChecked=enabled,VerticalContentAlignment=VerticalAlignment.Center, Padding=new(7,3,0,3),Margin=new(0,2,0,4)};
            AutomationProperties.SetName(option,label);
            group.Children.Add(option);
            return option;
        }
        var sidebar=Switch(tools,"Show the agent sidebar",AgentSidebarVisible);
        sidebar.Click+=(_,_)=>{ if((sidebar.IsChecked==true)!=AgentSidebarVisible)ToggleAgentSidebar(); };
        var left=Switch(tools,"Place the agent sidebar on the left",_sidebarLeft);
        left.Click+=(_,_)=>SetAgentEdge(left.IsChecked==true);
        var previews=Switch(tools,"Show live previews in the switcher and on hover",ShowShellPreviews);
        previews.Click+=(_,_)=>ShowShellPreviews=previews.IsChecked==true;
        var hotkeys=Switch(tools,"Use the Windows key, Win+E, Ctrl+Shift+Esc and Alt+Tab on this desktop",ShellShortcuts);
        hotkeys.IsEnabled=CanUseShellShortcuts;
        hotkeys.Click+=(_,_)=>{ ShellShortcuts=hotkeys.IsChecked==true; hotkeys.IsChecked=ShellShortcuts; };
        window.Activated+=(_,_)=>{
            hotkeys.IsEnabled=CanUseShellShortcuts;
            hotkeys.IsChecked=ShellShortcuts;
            sidebar.IsChecked=AgentSidebarVisible;
            left.IsChecked=_sidebarLeft;
            previews.IsChecked=ShowShellPreviews;
        };
        tools.Children.Add(Help("Ctrl+Space opens Start. Ctrl+Shift+Tab switches windows. Ctrl+, opens these settings. Right-click a taskbar button to manage its pin. Small desktops show fewer widgets. All tools remain in Start."));
        tools.Children.Add(new WrapPanel {Children={ToolAction("Switch windows",OpenSwitcher),
            ToolAction("Arrange",()=>ArrangeClick(this,new())), ToolAction("Keyboard",()=>OpenTool("keyboard"))}});
        var data=Section("Work and privacy");
        data.Children.Add(Help("Select sources to start monitoring. Private display hides activity details, notes and desktop icons, clears search and suspends rules."));
        data.Children.Add(new WrapPanel {Children={
            ToolAction("Choose sources",()=>PickAgents(window),true),ToolAction("Project Centre",()=>OpenTool("projects")),
            ToolAction("Sessions",()=>OpenTool("sessions"))}});
        data.Children.Add(Help("Only explicitly saved shell projects, sessions and notebooks persist. File and device changes can outlast the session."));
        var close=ToolAction("Done",window.Close,true);
        close.HorizontalAlignment=HorizontalAlignment.Right;
        root.Children.Add(close);
        return window;
    }

    private void ApplyShellColours()
    {
        // Recreate the cards whose visual children use palette brushes.
        foreach(var tile in _tiles.Values) tile.Child=null;
        WidgetStage.Children.Clear();
        _tiles.Clear();
        _dashboard.Command=null;
        _attentionHeading.Foreground=Theme.Ink;
        _attentionValue.Foreground=Theme.Accent;
        _attentionSummary.Foreground=Theme.Muted;
        if(_attentionHeading.Parent is Panel oldHeader)
        {
            oldHeader.Children.Remove(_attentionHeading);
            oldHeader.Children.Remove(_attentionValue);
        }
        if(_attentionSummary.Parent is Panel oldBody)oldBody.Children.Remove(_attentionSummary);
        bool sidebar=AgentSidebarVisible;
        if(sidebar)ToggleAgentSidebar();
        InitShellWidgets();
        RefreshShellDesktop();
        if(sidebar)ToggleAgentSidebar();
        foreach(var option in _categories.Values)
        {
            option.Background=Theme.Soft;
            option.Foreground=Theme.Ink;
        }
    }
}
