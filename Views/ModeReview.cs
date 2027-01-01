using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Daybreak;

internal sealed class ModeReview : Window
{
    private readonly LaptopReport _report;
    private readonly LaptopChoice _choice;
    private readonly AsusTuning _reference;
    private readonly WrapPanel _options=new();
    private readonly StackPanel _body=new();
    private readonly TextBlock _issue=Label("",13);
    private readonly Button _apply=Btn("Apply",true);
    private readonly CheckBox _cap=new(){Foreground=Theme.Ink,Margin=new(0,8,0,4)};
    private LaptopPreset? _profile;
    internal LaptopModePlan Plan {get;private set;}=null!;

    private static TextBlock Label(string text,double size=14,Brush? brush=null,bool bold=false)=>new()
    {
        Text=text,FontSize=size,Foreground=brush??Theme.Ink,TextWrapping=TextWrapping.Wrap,
        FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal
    };
    private static Button Btn(string text,bool accent=false)=>new()
    {
        Content=text,Style=(Style)Application.Current.FindResource("Pill"),
        Foreground=accent?Theme.AccentInk:Theme.Ink,Background=accent?Theme.Accent:Theme.Soft,
        Padding=new Thickness(14,8,14,8),Margin=new Thickness(0,0,7,4)
    };

    internal ModeReview(LaptopChoice choice,LaptopReport report,AsusTuning reference,LaptopPreset[] profiles,LaptopPreset? selected)
    {
        _choice=choice;_reference=reference;_report=report;
        Title=$"Review {choice} · Daybreak Laptop Control";Background=Theme.Surface;
        FontFamily=new FontFamily("Segoe UI");FontSize=14;ShowInTaskbar=false;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var work=SystemParameters.WorkArea;
        Width=Math.Min(650,work.Width);Height=Math.Min(722,work.Height);
        MinWidth=Math.Min(405,work.Width);MinHeight=Math.Min(365,work.Height);
        var root=new DockPanel{Margin=new Thickness(20,16,14,12)};
        Content=root;
        var footer=new StackPanel{Margin=new(0,10,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        _issue.Foreground=Theme.Warning;
        footer.Children.Add(_issue);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,9,0,0)};
        var cancel=Btn("Cancel");cancel.IsCancel=true;
        buttons.Children.Add(cancel);buttons.Children.Add(_apply);footer.Children.Add(buttons);
        _apply.Click+=(_,_)=>{if(_apply.IsEnabled)DialogResult=true;};
        Loaded+=(_,_)=>cancel.Focus();
        var header=Label($"Review {choice}",24,null,true);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var stack=new StackPanel{Margin=new(0,10,6,0)};
        root.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=stack});
        stack.Children.Add(_options);stack.Children.Add(_cap);stack.Children.Add(_body);
        var matches=LaptopModePlan.Candidates(choice,profiles,selected);
        void Option(string name,LaptopPreset? profile)
        {
            var button=Btn(name);
            button.Tag=profile;
            button.Click+=(_,_)=>{_profile=profile;_cap.IsChecked=false;RenderPlan();};
            _options.Children.Add(button);
        }
        foreach(var profile in matches)Option(profile.Name+" profile",profile);
        Option("ASUS defaults",null);
        _profile=matches.FirstOrDefault();
        _cap.Click+=(_,_)=>RenderPlan();
        RenderPlan();
    }

    private void RenderPlan()
    {
        foreach(Button b in _options.Children)
        {
            bool match=ReferenceEquals(b.Tag,_profile);
            b.Background=match?Theme.Accent:Theme.Soft;b.Foreground=match?Theme.AccentInk:Theme.Ink;
            AutomationProperties.SetItemStatus(b,match?"Selected":"");
        }
        Plan=new LaptopModePlan(_choice,_profile,_reference,_cap.IsChecked==true);
        _cap.Visibility=Plan.NeedsCap?Visibility.Visible:Visibility.Collapsed;
        _cap.Content=new TextBlock{Text=$"Saved {_profile?.Sustained} / {_profile?.Boost} W exceeds the limit. Cap each at 30 W for this application only.",
            TextWrapping=TextWrapping.Wrap,Foreground=Theme.Ink};
        _body.Children.Clear();
        var grid=new UniformGrid{Columns=2,Margin=new(0,8,0,10)};
        void Metric(string name,int? watts)
        {
            var lines=new StackPanel();
            lines.Children.Add(Label(name,13,Theme.Muted));
            lines.Children.Add(Label(watts is int n?$"{n} W":"Firmware default",21,null,true));
            grid.Children.Add(new Border{Background=Theme.Card,CornerRadius=new(10),Padding=new(14,10,14,10),Margin=new(0,0,5,0),Child=lines});
        }
        Metric("Sustained CPU",Plan.Watts);Metric("Boost CPU",Plan.Boost);
        _body.Children.Add(grid);
        var card=new StackPanel();
        card.Children.Add(Label("Fan duty by temperature",16,null,true));
        var cpu=Plan.Cpu??_reference.Cpu;
        var gpu=Plan.Gpu??_reference.Gpu;
        var graph=new Canvas{Height=200,Margin=new(0,8,0,4),Background=Theme.Surface};
        graph.SizeChanged+=(_,_)=>Plot(graph,cpu,gpu);
        card.Children.Add(graph);
        void Series(string title,byte[]? table,bool custom,Brush ink)
        {
            var label=Label(title+(custom?" · Profile":" · Firmware reference"),13,ink,true);
            label.Margin=new(0,7,0,2);card.Children.Add(label);
            string points=table==null?"Unavailable":string.Join("     ",Enumerable.Range(0,8).DistinctBy(i=>table[i])
                .Select(i=>$"{table[i]}°  {table[i+8]}%"));
            card.Children.Add(Label(points,12));
        }
        Series("CPU",cpu,Plan.Cpu!=null,Theme.Accent);
        Series("GPU",gpu,Plan.Gpu!=null,Theme.Ink);
        _body.Children.Add(new Border{Background=Theme.Card,CornerRadius=new(12),Padding=new(14),Child=card});
        var note=Label(Plan.Overrides
            ?"Profile curves use the selected mode’s temperature points and never go below its reference duty. Battery charging, lights and XG Mobile stay unchanged."
            :"Only the ASUS mode will be sent. Power and fan behaviour follow the firmware. Battery charging, lights and XG Mobile stay unchanged.",
            13,Theme.Muted);
        note.Margin=new(0,10,0,0);_body.Children.Add(note);
        string? error=Plan.Problem(_report,_reference);
        _issue.Text=error??(Plan.Overrides?"Changes are sent in sequence. A failure can leave earlier changes applied.":"The mode may remain active after closing Daybreak.");
        _apply.IsEnabled=error==null;
        _apply.Content=Plan.Overrides?$"Apply {_choice} profile":$"Apply {_choice} only";
    }

    private static void Plot(Canvas chart,byte[]? cpu,byte[]? gpu)
    {
        chart.Children.Clear();
        double width=chart.ActualWidth-72,height=chart.ActualHeight-42;
        if(width<=0||height<=0)return;
        var tables=new[]{cpu,gpu}.OfType<byte[]>().ToArray();
        if(tables.Length==0){chart.Children.Add(Label("Fan data unavailable"));return;}
        int min=tables.Min(t=>t[0])/10*10;
        int max=(tables.Max(t=>t[7])+9)/10*10;
        double X(double t)=>46+(t-min)*width/(max-min);
        double Y(int duty)=>14+(100-duty)*height/100;
        void Put(UIElement element,double x,double y)
        {
            Canvas.SetLeft(element,x);Canvas.SetTop(element,y);chart.Children.Add(element);
        }
        for(int n=0;n<=100;n+=25)
        {
            chart.Children.Add(new Line{X1=46,X2=46+width,Y1=Y(n),Y2=Y(n),Stroke=Theme.Line,StrokeThickness=1});
            Put(Label($"{n}%",11,Theme.Muted),6,Y(n)-8);
        }
        int step=max-min>50 && width<390?20:10;
        for(int t=min;t<=max;t+=step)Put(Label($"{t}°C",11,Theme.Muted),X(t)-13,Y(0)+6);
        void LineFor(byte[]? table,string name,Brush colour,bool dashed)
        {
            if(table==null)return;
            var line=new Polyline{Stroke=colour,StrokeThickness=2.5,StrokeLineJoin=PenLineJoin.Round};
            if(dashed)line.StrokeDashArray=new DoubleCollection{3,2};
            chart.Children.Add(line);
            foreach(int i in Enumerable.Range(0,8).DistinctBy(i=>table[i]))
            {
                double x=X(table[i]),y=Y(table[8+i]);
                line.Points.Add(new(x,y));
                var dot=new Ellipse{Width=8,Height=8,Fill=dashed?Theme.Surface:colour,Stroke=colour,StrokeThickness=2,
                    ToolTip=$"{name} · {table[i]} °C · {table[8+i]}%"};
                Put(dot,x-4,y-4);
            }
        }
        LineFor(cpu,"CPU",Theme.Accent,false);
        LineFor(gpu,"GPU",Theme.Ink,true);
    }
}
