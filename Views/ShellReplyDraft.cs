using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

// A manual handoff only. The editor does not access Codex or a reply queue.
internal sealed class ShellReplyDraft : Window
{
    internal ShellReplyDraft(Window owner,AttentionItem question)
    {
        Owner = owner;
        Title = "Draft reply · My Attention";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(535,SystemParameters.WorkArea.Width);
        Height = Math.Min(460,SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(345,Width);
        MinHeight = Math.Min(310,Height);
        FontSize = 14;
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        var body = new DockPanel { Margin = new Thickness(18) };
        Content = body;
        var header = new TextBlock
        {
            Text = "Draft reply", FontWeight = FontWeights.SemiBold, FontSize = 22, Margin = new Thickness(0,0,0,9)
        };
        DockPanel.SetDock(header,Dock.Top);
        body.Children.Add(header);
        var actions = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
        var cancel = new Button { Style = (Style)FindResource("Pill"),Content = "Cancel", IsCancel = true };
        var copy = new Button { Style = (Style)FindResource("Pill"),Content = "Copy draft",
            Background = Theme.Accent, Foreground = Theme.AccentInk, IsEnabled = false, Margin = new Thickness(8,0,0,0) };
        actions.Children.Add(cancel);
        actions.Children.Add(copy);
        DockPanel.SetDock(actions,Dock.Bottom);
        body.Children.Add(actions);
        var notice = new TextBlock
        {
            Text = "Copying uses the Windows clipboard. Nothing is sent. Closing discards your draft.",
            TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted, Margin = new Thickness(0,10,0,10)
        };
        AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);
        DockPanel.SetDock(notice,Dock.Bottom);
        body.Children.Add(notice);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2,GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3,GridUnitType.Star) });
        grid.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0,0,0,10),
            Content = new TextBlock { Text = question.Agent.Name + "\n" + question.Agent.Summary, TextWrapping = TextWrapping.Wrap }
        });
        var draft = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(9), MaxLength = 4000, BorderBrush = Theme.Line, Background = Theme.Card,
            Foreground = Theme.Ink, CaretBrush = Theme.Ink, IsUndoEnabled = false
        };
        AutomationProperties.SetName(draft,"Draft reply for manual handoff");
        draft.TextChanged += (_,_) => copy.IsEnabled = !string.IsNullOrWhiteSpace(draft.Text);
        Grid.SetRow(draft,1);
        grid.Children.Add(draft);
        body.Children.Add(grid);
        copy.Click += (_,_) =>
        {
            if (!copy.IsEnabled || !IsActive || !owner.IsVisible) return;
            try { Clipboard.SetText(draft.Text); DialogResult=true; }
            catch (ExternalException) { notice.Text="The clipboard is busy. Try again."; }
        };
        Loaded += (_,_) => draft.Focus();
        Closed += (_,_) => draft.Clear();
    }
}
