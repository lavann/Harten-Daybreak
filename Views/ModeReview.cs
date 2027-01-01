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

    private readonly Button _save=Btn("Save mode"),_reset=Btn("Reset edits");
    private readonly Button _cpu=Btn("CPU"),_gpu=Btn("GPU");
    private readonly TextBlock _point=Label("",13,Theme.Accent,true),_cpuValues=Label("",12),_gpuValues=Label("",12);
    private readonly Slider _watts=PowerSlider("Sustained CPU power"),_boost=PowerSlider("CPU boost power");
    private readonly TextBlock _wattsLabel=Label("",20,null,true),_boostLabel=Label("",20,null,true);
    private readonly TextBlock _note=Label("",13,Theme.Muted);
    private readonly FanChart _graph;
    private readonly Func<LaptopPreset,bool>? _saveProfile;
    private LaptopPreset[] _available;
    private LaptopPreset? _draft;
    private bool _editingGpu,_sync,_dirty;

    private static Slider PowerSlider(string label)
    {
        var slider=new Slider{Minimum=15,Maximum=30,TickFrequency=1,IsSnapToTickEnabled=true,
            SmallChange=1,LargeChange=2,Height=25,Cursor=Cursors.Hand,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(slider,label+" in watts");
        return slider;
    }

    internal ModeReview(LaptopChoice choice,LaptopReport report,AsusTuning reference,LaptopPreset[] profiles,
        LaptopPreset? selected,Func<LaptopPreset,bool>? save=null,Style? sliderStyle=null)
    {
        _choice=choice;_reference=reference;_report=report;_saveProfile=save;
        _available=LaptopModePlan.Candidates(choice,profiles,selected);
        Title=$"Edit {choice} · Daybreak Laptop Control";Background=Theme.Surface;
        FontFamily=new FontFamily("Segoe UI");FontSize=14;ShowInTaskbar=false;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var work=SystemParameters.WorkArea;
        Width=Math.Min(700,work.Width);Height=Math.Min(828,work.Height);
        MinWidth=Math.Min(412,work.Width);MinHeight=Math.Min(435,work.Height);
        var root=new DockPanel{Margin=new Thickness(20,14,14,12)};
        Content=root;
        var footer=new StackPanel{Margin=new(0,8,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        footer.Children.Add(_issue);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,9,0,0)};
        var cancel=Btn("Close");cancel.IsCancel=true;
        buttons.Children.Add(cancel);buttons.Children.Add(_reset);buttons.Children.Add(_save);buttons.Children.Add(_apply);
        footer.Children.Add(buttons);
        _apply.Click+=(_,_)=>{if(_apply.IsEnabled)DialogResult=true;};
        _save.Click+=(_,_)=>Save();
        _reset.Click+=(_,_)=>LoadDraft(_profile);
        Loaded+=(_,_)=>cancel.Focus();
        Closing+=(_,e)=>{if(_dirty && DialogResult!=true && !Discard())e.Cancel=true;};
        var header=Label($"{choice} settings",23,null,true);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var stack=new StackPanel{Margin=new(0,9,6,0)};
        root.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=stack});
        stack.Children.Add(_options);stack.Children.Add(_cap);stack.Children.Add(_body);
        _cap.Click+=(_,_)=>Update();
        var grid=new UniformGrid{Columns=2,Margin=new(0,7,0,9)};
        void Metric(string name,Slider slider,TextBlock caption)
        {
            var lines=new StackPanel();
            lines.Children.Add(Label(name,13,Theme.Muted));lines.Children.Add(caption);
            if(sliderStyle!=null)slider.Style=sliderStyle;
            lines.Children.Add(slider);
            grid.Children.Add(new Border{Background=Theme.Card,CornerRadius=new(10),Padding=new(13,8,13,7),Margin=new(0,0,6,0),Child=lines});
            slider.ValueChanged+=(_,_)=>{
                if(_sync)return;
                _draft=ModeDraft.Power(Editing(),slider==_watts,(int)Math.Round(slider.Value));
                _cap.IsChecked=false;Changed();
            };
        }
        Metric("Sustained CPU",_watts,_wattsLabel);Metric("Boost CPU",_boost,_boostLabel);
        _body.Children.Add(grid);
        var card=new StackPanel();
        var top=new DockPanel();
        var toggle=new StackPanel{Orientation=Orientation.Horizontal};
        toggle.Children.Add(_cpu);toggle.Children.Add(_gpu);
        DockPanel.SetDock(toggle,Dock.Right);top.Children.Add(toggle);
        top.Children.Add(Label("Fan duty by temperature",16,null,true));
        card.Children.Add(top);
        _graph=new FanChart(reference,(gpu,curve)=>{
            _draft=gpu?Editing() with {Gpu=curve}:Editing() with {Cpu=curve};
            Changed();
        },text=>_point.Text=text);
        _graph.SelectChannel=ChooseChannel;
        _cpu.Click+=(_,_)=>ChooseChannel(false);_gpu.Click+=(_,_)=>ChooseChannel(true);
        card.Children.Add(Label("Drag points up or down. Use ← → to select and ↑ ↓ to adjust.",13,Theme.Muted));
        card.Children.Add(_graph);card.Children.Add(_point);
        void Legend(string text,Brush ink,TextBlock detail)
        {
            var row=new DockPanel{Margin=new(0,6,0,0)};
            var key=Label(text,12,ink,true);key.Width=78;
            row.Children.Add(key);row.Children.Add(detail);card.Children.Add(row);
        }
        Legend("CPU  ━━",Theme.Accent,_cpuValues);
        Legend("GPU  ┄┄",Theme.Ink,_gpuValues);
        _body.Children.Add(new Border{Background=Theme.Card,CornerRadius=new(12),Padding=new(14),Child=card});
        _note.Margin=new(0,9,0,0);_body.Children.Add(_note);
        _editingGpu=_available.FirstOrDefault()?.LastEditor=="GPU";
        LoadDraft(_available.FirstOrDefault());
    }

    private bool Discard()=>MessageBox.Show(this,"Discard unsaved changes to this mode?",
        "Laptop Control",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    private void LoadDraft(LaptopPreset? profile)
    {
        _profile=_draft=profile;
        _dirty=false;_cap.IsChecked=false;
        _options.Children.Clear();
        void Option(string name,LaptopPreset? preset)
        {
            var button=Btn(name,preset==profile);
            if(preset==profile)AutomationProperties.SetItemStatus(button,"Selected");
            button.Click+=(_,_)=>{if(_profile!=preset && (!_dirty||Discard()))LoadDraft(preset);};
            _options.Children.Add(button);
        }
        foreach(var p in _available)Option(p.Name+" profile",p);
        Option("ASUS defaults",null);
        Update();
    }

    private LaptopPreset Editing()
    {
        if(_draft!=null)return _draft;
        string name=_choice.ToString();
        for(int n=2;_available.Any(p=>p.Name.Equals(name,StringComparison.OrdinalIgnoreCase));n++)name=$"{_choice} {n}";
        return new(name,LaptopModePlan.Index(_choice),null,null,null,null,null,null,null,null);
    }

    private void ChooseChannel(bool gpu)
    {
        _editingGpu=gpu;
        UpdateGraph();
        _graph.Focus();
    }

    private void Changed(){_dirty=true;Update();}

    private void Save()
    {
        if(!_save.IsEnabled || _draft==null || _saveProfile==null)return;
        if(!_saveProfile(_draft with {LastEditor=_editingGpu?"GPU":"CPU"}))
        {
            _issue.Text="Couldn’t save. Check the profile file, name and 12-profile limit.";
            _issue.Foreground=Theme.Warning;
            return;
        }
        var saved=_draft with {Preferred=true};
        _available=LaptopModePlan.Candidates(_choice,ModeDraft.SaveForMode(_available,saved),saved);
        LoadDraft(saved);
        _issue.Foreground=Theme.Positive;
        _issue.Text=$"Saved {saved.Name} for {_choice}. Hardware settings haven’t changed.";
    }

    private void Update()
    {
        Plan=new LaptopModePlan(_choice,_draft,_reference,_cap.IsChecked==true);
        _cap.Visibility=Plan.NeedsCap?Visibility.Visible:Visibility.Collapsed;
        _cap.Content=Label($"Saved {_draft?.Sustained} / {_draft?.Boost} W exceeds 30 W. Cap once to apply, or edit the sliders to save lower limits.",13);
        _sync=true;
        void Metric(Slider slider,TextBlock caption,int? n,int fallback)
        {
            slider.Value=Math.Clamp(n??fallback,15,30);
            caption.Text=n is int watts?$"{watts} W":"Auto";
            slider.ToolTip="15–30 W. Adjust either slider to set a power pair.";
        }
        Metric(_watts,_wattsLabel,Plan.Watts,20);
        Metric(_boost,_boostLabel,Plan.Boost,25);
        _sync=false;
        UpdateGraph();
        _note.Text="Temperatures are fixed by ASUS. Fan duty stays above the firmware minimum and cannot decrease as temperature rises. Save stores this mode locally. Apply sends the displayed settings once.";
        var error=Plan.Problem(_report,_reference);
        _issue.Foreground=error==null?Theme.Muted:Theme.Warning;
        _issue.Text=error??(Plan.Overrides?"Applying can leave earlier changes in place if a later step fails.":"ASUS defaults only. Drag a fan point or change power to create a profile.");
        _apply.IsEnabled=error==null;
        _apply.Content=Plan.Overrides?"Apply once":"Apply defaults";
        _save.Content=$"Save {_choice}";
        _save.IsEnabled=_saveProfile!=null && _draft!=null && _dirty && _draft.Valid;
        _reset.IsEnabled=_dirty || _cap.IsChecked==true;
        if(_dirty && _draft!=null && Plan.NeedsCap && Plan.Cap)
            _issue.Text="The cap applies once. Saving keeps the original power pair. Move a slider to save lower limits.";
    }

    private void UpdateGraph()
    {
        var cpu=Plan.Cpu??_reference.Cpu;
        var gpu=Plan.Gpu??_reference.Gpu;
        _cpu.IsEnabled=cpu!=null;_gpu.IsEnabled=gpu!=null;
        if(cpu==null)_editingGpu=true;
        if(gpu==null)_editingGpu=false;
        foreach(var button in new[]{_cpu,_gpu})
        {
            bool active=button.IsEnabled && (button==_gpu)==_editingGpu;
            button.Background=active?Theme.Accent:Theme.Soft;
            button.Foreground=active?Theme.AccentInk:Theme.Ink;
            AutomationProperties.SetItemStatus(button,active?"Selected":"");
        }
        string Points(byte[]? t)=>t==null?"Unavailable":string.Join("    ",Enumerable.Range(0,8)
            .DistinctBy(i=>t[i]).Select(i=>$"{t[i]}°  {t[i+8]}%"));
        _cpuValues.Text=Points(cpu);_gpuValues.Text=Points(gpu);
        _graph.Display(cpu,gpu,_editingGpu);
    }
}
