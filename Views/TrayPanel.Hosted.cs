using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class TrayPanel
{
    private readonly DispatcherTimer _iconTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private int _revision = -1;
    private bool _subscribed;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NativeTrayHost,TrayOrder> TrayOrders=new();
    private sealed class TrayOrder
    {
        internal readonly System.Collections.Generic.List<long> Order=[];
        internal readonly System.Collections.Generic.HashSet<long> Hidden=[];
        internal TrayApp[] Apply(TrayApp[] rows)
        {
            var lookup=rows.ToDictionary(x=>x.Registration);
            Order.RemoveAll(id=>!lookup.ContainsKey(id));
            Hidden.RemoveWhere(id=>!lookup.ContainsKey(id));
            foreach(var row in rows)if(!Order.Contains(row.Registration))Order.Add(row.Registration);
            return Order.Where(id=>!Hidden.Contains(id)).Select(id=>lookup[id]).ToArray();
        }
    }
    private void OrganiseTray(object sender,RoutedEventArgs e)
    {
        if(_session.Private() || _session.NativeIcons is not {} host)return;
        var state=TrayOrders.GetOrCreateValue(host);
        var rows=host.Snapshot();state.Apply(rows);
        var menu=new ContextMenu{PlacementTarget=ArrangeIcons,Background=Theme.Card,Foreground=Theme.Ink};
        void Paint(){HostedIcons.Children.Clear();_revision=-1;RefreshHosted();}
        foreach(var id in state.Order.ToArray())
        {
            var row=rows.First(a=>a.Registration==id);
            bool hidden=state.Hidden.Contains(id);
            var parent=new MenuItem{Header=(hidden?"Hidden · ":"")+(string.IsNullOrWhiteSpace(row.Name)?"Tray app "+row.Process:row.Name)};
            var visibility=new MenuItem{Header=hidden?"Show":"Hide"};
            visibility.Click+=(_,_)=>{if(hidden)state.Hidden.Remove(id);else state.Hidden.Add(id);Paint();};
            parent.Items.Add(visibility);
            foreach(int direction in new[]{-1,1})
            {
                int to=state.Order.IndexOf(id)+direction;
                if(to<0 || to>=state.Order.Count)continue;
                var move=new MenuItem{Header=direction<0?"Move earlier":"Move later"};
                move.Click+=(_,_)=>{
                    if(!state.Order.Remove(id))return;
                    state.Order.Insert(Math.Clamp(to,0,state.Order.Count),id);Paint();
                };
                parent.Items.Add(move);
            }
            menu.Items.Add(parent);
        }
        var reset=new MenuItem{Header="Reset tray layout"};
        reset.Click+=(_,_)=>{state.Order.Clear();state.Hidden.Clear();Paint();};
        menu.Items.Add(reset);menu.IsOpen=true;
    }
    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (!_session.Shell) _session.Run("restore-windows-taskbar");
    }

    private void ReloadClick(object sender, RoutedEventArgs e)
    {
        if (_closed || _session.Private() || _session.NativeIcons is not { Running: true } host) return;
        host.RequestRefresh();
        Feedback.Text = _session.Shell ? "Requesting tray icons. If one stays missing, reopen that app." :
            "Requesting tray icons. If one stays missing, restore the Windows taskbar.";
    }

    private void RefreshHosted()
    {
        if (_closed || _session.NativeIcons is not { } host || ShowingAlerts) return;
        if (!_subscribed)
        {
            RestoreTaskbar.Visibility = _session.Shell ? Visibility.Collapsed : Visibility.Visible;
            _iconTimer.Tick += (_, _) => RefreshHosted();
            _subscribed = true;
        }
        int revision = _session.Private() ? -2 : host.Revision;
        if (_revision == revision) return;
        _revision = revision;
        ReloadIcons.Visibility = revision == -2 ? Visibility.Collapsed : Visibility.Visible;
        ArrangeIcons.Visibility=ReloadIcons.Visibility;
        var order=TrayOrders.GetOrCreateValue(host);
        var icons=revision == -2 ? [] : host.Snapshot();
        SyncIcons(host,order.Apply(icons));
        TrayCount.Text = HostedIcons.Children.Count == 0 ? "Tray apps" : $"Tray apps  ·  {HostedIcons.Children.Count}";
        TrayHint.Text = revision!=-2 && order.Hidden.Count>0 ? "Use Organise tray icons to show hidden apps." : revision == -2 ? "Tray apps are hidden in private display." :
            _session.Shell ? "No tray apps have registered yet. Refresh the icons or reopen the app." :
            "No apps have registered yet. Refresh the icons or choose Restore taskbar to use Windows.";
        TrayHint.Visibility = HostedIcons.Children.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // An animated icon can change several times a second. Reuse the controls
    // for live registrations so focus, pointer capture and double clicks survive.
    private void SyncIcons(NativeTrayHost host, TrayApp[] rows)
    {
        var live = rows.Select(a => a.Registration).ToHashSet();
        for (int i = HostedIcons.Children.Count - 1; i >= 0; i--)
            if (HostedIcons.Children[i] is Button { Tag: TrayApp app } && !live.Contains(app.Registration))
                HostedIcons.Children.RemoveAt(i);
        if(HostedIcons.Children.OfType<Button>().Where((b,i)=>i>=rows.Length || b.Tag is not TrayApp a || a.Registration!=rows[i].Registration).Any())
            HostedIcons.Children.Clear();
        for (int i = 0; i < rows.Length; i++)
        {
            var app = rows[i];
            if (i == HostedIcons.Children.Count ||
                ((Button)HostedIcons.Children[i]).Tag is not TrayApp old || old.Registration != app.Registration)
                HostedIcons.Children.Insert(i, IconButton(host));
            var button = (Button)HostedIcons.Children[i];
            if (ReferenceEquals(button.Tag, app)) continue;
            button.Tag = app;
            button.IsEnabled = app.Callback != 0;
            string title = string.IsNullOrWhiteSpace(app.Name) ? $"Tray app · {app.Process}" : app.Name;
            if (!Equals(button.ToolTip, title))
            {
                button.ToolTip = title;
                AutomationProperties.SetName(button, title);
            }
            if (app.Image != null)
            {
                if (button.Content is Image image) image.Source = app.Image;
                else button.Content = new Image { Source = app.Image, Width = 21, Height = 21 };
            }
            else if (button.Content is not TextBlock)
                button.Content = new TextBlock { Text = "•", FontSize = 18, Foreground = Theme.Accent };
        }
    }

    private Button IconButton(NativeTrayHost host)
    {
        var button = new Button
        {
            Style = (Style)FindResource("Flat"), Background = Theme.Soft, Width = 46, Height = 42,
            Margin = new Thickness(3), HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetHelpText(button, "Click to open. Right-click or press Shift+F10 for the app menu.");
        void Send(bool menu, bool twice = false, bool keyboard = false)
        {
            if (_closed || _session.Private() || _session.NativeIcons != host ||
                !button.IsVisible || button.Tag is not TrayApp app) return;
            Point point = button.PointToScreen(keyboard ? new Point() : new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            if (!host.Invoke(app, (int)point.X, (int)point.Y, menu, twice, keyboard))
            {
                Feedback.Text = "The tray icon changed or its app closed. Try again.";
                return;
            }
            if (menu) Close();
        }
        button.Click += (_, _) => Send(false);
        button.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) { e.Handled = true; Send(false, true); }
        };
        button.MouseRightButtonUp += (_, e) => { e.Handled = true; Send(true); };
        button.PreviewKeyDown += (_, e) =>
        {
            bool menu = e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);
            if (!menu && (e.Key is not (Key.Space or Key.Enter) || Keyboard.Modifiers != ModifierKeys.None)) return;
            e.Handled = true;
            if (!e.IsRepeat) Send(menu, keyboard: true);
        };
        return button;
    }
}
