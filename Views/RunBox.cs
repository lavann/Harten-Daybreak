using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace Daybreak;

internal static class RunBox
{
    private static Window? _box;
    internal static void ShowPath(ShellHome? shell)
    {
        if(_box!=null){_box.Activate();return;}
        var body=new StackPanel{Margin=new Thickness(18)};
        var box=_box=new Window{Title="Run · Daybreak",Width=Math.Min(540,SystemParameters.WorkArea.Width),Content=body,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,SizeToContent=SizeToContent.Height,
            Background=Theme.Surface,Foreground=Theme.Ink,ResizeMode=ResizeMode.NoResize};
        box.Closed+=(_,_)=>_box=null;
        var input=new TextBox{Margin=new Thickness(0,10,0,10),Padding=new Thickness(8),Foreground=Theme.Ink,
            Background=Theme.Card,CaretBrush=Theme.Ink,MaxLength=32760};
        AutomationProperties.SetName(input,"Program, folder or document");
        var note=new TextBlock{Text="Enter a program, folder or document. Quote paths with arguments.",TextWrapping=TextWrapping.Wrap};
        Button Add(string name)=>new(){Content=name,Style=(Style)box.FindResource("Pill"),Margin=new Thickness(5,0,0,0)};
        var browse=Add("Browse…");var accept=Add("Run");var cancel=Add("Cancel");
        accept.IsDefault=true;cancel.Click+=(_,_)=>box.Close();
        box.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)box.Close();};
        browse.Click+=(_,_)=>{
            var picker=new Microsoft.Win32.OpenFileDialog();
            if(picker.ShowDialog(box)==true)input.Text=picker.FileName;
        };
        accept.Click+=(_,_)=>{
            if(ShellTrial.Hosted || shell is {ReplacementActive:false}){note.Text="Unavailable during preview.";return;}
            string value=Environment.ExpandEnvironmentVariables(input.Text.Trim());
            if(value.Length==0)return;
            try
            {
                string file=value,args="";
                if(value.StartsWith('"'))
                {
                    int end=value.IndexOf('"',1);
                    if(end<2){note.Text="Close the quoted path.";return;}
                    file=value[1..end];args=value[(end+1)..].Trim();
                }
                else if(value.IndexOf(' ') is int split && split>0 && !File.Exists(value) && !Directory.Exists(value))
                {
                    if(value.Contains('\\') && value[..split].Contains('\\')){note.Text="Quote the executable path before adding arguments.";return;}
                    file=value[..split];args=value[(split+1)..];
                }
                if(Directory.Exists(file))
                {
                    if(shell!=null)shell.RunFolder(file);
                    else if(Application.Current is App app)app.RunFolder(file);
                }
                else {using var process=Process.Start(new ProcessStartInfo(file,args){UseShellExecute=true});}
                box.Close();
            }
            catch(Exception ex) when(FilesWindow.Expected(ex)){note.Text=ex.Message;}
        };
        body.Children.Add(note);body.Children.Add(input);
        body.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={browse,cancel,accept}});
        box.Loaded+=(_,_)=>input.Focus();box.Show();box.Activate();
    }
}
public partial class App
{
    internal void RunFolder(string path)=>OpenFilesWindow(new FilesWindow(false,path){PrivateSearch=_profile.PulsePrivate});
}
internal sealed partial class ShellHome
{
    internal void RunFolder(string path){if(ReplacementActive)OpenDesktopItem(path,null);}
}
