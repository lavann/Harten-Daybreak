using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// One modal view, one immutable request. Closing, expiration and losing the
// provider connection never grant permission or remember a choice.
internal sealed class PermissionReview : Window
{
    private readonly Func<int> _remaining;
    private readonly Func<string,bool> _decide;
    private readonly DispatcherTimer _timer=new(DispatcherPriority.Normal) { Interval=TimeSpan.FromMilliseconds(500) };
    private readonly ScrollViewer _details=new()
    {
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        PanningMode=PanningMode.VerticalOnly, CanContentScroll=false
    };
    private readonly TextBlock _time=Label("",Theme.Ink,14,true);
    private readonly TextBlock _notice=Label("",Theme.Muted,13);
    private readonly Button _allow, _deny, _leave, _confirm, _back;
    private bool _confirming, _finished, _read;

    internal PermissionReview(Window owner, PermissionPrompt prompt, string agentName,
        Func<int> secondsRemaining, Func<string,bool> decide)
    {
        (_remaining,_decide)=(secondsRemaining,decide);
        if (owner.IsVisible) Owner=owner;
        Title="Review permission · Harten Daybreak";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ShowInTaskbar=false;
        UseLayoutRounding=true;
        FontFamily=new FontFamily("Segoe UI");
        FontSize=14;
        Foreground=Theme.Ink;
        Background=Theme.Surface;
        var area=SystemParameters.WorkArea;
        Width=Math.Min(650,area.Width);
        Height=Math.Min(560,area.Height);
        MinWidth=Math.Min(420,Width);
        MinHeight=Math.Min(385,Height);
        var root=new DockPanel();
        Content=root;

        string provider=prompt.Provider=="codex" ? "Codex" : "Claude Code";
        var heading=new DockPanel();
        var timeBox=new Border
        {
            Background=Theme.Soft, CornerRadius=new(9), Padding=new(11,6,11,6),
            VerticalAlignment=VerticalAlignment.Center, Child=_time
        };
        DockPanel.SetDock(timeBox,Dock.Right);
        heading.Children.Add(timeBox);
        heading.Children.Add(Label("Review permission",Theme.Ink,22,true));
        var header=new StackPanel { Margin=new(20,14,20,10), Children={heading} };
        header.Children.Add(Label(provider+"   ·   "+prompt.Tool,Theme.Accent,15,true));
        DockPanel.SetDock(header,Dock.Top);
        root.Children.Add(header);

        _allow=ActionButton("Allow once",Theme.Soft,Theme.Ink);
        _deny=ActionButton("Deny",Theme.Soft,Theme.Danger);
        _leave=ActionButton("Leave to provider",Theme.Soft,Theme.Ink);
        _back=ActionButton("Back",Theme.Soft,Theme.Ink);
        _confirm=ActionButton("Confirm allow once",Theme.Accent,Theme.AccentInk);
        _back.Visibility=_confirm.Visibility=Visibility.Collapsed;
        _confirm.IsEnabled=_allow.IsEnabled=false;
        _leave.Click+=(_,_)=>Close();
        _allow.Click+=(_,_)=>{ if (CanAct() && _read && !_confirming) Confirming(true); };
        _confirm.Click+=(_,_)=>{ if (_confirming && _read) Send("allow"); };
        _deny.Click+=(_,_)=>{ if (!_confirming) Send("deny"); };
        _back.Click+=(_,_)=>Confirming(false);
        AutomationProperties.SetHelpText(_allow,"Review the confirmation before allowing this request once.");
        AutomationProperties.SetHelpText(_leave,"Leave this decision to "+provider+".");
        AutomationProperties.SetLiveSetting(_notice,AutomationLiveSetting.Polite);

        // Approval moves to the opposite end so a double-click on Allow
        // cannot confirm. Focus always starts on a neutral action.
        var actions=new DockPanel { LastChildFill=false, Margin=new(0,9,0,0) };
        foreach (var b in new[]{_leave,_confirm,_deny,_allow,_back})
        {
            DockPanel.SetDock(b,b==_back || b==_allow ? Dock.Right : Dock.Left);
            actions.Children.Add(b);
        }
        _deny.Margin=new(8,0,0,0);
        var footer=new Border
        {
            Background=Theme.Card, BorderBrush=Theme.Line, BorderThickness=new(0,1,0,0), Padding=new(20,12,20,14),
            Child=new StackPanel { Children={_notice,actions} }
        };
        DockPanel.SetDock(footer,Dock.Bottom);
        root.Children.Add(footer);

        var body=new StackPanel { Margin=new(20,2,20,14) };
        var caution=Label(prompt.Tool=="Read"
            ? "This can give Claude Code access to a file. Check the path and the requested range."
            : "This command may run outside the sandbox, use the network or change files. Check the entire request.",
            Theme.Warning,14,true);
        caution.Margin=new(0,0,0,14);
        body.Children.Add(caution);
        body.Children.Add(Label("Source",Theme.Muted,13));
        body.Children.Add(Label(HookProtocol.SourceLabel(agentName),Theme.Ink,15,true));
        body.Children.Add(Label("Session  "+prompt.Session,Theme.Muted,13));
        body.Children.Add(Label("Working directory",Theme.Muted,13,false,12));
        body.Children.Add(Monospace(prompt.Directory,"Working directory"));
        body.Children.Add(Label("Tool input",Theme.Muted,13,false,12));
        body.Children.Add(new Border
        {
            Background=Theme.Card, BorderBrush=Theme.Line, BorderThickness=new(1),
            CornerRadius=new(9), Padding=new(12,9,12,9), Margin=new(0,4,0,0),
            Child=Monospace(prompt.Input,"Complete tool input")
        });
        _details.Content=body;
        AutomationProperties.SetName(_details,"Permission request details");
        _details.ScrollChanged+=(_,_)=>CheckVisibility();
        root.Children.Add(_details);

        PreviewKeyDown+=(_,e)=>
        {
            if (e.Key==Key.Enter) e.Handled=true;
            if (e.Key==Key.Escape) { e.Handled=true; Close(); }
        };
        _timer.Tick+=(_,_)=>Tick();
        DisplayTime(Math.Max(0,_remaining()));
        Loaded+=(_,_)=>{ _leave.Focus(); _timer.Start(); Tick(); };
        ContentRendered+=(_,_)=>CheckVisibility();
        Deactivated+=(_,_)=>{ if (_confirming && !_finished) Confirming(false); };
        Closing+=(_,_)=>{ _finished=true; _timer.Stop(); };
    }

