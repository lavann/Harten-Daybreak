using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private ToolKeyboard? _keyboard;

    private Window CreateShellKeyboard()
    {
        var keyboard = new ToolKeyboard(this);
        _keyboard = keyboard;
        foreach (var tool in _tools.Values) BindKeyboardTarget(tool);
        keyboard.Closed += (_, _) => { if (_keyboard == keyboard) ReleaseShellKeyboard(); };
        return keyboard;
    }

    // Listen only while our own keyboard is open. A click inside a field,
    // or explicit selection in the accessible picker, chooses the destination.
    // No keyboard hook, simulated input or clipboard access is involved.
    private void BindKeyboardTarget(Window tool)
    {
        if (_keyboard == null || tool == _keyboard) return;
        tool.PreviewMouseUp += ChooseKeyboardTarget;
        tool.Closed += ForgetKeyboardOwner;
    }

    private void ChooseKeyboardTarget(object sender, MouseButtonEventArgs e)
    {
        if (_keyboard is not { IsVisible:true } keyboard || e.ChangedButton != MouseButton.Left ||
            Keyboard.FocusedElement is not TextBox { IsMouseOver:true } field || Window.GetWindow(field) != sender) return;
        keyboard.Choose(field);
        // Keep the keyboard above this editor without stealing its focus or
        // making the keyboard permanently topmost over other applications.
        keyboard.Dispatcher.InvokeAsync(() =>
        {
            if (_keyboard == keyboard && keyboard.IsVisible && keyboard.Target == field && !_closing)
            {
                keyboard.Topmost = true;
                keyboard.Topmost = false;
            }
        }, DispatcherPriority.Background);
    }

    private void ForgetKeyboardOwner(object? sender, EventArgs args)
    {
        if (sender is not Window tool) return;
        tool.PreviewMouseUp -= ChooseKeyboardTarget;
        tool.Closed -= ForgetKeyboardOwner;
        if (_keyboard?.Target == null || Window.GetWindow(_keyboard.Target) == tool) ClearKeyboardTarget();
    }

    private void ClearKeyboardTarget() => _keyboard?.ClearTarget();

    private void ReleaseShellKeyboard()
    {
        if (_keyboard == null) return;
        ClearKeyboardTarget();
        foreach (var tool in _tools.Values)
        {
            tool.PreviewMouseUp -= ChooseKeyboardTarget;
            tool.Closed -= ForgetKeyboardOwner;
        }
        _keyboard = null;
    }

    private sealed class ToolKeyboard : Window
    {
        private readonly ShellHome _home;
        private readonly TextBlock _status;
        private readonly Button _choose, _enter, _shift, _caps, _disconnect;
        private readonly List<(Button Button,string Normal,string Raised)> _letters = [];
        private readonly List<Button> _keys = [];
        private WeakReference<TextBox>? _target;
        private ContextMenu? _picker;
        private bool _capital, _raised;

        internal ToolKeyboard(ShellHome home)
        {
            _home = home;
            Title = "On-screen keyboard · Daybreak Shell";
            FontFamily = new("Segoe UI");
            Background = Theme.Surface;
            Foreground = Theme.Ink;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            MinWidth = 410;
            MinHeight = 245;
            Width = 836;
            Height = 416;

            var root = new DockPanel { Background=Theme.Surface, Margin=new Thickness(12,10,12,12) };
            Content = root;
            _status = new TextBlock { FontSize=13, TextWrapping=TextWrapping.Wrap,
                Foreground=Theme.Muted, Margin=new Thickness(4,0,4,7), VerticalAlignment=VerticalAlignment.Center };
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            DockPanel.SetDock(_status,Dock.Top);
            root.Children.Add(_status);
            var header = new DockPanel { Margin=new Thickness(3,0,3,8) };
            DockPanel.SetDock(header,Dock.Top);
            root.Children.Add(header);
            var done = Action("Done", "Close on-screen keyboard", Finish);
            _disconnect = Action("Clear target", "Stop editing this field", ClearTarget);
            _choose = Action("Choose field   ▾", "Choose a Daybreak text field", Pick);
            foreach (var button in new[] {done,_disconnect,_choose})
            {
                button.Padding = new Thickness(11,7,11,7);
                DockPanel.SetDock(button,Dock.Right);
                header.Children.Add(button);
            }

            var keys = new UniformGrid { Rows=5, Columns=1, MinHeight=217, MinWidth=478 };
            root.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=keys, Focusable=false });
            KeyboardNavigation.SetDirectionalNavigation(keys,KeyboardNavigationMode.Cycle);
            Grid Row()
            {
                var row=new Grid();
                keys.Children.Add(row);
                return row;
            }
            Button Add(Grid row, Button button, double width=1)
            {
                Grid.SetColumn(button,row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
                row.Children.Add(button);
                _keys.Add(button);
                return button;
            }
            void Type(Grid row,string normal,string raised)
            {
                for(int i=0;i<normal.Length;i++)
                {
                    string plain=normal[i].ToString(), other=raised[i].ToString();
                    var key=Action(plain,plain,()=>Edit("type",Character(plain,other)));
                    key.Background=Theme.Card;
                    key.FontSize=17;
                    _letters.Add((Add(row,key),plain,other));
                }
            }
            var digits=Row();
            Type(digits,"1234567890-=","!@#$%^&*()_+");
            Add(digits,Action("⌫","Backspace",()=>Edit("back")),1.7);
            var top=Row();
            Type(top,"qwertyuiop[]\\","QWERTYUIOP{}|");
            var middle=Row();
            _caps=Add(middle,Action("Caps","Caps Lock",()=>{_capital=!_capital; Paint();}),1.55);
            Type(middle,"asdfghjkl;'","ASDFGHJKL:\"");
            _enter=Add(middle,Action("↵","Enter a new line",()=>Edit("type",Environment.NewLine)),1.6);
            var bottom=Row();
            _shift=Add(bottom,Action("Shift","Shift",()=>{_raised=!_raised; Paint();}),1.75);
            AutomationProperties.SetHelpText(_shift,"Apply to the next character.");
            Type(bottom,"zxcvbnm,./","ZXCVBNM<>?");
            Add(bottom,Action("Del","Delete next character",()=>Edit("delete")),1.5);
            var last=Row();
            Type(last,"`","~");
            Add(last,Action("Home","Move to start",()=>Edit("home")),1.6);
            Add(last,Action("←","Move left",()=>Edit("left")),1.2);
            Add(last,Action("Space","Space",()=>Edit("type"," ")),5);
            Add(last,Action("→","Move right",()=>Edit("right")),1.2);
            Add(last,Action("End","Move to end",()=>Edit("end")),1.6);
            IsVisibleChanged+=(_,_)=>{ if(!IsVisible) ClearTarget(); };
            SizeChanged+=(_,_)=>_disconnect.Visibility=ActualWidth<516 ? Visibility.Collapsed : Visibility.Visible;
            ClearTarget();
        }

        private Button Action(string label,string name,Action run)
        {
            var button = new Button { Content=label, Style=(Style)FindResource("Pill"), ToolTip=name,
                Background=Theme.Soft, Padding=new Thickness(2), Margin=new Thickness(2), FontSize=14 };
            AutomationProperties.SetName(button,name);
            button.Click+=(_,_)=>run();
            return button;
        }

        private bool Allowed(TextBox field, out string description)
        {
            description="";
            if (_home._closing || _home._keyboard!=this || field.GetType()!=typeof(TextBox) ||
                !field.IsLoaded || !field.IsVisible || !field.IsEnabled || field.IsReadOnly ||
                Window.GetWindow(field) is not { IsVisible:true, IsEnabled:true } owner ||
                owner.WindowState==WindowState.Minimized || owner==this) return false;
            foreach(var (key,tool) in _home._tools)
                if (tool==owner)
                {
                    // Never show text, prompt values or arbitrary control labels.
                    description=ToolName(key);
                    return true;
                }
            return false;
        }

        internal TextBox? Target => _target!=null && _target.TryGetTarget(out var box) && Allowed(box,out _) ? box : null;

        internal bool Choose(TextBox field)
        {
            if (!Allowed(field,out string label)) return false;
            ClearTarget();
            _target=new(field);
            field.IsVisibleChanged+=FieldChanged;
            field.IsEnabledChanged+=FieldChanged;
            field.Unloaded+=FieldGone;
            _status.Text="Editing "+label+"   ·   Only this Daybreak field receives text.";
            _status.Foreground=Theme.Muted;
            _choose.Content=label+"   ▾";
            Paint();
            return true;
        }

        private void FieldChanged(object sender,DependencyPropertyChangedEventArgs args)
        {
            if (Target==null) ClearTarget();
        }
        private void FieldGone(object sender,RoutedEventArgs args) => ClearTarget();

        internal void ClearTarget()
        {
            if(_target!=null && _target.TryGetTarget(out var box))
            {
                box.IsVisibleChanged-=FieldChanged;
                box.IsEnabledChanged-=FieldChanged;
                box.Unloaded-=FieldGone;
            }
            if(_picker!=null) _picker.IsOpen=false;
            _target=null;
            _raised=_capital=false;
            _status.Text="Tap an editable text field in a Daybreak tool or choose one below.";
            _status.Foreground=Theme.Muted;
            _choose.Content="Choose field   ▾";
            Paint();
        }

        private static IEnumerable<TextBox> Inputs(DependencyObject root)
        {
            if(root is TextBox field) { yield return field; yield break; }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Inputs(VisualTreeHelper.GetChild(root,i))) yield return child;
        }

        private void Pick()
        {
            var styles = new ResourceDictionary { Source=new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
            var menu=_picker=new ContextMenu { Style=(Style)styles["JumpMenu"],
                PlacementTarget=_choose, Placement=PlacementMode.Bottom, MaxHeight=285 };
            foreach(var owner in _home._tools.Values.Where(w=>w!=this && w.IsVisible))
            {
                var fields=Inputs(owner).Where(f=>Allowed(f,out _)).Take(24).ToArray();
                int position=0;
                foreach(var field in fields)
                {
                    if(!Allowed(field,out string label)) continue;
                    position++;
                    var item=new MenuItem { Style=(Style)styles["JumpCommand"],
                        Header=fields.Length>1 ? label+" · Field "+position : label };
                    item.Click+=(_,_)=>Choose(field);
                    menu.Items.Add(item);
                }
            }
            if(menu.Items.Count==0)
            {
                _picker=null;
                _status.Text="Open Scratchpad, Notes or another editable Daybreak field first.";
                return;
            }
            menu.Closed+=(_,_)=>{ if(_picker==menu) _picker=null; };
            menu.IsOpen=true;
        }

        private string Character(string plain,string shifted) =>
            (char.IsLetter(plain[0]) ? _capital^_raised : _raised) ? shifted : plain;

        private void Paint()
        {
            var field=Target;
            foreach(var key in _keys) key.IsEnabled=field!=null;
            _disconnect.IsEnabled=field!=null;
            _enter.IsEnabled=field?.AcceptsReturn==true;
            foreach(var (key,text,upper) in _letters)
            {
                string value=Character(text,upper);
                key.Content=new TextBlock {Text=value};
                AutomationProperties.SetName(key,value);
                key.ToolTip=value;
            }
            void Set(Button button,bool on)
            {
                button.Foreground=on?Theme.AccentInk:Theme.Ink;
                button.Background=on?Theme.Accent:Theme.Soft;
                AutomationProperties.SetItemStatus(button,on?"On":"Off");
            }
            Set(_shift,_raised);Set(_caps,_capital);
        }

        private void Finish()
        {
            var field=Target;
            Close();
            if(field!=null && field.IsVisible && field.IsEnabled) field.Focus();
        }

        private void Edit(string action,string value="")
        {
            if(Target is not {} field) { ClearTarget(); return; }
            int start=field.SelectionStart, end=start+field.SelectionLength;
            if(action=="type")
            {
                if(value==Environment.NewLine && !field.AcceptsReturn) return;
                if(field.MaxLength>0 && field.Text.Length-(end-start)+value.Length>field.MaxLength)
                {
                    _status.Text="This field has reached its character limit.";
                    _status.Foreground=Theme.Warning;
                    return;
                }
                field.SelectedText=value;
                field.CaretIndex=Math.Min(field.Text.Length,start+value.Length);
                if(_raised) { _raised=false; Paint(); }
            }
            else if(action=="home") field.CaretIndex=0;
            else if(action=="end") field.CaretIndex=field.Text.Length;
            else
            {
                // Move and delete whole text elements, including CRLF,
                // combining marks and emoji already present in a field.
                var boundaries=StringInfo.ParseCombiningCharacters(field.Text);
                int left=boundaries.LastOrDefault(i=>i<start);
                int right=boundaries.FirstOrDefault(i=>i>end,field.Text.Length);
                if(action=="left") field.CaretIndex=end>start ? start : left;
                else if(action=="right") field.CaretIndex=end>start ? end : right;
                else
                {
                    if(start==end)
                    {
                        if(action=="back") start=left;
                        else if(action=="delete") end=right;
                    }
                    if(end>start) { field.Select(start,end-start);field.SelectedText="";field.CaretIndex=start; }
                }
            }
            if(Target==field)
            {
                int line=field.GetLineIndexFromCharacterIndex(field.CaretIndex);
                if(line>=0 && line<field.LineCount) field.ScrollToLine(line);
                _status.Foreground=Theme.Muted;
                if(Allowed(field,out string label)) _status.Text="Editing "+label+"   ·   Only this Daybreak field receives text.";
            }
        }


        internal void Exercise(TextBox field)
        {
            if(!Choose(field)) throw new InvalidOperationException("Scratchpad entry unavailable.");
            void Hit(string name)
            {
                var key=_keys.Single(b=>AutomationProperties.GetName(b)==name);
                if(!key.IsEnabled) throw new InvalidOperationException("Keyboard key was disabled.");
                key.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Hit("Shift"); Hit("A"); Hit("b"); Hit("Space"); Hit("c"); Hit("Backspace");
            Hit("Enter a new line"); Hit("d");
            if(field.Text!="Ab "+Environment.NewLine+"d")
                throw new InvalidOperationException("Unexpected keyboard output.");
            field.SelectAll();
            Hit("x"); Hit("Move left"); Hit("Delete next character");
            if(field.Text!="") throw new InvalidOperationException("Keyboard selection failed.");
            field.IsReadOnly=true;
            Edit("type","s");
            field.IsReadOnly=false;
            if(field.Text!="" || Target!=null || Choose(new TextBox()))
                throw new InvalidOperationException("Unsupported text field accepted.");
        }

        internal static TextBox TestField(Window window) => Inputs(window).Single();
    }

    internal async Task ExerciseKeyboardAsync()
    {
        if(!_trial || !ShellTrial.Hosted || _closing || Tool("note")!=null || Tool("keyboard")!=null)
            throw new InvalidOperationException("Expected an empty test shell.");
        OpenTool("note");
        await Task.Delay(80);
        if(Tool("note") is not {} note) throw new InvalidOperationException("No test Scratchpad.");
        try
        {
            var field=ToolKeyboard.TestField(note);
            if(field.Text.Length!=0) throw new InvalidOperationException("Not an empty Scratchpad.");
            OpenTool("keyboard");
            await Task.Delay(90);
            if(_keyboard is not { IsVisible:true } keyboard) throw new InvalidOperationException("Keyboard unavailable.");
            keyboard.Exercise(field);
            keyboard.Close();
            if(_keyboard!=null) throw new InvalidOperationException("Keyboard did not detach.");
        }
        finally
        {
            _keyboard?.Close();
            note.Close();
        }
    }
}
