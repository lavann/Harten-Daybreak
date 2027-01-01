using System;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal static class PinEditor
{
    internal static void Actions(ContextMenu menu,Action group,Action<int> move)
    {
        void Add(string title,Action action)
        {
            var item=new MenuItem{Header=title};
            item.Click+=(_,_)=>action();
            menu.Items.Add(item);
        }
        Add("Set pin group…",group);
        Add("Move earlier",()=>move(-1));
        Add("Move later",()=>move(1));
    }
    internal static string? Ask(Window owner,string initial)
    {
        var field=new TextBox{Text=initial,Padding=new Thickness(8),MaxLength=40,Margin=new Thickness(0,10,0,14),
            Background=Theme.Card,Foreground=Theme.Ink,CaretBrush=Theme.Ink};
        var body=new StackPanel{Margin=new Thickness(20)};
        var dialog=new Window{Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=370,
            Title="Pin group",ShowInTaskbar=false,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            Background=Theme.Surface,Foreground=Theme.Ink,Content=body};
        var save=new Button{Content="Save",IsDefault=true,Style=(Style)owner.FindResource("Pill"),Margin=new Thickness(8,0,0,0)};
        var cancel=new Button{Content="Cancel",IsCancel=true,Style=(Style)owner.FindResource("Pill")};
        save.Click+=(_,_)=>dialog.DialogResult=true;
        body.Children.Add(new TextBlock{Text="Group name · leave empty to ungroup"});
        body.Children.Add(field);body.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={cancel,save}});
        dialog.Loaded+=(_,_)=>{field.Focus();field.SelectAll();};
        return dialog.ShowDialog()==true?field.Text.Trim():null;
    }
}