    private static TextBlock Label(string text,Brush brush,double size,bool strong=false,double top=0) => new()
    {
        Text=text, Foreground=brush, FontSize=size, FontWeight=strong ? FontWeights.SemiBold : FontWeights.Normal,
        Margin=new(0,top,0,0), TextWrapping=TextWrapping.Wrap
    };

    private static TextBlock Monospace(string value,string label)
    {
        var text=Label(value,Theme.Ink,14);
        text.FontFamily=new FontFamily("Cascadia Mono, Consolas");
        AutomationProperties.SetName(text,label);
        AutomationProperties.SetHelpText(text,value);
        return text;
    }

    private Button ActionButton(string label,Brush fill,Brush ink)
    {
        var button=new Button
        {
            Content=label, Style=TryFindResource("Pill") as Style, Foreground=ink, Background=fill,
            IsDefault=false, Padding=new(12,9,12,9)
        };
        AutomationProperties.SetName(button,label);
        return button;
    }

    private void Tick()
    {
        if (_finished) return;
        int seconds=_remaining();
        if (seconds<=0 || Owner?.IsVisible!=true) { Close(); return; }
        DisplayTime(seconds);
        CheckVisibility();
    }

    private void DisplayTime(int seconds)
    {
        _time.Text=$"{seconds}s left";
        _time.Foreground=seconds<=10 ? Theme.Warning : Theme.Ink;
        AutomationProperties.SetName(_time,$"{seconds} seconds remaining");
    }

    private void CheckVisibility()
    {
        if (_finished) return;
        _read=_details.ViewportHeight>0 && _details.ExtentHeight>0 &&
            _details.ScrollableHeight-_details.VerticalOffset<1;
        _allow.IsEnabled=_read && !_confirming;
        _confirm.IsEnabled=_read && _confirming;
        _notice.Text=!_read ? "Scroll to the end to review the complete request." :
            _confirming ? "Allow this exact request once? Future requests will still need review." :
            "Leaving or timing out returns the decision to the provider.";
        _notice.Foreground=_confirming ? Theme.Warning : Theme.Muted;
    }

    private void Confirming(bool value)
    {
        if (_finished) return;
        _confirming=value;
        _leave.Visibility=_deny.Visibility=_allow.Visibility=value ? Visibility.Collapsed : Visibility.Visible;
        _back.Visibility=_confirm.Visibility=value ? Visibility.Visible : Visibility.Collapsed;
        CheckVisibility();
        (value ? _back : _leave).Focus();
    }

    private bool CanAct() => !_finished && IsVisible && IsActive && Owner?.IsVisible==true && _remaining()>0;

    private void Send(string choice)
    {
        if (!CanAct()) return;
        _finished=true;
        _timer.Stop();
        try { _decide(choice); }
        finally { if (IsVisible) Close(); }
    }
}
