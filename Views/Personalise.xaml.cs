using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Daybreak;

internal sealed partial class Personalise : Window
{
    private readonly bool _shell;
    private readonly Func<DesktopPreferences, string?> _apply;
    private readonly Action _gallery;
    private string _device = DesktopPreferences.Primary;
    private string _workspace = "";
    private int _ticket;
    private readonly Border _preview = new() { Height = 118, CornerRadius = new(9), Margin = new(0,10,0,8) };
    private readonly TextBlock _caption = new() { Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _mini = new() { Background = Theme.Bar, Padding = new(12,0,12,0) };
    private readonly Border _barPreview = new() { Height = 156, CornerRadius = new(9), Margin = new(0,8,0,16) };
    private readonly Dictionary<string,Button> _keys = [];
    private readonly Button _inherit;
    private readonly TextBox _imagePath = new() { MaxLength = 1024, Background = Theme.Soft, Foreground = Theme.Ink,
        CaretBrush = Theme.Ink, BorderBrush = Theme.Line, Padding = new(6), Margin = new(0,6,0,0) };
    private readonly ResourceDictionary _styles = new() { Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
    internal DesktopPreferences Draft { get; private set; }
    internal string ShellWorkspace => _workspace;
    internal CheckBox Icons { get; }
    internal CheckBox? Enable { get; }
    internal CheckBox AutoHide { get; }
    internal UniformGrid Edges { get; }
    internal UniformGrid Sizes { get; }

    internal Personalise(bool shell, Window? owner, string? workspace, bool privacy,
        Func<DesktopPreferences,string?> apply, Action gallery)
    {
        InitializeComponent();
        _shell = shell;
        _apply = apply;
        _gallery = gallery;
        var source = shell ? DesktopPreferences.Shell : DesktopPreferences.Current;
        Draft = source with { Shortcuts = new(source.Shortcuts) };
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        MinHeight = Math.Min(MinHeight, Height);
        MinWidth = Math.Min(MinWidth, Width);
        Mode.Text = shell ? "Shell  ·  This session" : "Command Centre";
        Message(privacy ? "Private display hides desktop files." :
            shell ? "Changes last until you close the shell." : "Saved on this PC. Windows settings stay as they are.");
        Choices(["Desktop","Taskbar","Widgets","Shortcuts"], "Desktop", name =>
        {
            foreach (FrameworkElement section in Sections.Children)
                section.Visibility = section == (name switch
                {
                    "Desktop" => DesktopSection, "Taskbar" => BarSection, "Widgets" => WidgetSection, _ => KeysSection
                }) ? Visibility.Visible : Visibility.Collapsed;
            Scroll.ScrollToHome();
        }, Navigation);

        var desktop = Card(DesktopSection);
        if (!shell) Enable = Toggle(desktop, "Use the Daybreak desktop", Draft.Enabled, v => Draft = Draft with { Enabled = v });
        Icons = Toggle(desktop, "Show Desktop files, folders and shortcuts", Draft.Icons, v => Draft = Draft with { Icons = v });
        Icons.IsEnabled = shell || Draft.Enabled;
        if (Enable != null)
        {
            Enable.Checked += (_,_) => Icons.IsEnabled = true;
            Enable.Unchecked += (_,_) => Icons.IsEnabled = false;
        }
        desktop.Children.Add(Hint(shell ? "Desktop items open in Daybreak Files. Shortcuts cannot launch external apps here." :
            "Turn this off to reveal Explorer’s desktop. Your files stay in their original folders."));
        var wall = Card(DesktopSection, "Wallpaper");
        var targets = new UniformGrid { Rows = 1 };
        wall.Children.Add(targets);
        var monitors = new Dictionary<string,string> { [DesktopPreferences.Primary] = "Main display" };
        if (!shell || owner is ShellHome { IsTrialDesktop: true })
            foreach (var display in Forms.Screen.AllScreens.Where(s => !s.Primary))
                monitors[display.DeviceName] = $"Display {monitors.Count+1}  ·  {display.Bounds.Width} × {display.Bounds.Height}";
        var scopes = new Dictionary<string,string> { [""] = shell ? "Default" : "All workspaces" };
        if (shell)
        {
            scopes["dde87ef0-497a-4345-97a0-724cceb33410"] = "Focus";
            scopes["dd6b986b-b482-42ec-b316-c6bd732d5dc7"] = "Personal";
        }
        else if (!privacy)
        {
            try { foreach (var item in WorkspaceStore.Load(Profile.Folder).Items) scopes[item.Id] = item.Name; }
            catch (Exception e) when (FilesWindow.Expected(e) || e is JsonException)
            { Message("Couldn’t load saved workspaces.", true); }
        }
        _workspace = scopes.ContainsKey(workspace ?? "") ? workspace ?? "" : "";
        targets.Children.Add(Selector("Display", monitors, _device, v => { _device = v; RefreshPicture(); }));
        targets.Children.Add(Selector(shell ? "Session workspace" : "Workspace", scopes, _workspace, v => { _workspace = v; RefreshPicture(); }));
        _preview.Child = new Border { Background = new SolidColorBrush(Color.FromArgb(190,16,26,35)), Margin = new(9),
            Padding = new(9,4,9,4), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new(6), Child = _caption };
        wall.Children.Add(_preview);
        var swatches = new UniformGrid { Rows = 1, Margin = new(-3,0,-3,8) };
        wall.Children.Add(swatches);
        foreach (string name in new[] { "Sunrise","Dusk","Forest","Ocean" })
        {
            var label = new StackPanel();
            label.Children.Add(new Border { Background = DesktopBackdrop.BuiltIn(name), Height = 24, CornerRadius = new(5) });
            label.Children.Add(new TextBlock { Text = name, FontSize = 12, TextAlignment = TextAlignment.Center, Margin = new(0,3,0,0) });
            var b = Command(name, () => SetPicture(name));
            b.Content = label; b.Margin = new(3,0,3,0); b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new(5); swatches.Children.Add(b);
        }
        var actions = new DockPanel();
        var browse = Command(shell ? "Use local path" : "Choose picture…", ChoosePicture);
        DockPanel.SetDock(browse, Dock.Right); actions.Children.Add(browse);
        _inherit = Command("Use default", () => SetPicture(null));
        _inherit.HorizontalAlignment = HorizontalAlignment.Left;
        actions.Children.Add(_inherit);
        wall.Children.Add(actions);
        if (shell)
        {
            AutomationProperties.SetName(_imagePath,"Local picture path");
            wall.Children.Add(_imagePath);
        }
        wall.Children.Add(Hint(shell ? "Paste a local JPG or PNG path, up to 16 MiB. Apply switches the session workspace." :
            "Choose a local JPG or PNG up to 16 MiB. A workspace picture appears when you restore that workspace."));
        var bar = Card(BarSection,"Daybreak taskbar");
        _mini.Child = new TextBlock { Text = "\uE8A9      \uE8B7      \uE721      \uE7F4", FontFamily = new("Segoe MDL2 Assets"),
            Foreground = Theme.BarAccent, VerticalAlignment = VerticalAlignment.Center };
        _barPreview.Child = _mini;
        bar.Children.Add(_barPreview);
        bar.Children.Add(Hint("Position"));
        Edges = Choices(["Bottom","Top"], Draft.BarTop ? "Top" : "Bottom", s =>
        { Draft = Draft with { BarTop = s == "Top" }; PaintBar(); });
        bar.Children.Add(Edges);
        bar.Children.Add(Hint("Size"));
        Sizes = Choices(["Compact","Standard","Large"], Draft.BarSize, s =>
        { Draft = Draft with { BarSize = s }; PaintBar(); });
        bar.Children.Add(Sizes);
        AutoHide = Toggle(bar, "Automatically hide the Daybreak taskbar", Draft.BarAutoHide,
            v => { Draft = Draft with { BarAutoHide = v }; PaintBar(); });
        bar.Children.Add(Hint(shell ? "Move to the chosen edge to reveal the taskbar. The return button stays available." :
            "Move to the chosen edge to reveal the bar. These options apply when the Daybreak taskbar is on. The sidebar has its own settings."));
        RefreshPicture();
        var widgets = Card(WidgetSection,"Desktop widgets");
        widgets.Children.Add(Hint(shell ? "Choose what appears beside your desktop icons." :
            "My Attention has separate visibility settings in Command Centre."));
        var grid = new UniformGrid { Columns = 2, Margin = new(0,8,0,0) };
        widgets.Children.Add(grid);
        var titles = new Dictionary<string,string> { ["Heading"]="Day heading", ["MeterTile"]="System meters" };
        titles["CalendarTile"]="Calendar"; titles["WeatherPanel"]="Weather"; titles["NoteTile"]="Notes"; titles["ReminderTile"]="Reminders";
        if (shell) { titles["Clock"]="Clock and date"; titles["ShellAttention"]="My Attention"; }
        foreach (var (name,title) in titles)
            Toggle(grid, title, !Draft.Hidden.Contains(name), v => Draft = Draft with
            { Hidden = v ? Draft.Hidden.Where(h => h != name).ToArray() : [..Draft.Hidden, name] });
        if (shell) widgets.Children.Add(Command("Reset widget positions", () =>
        {
            Draft=Draft with { ShellTiles=null };
            Message("Apply to reset desktop widget positions.");
        }));
        var extra = Card(WidgetSection, "Widget gallery");
        extra.Children.Add(Hint("Add a focus timer, clock or local JSON widget. The gallery saves its own changes."));
        var open = Command("Open widget gallery", _gallery);
        open.HorizontalAlignment = HorizontalAlignment.Left; open.Margin = new(0,12,0,4);
        extra.Children.Add(open);
        BuildKeys();
    }

    private void BuildKeys()
    {
        var panel = Card(KeysSection,"Keyboard shortcuts");
        panel.Children.Add(Hint(_shell ? "These work while the shell or a built-in tool has focus. Recovery shortcuts stay available." :
            "Custom keys work while Command Centre is running. Keys already in use stay with their current app."));
        var actions = new Dictionary<string,string> { ["search"]="Start", ["daybreak-files"]="Daybreak Files", ["activity"]="Agent Activity", ["sessions"]="Sessions",
            ["note"]=_shell ? "Scratchpad" : "Notes", ["personalise"]="Personalise", ["gallery"]="Widget gallery" };
        if (_shell) { actions["calc"]="Calculator"; actions["monitor"]="Performance"; actions["controls"]="Control Centre";
            actions["attention"]="My Attention"; actions["project-centre"]="Project Centre"; }
        else { actions["attention"]="My Attention"; actions["project-centre"]="Project Centre"; actions["controls"]="Control Centre"; }
        var options = new Dictionary<string,string> { [""]="Off" };
        foreach (char key in DesktopPreferences.Letters) options[key.ToString()] = "Ctrl+Alt+" + key;
        foreach (var (action,title) in actions)
        {
            var row = new DockPanel { Margin = new(0,6,0,0) };
            var button = Picker(title,options,Draft.Shortcuts.GetValueOrDefault(action,""), v =>
            {
                if (v == "") Draft.Shortcuts.Remove(action);
                else Draft.Shortcuts[action] = v;
                Message(Draft.Valid ? "Apply to save these shortcuts." : "Choose a different key for each action.", !Draft.Valid);
            });
            button.Width = 168;
            _keys.Add(action,button);
            DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
        }
        var clear = Command("Clear custom shortcuts", () =>
        {
            Draft.Shortcuts.Clear();
            foreach (var pair in _keys) Label(pair.Value, actions[pair.Key], "Off");
            Message("Apply to clear your shortcuts.");
        });
        clear.HorizontalAlignment = HorizontalAlignment.Left; clear.Margin = new(0,9,0,3);
        panel.Children.Add(clear);
    }

    private void PaintBar()
    {
        _mini.VerticalAlignment = Draft.BarTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _mini.Height = Draft.BarAutoHide ? 5 : Draft.BarSize switch { "Compact" => 24, "Large" => 40, _ => 32 };
        _mini.Child.Visibility = Draft.BarAutoHide ? Visibility.Hidden : Visibility.Visible;
    }

    private async void ChoosePicture()
    {
        string path;
        if (_shell) path = _imagePath.Text.Trim().Trim('"');
        else
        {
            var pick = new Microsoft.Win32.OpenFileDialog { Filter = "Local pictures|*.png;*.jpg;*.jpeg",
                Title = "Choose a desktop picture", CheckFileExists = true, DereferenceLinks = false };
            if (pick.ShowDialog(this) != true) return;
            path = pick.FileName;
        }
        int ticket = ++_ticket;
        Message("Checking the picture…");
        var brush = await DesktopBackdrop.Picture(path, 1080);
        if (ticket != _ticket || !IsVisible) return;
        if (brush == null) { Message("Choose an available local JPG or PNG up to 16 MiB.",true); return; }
        SetPicture(path);
    }

    private void SetPicture(string? name)
    {
        Draft = Draft.WithPicture(_device, _workspace, name);
        if (Enable != null && name != null) Enable.IsChecked = true;
        Message("Apply to use your changes.");
        RefreshPicture();
    }

    private async void RefreshPicture()
    {
        int ticket = ++_ticket;
        var picture = Draft.Picture(_device, _workspace);
        bool inherited = _workspace != "" && !Draft.Pictures.Any(p => p.Display == _device && p.Workspace == _workspace);
        _inherit.IsEnabled = !inherited && (_workspace != "" || picture != "Sunrise");
        _imagePath.Text = DesktopPicture.BuiltIn(picture) ? "" : picture;
        _caption.Text = Path.GetFileName(picture) + (inherited ? "  ·  Default" : "");
        var brush = await DesktopBackdrop.Picture(picture,1080);
        if (ticket != _ticket) return;
        _preview.Background = _barPreview.Background = brush ?? DesktopBackdrop.BuiltIn("Sunrise");
        if (brush == null) _caption.Text = "Picture unavailable  ·  Using Sunrise";
    }

    private void ApplyClick(object sender,RoutedEventArgs e)
    {
        if (!Draft.Valid) { Message("Check duplicate keys and picture limits.",true); return; }
        if (_apply(Draft) is { } error) { Message(error,true); return; }
        DialogResult = true;
    }

    private void Message(string text,bool error = false)
    {
        Feedback.Text = text;
        Feedback.Foreground = error ? Theme.Warning : Theme.Muted;
    }

    private UniformGrid Choices(string[] options,string initial,Action<string> change,UniformGrid? existing = null)
    {
        var grid = existing ?? new UniformGrid { Rows=1, Margin=new(0,6,0,12), Background=Theme.Soft };
        foreach (string text in options)
        {
            var option = new RadioButton { Content=text, Style=(Style)FindResource("Choice") };
            option.Checked += (_,_) => change(text);
            grid.Children.Add(option);
            if (text == initial) option.IsChecked = true;
        }
        return grid;
    }

    private static CheckBox Toggle(Panel panel,string caption,bool value,Action<bool> changed)
    {
        var option = new CheckBox { Content=caption, IsChecked=value };
        option.Checked += (_,_) => changed(true);
        option.Unchecked += (_,_) => changed(false);
        panel.Children.Add(option);
        return option;
    }

    private StackPanel Selector(string title,Dictionary<string,string> names,string key,Action<string> select)
    {
        var stack = new StackPanel { Margin=new(0,0,6,0) };
        stack.Children.Add(Hint(title));
        stack.Children.Add(Picker(title,names,key,select));
        return stack;
    }

    private static void Label(Button button,string title,string text)
    {
        var row = new DockPanel();
        var arrow = new TextBlock { FontFamily = new("Segoe MDL2 Assets"), Text="\uE70D", VerticalAlignment=VerticalAlignment.Center,FontSize=11 };
        DockPanel.SetDock(arrow,Dock.Right);
        row.Children.Add(arrow);
        row.Children.Add(new TextBlock { Text=text, TextTrimming=TextTrimming.CharacterEllipsis, Margin=new(0,0,8,0) });
        button.Content = row;
        AutomationProperties.SetName(button,title+" · "+text);
    }

    private Button Picker(string title,Dictionary<string,string> items,string initial,Action<string> change)
    {
        var menu = new ContextMenu { Style=(Style)_styles["JumpMenu"],MaxHeight=270 };
        var button = Command(title, () => menu.IsOpen = true);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        Label(button,title,items[initial]);
        foreach (var (key,text) in items)
        {
            var item = new MenuItem { Style = (Style)_styles["JumpCommand"], Header = text.Replace("_","__") };
            item.Click += (_,_) => { Label(button,title,text); change(key); };
            menu.Items.Add(item);
        }
        return button;
    }

    private Button Command(string name,Action click)
    {
        var button = new Button { Style=(Style)FindResource("Pill"),Content=name,Padding=new(12,7,12,7) };
        AutomationProperties.SetName(button,name);
        button.Click += (_,_) => click();
        return button;
    }

    private TextBlock Hint(string text) => new() { Text=text,Style=(Style)FindResource("Help"),Margin=new(0,3,0,3) };
    private static StackPanel Card(Panel parent,string? title = null)
    {
        var panel = new StackPanel();
        parent.Children.Add(new Border { Background=Theme.Card,BorderBrush=Theme.Line,BorderThickness=new(1),
            CornerRadius=new(12),Padding=new(17,12,17,12),Margin=new(0,0,0,12),Child=panel });
        if (title != null) panel.Children.Add(new TextBlock { Text=title,FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,6) });
        return panel;
    }
}
