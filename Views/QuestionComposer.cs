using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class QuestionComposer : Window
{
    private const int Limit = 4000;
    private readonly TextBox _reply = new()
    {
        MaxLength = Limit, AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Background = Brushes.Transparent, Foreground = Theme.Ink, CaretBrush = Theme.Ink, SelectionBrush = Theme.Accent,
        BorderThickness = new Thickness(0), Padding = new Thickness(11, 9, 8, 9), FontSize = 15,
        VerticalContentAlignment = VerticalAlignment.Top, MinLines = 5, MaxLines = 9, TabIndex = 0
    };

    internal string Answer => _reply.Text;

    internal QuestionComposer(Window owner, string agentName, ReplyTarget target, string draft, string deliveryHint)
    {
        Title = "Answer · Harten Daybreak";
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(548, SystemParameters.WorkArea.Width);
        MinWidth = Math.Min(350, Width);
        MaxHeight = SystemParameters.WorkArea.Height;
        MinHeight = Math.Min(446 + 44 * Math.Min(4, target.Options.Length), MaxHeight);
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Foreground = Theme.Ink;
        Background = Theme.Surface;
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        var cancel = new Button
        {
            Content = "Cancel", Style = TryFindResource("Pill") as Style, IsCancel = true, TabIndex = 1
        };
        var send = new Button
        {
            Content = "Send answer", Style = TryFindResource("Pill") as Style, Margin = new Thickness(8, 0, 0, 0),
            Background = Theme.Accent, Foreground = Theme.AccentInk, IsDefault = false, IsEnabled = false, TabIndex = 2
        };
        AutomationProperties.SetHelpText(send, deliveryHint);
        // Enter writes a new line in the editor. Even with focus on Send, require a click or Space.
        send.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) e.Handled = true; };
        send.Click += (_, _) => { if (CanSend()) DialogResult = true; };
        var hint = Label(deliveryHint, Theme.Muted, 13);
        hint.LineHeight = 18;
        hint.Margin = new Thickness(0, 0, 0, 10);
        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Theme.Line, Background = Theme.Card,
            Padding = new Thickness(22, 13, 22, 13),
            Child = new StackPanel { Children = { hint, new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, send }
                }
            } }
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var body = new StackPanel { Margin = new Thickness(22, 16, 22, 19) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly, Content = body
        };
        root.Children.Add(scroll);
        body.Children.Add(Label($"Answer {agentName}", Theme.Ink, 22, true));
        string id = target.ThreadId;
        var thread = Label("Thread " + (id.Length > 14 ? $"{id[..8]}…{id[^4..]}" : id), Theme.Muted, 13);
        thread.ToolTip = id;
        AutomationProperties.SetName(thread, $"Thread {id}");
        thread.Margin = new Thickness(0, 3, 0, 0);
        body.Children.Add(thread);

        // Treat the question and every suggestion as plain text, including markup and underscores.
        var question = Label(target.Title, Theme.Ink, 16, true);
        question.Margin = new Thickness(0, 17, 0, 0);
        question.LineHeight = 23;
        body.Children.Add(question);
        var options = target.Options.Where(option => !string.IsNullOrWhiteSpace(option)).ToArray();
        if (options.Length > 0)
        {
            var caption = Label("Suggested answers", Theme.Muted, 13, true);
            caption.Margin = new Thickness(0, 15, 0, 2);
            body.Children.Add(caption);
            var style = new Style(typeof(Button), TryFindResource("Flat") as Style);
            style.Setters.Add(new Setter(BackgroundProperty, Theme.Card));
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(BackgroundProperty, Theme.Hover));
            style.Triggers.Add(hover);
            foreach (string option in options)
            {
                var suggestion = new Button
                {
                    Style = style, Content = Label(option, Theme.Ink, 14), TabIndex = 0,
                    Margin = new Thickness(0, 5, 0, 0), Padding = new Thickness(12, 9, 12, 9),
                    BorderThickness = new Thickness(1), BorderBrush = Theme.Line,
                    ToolTip = "Replace your draft with this suggestion. You can edit it before sending."
                };
                AutomationProperties.SetName(suggestion, $"Use suggestion {option}");
                suggestion.Click += (_, _) =>
                {
                    _reply.SelectAll();
                    _reply.SelectedText = option;
                    _reply.CaretIndex = _reply.Text.Length;
                    _reply.Focus();
                    _reply.BringIntoView();
                };
                body.Children.Add(suggestion);
            }
        }

        var replyHeader = new DockPanel { Margin = new Thickness(0, 17, 0, 6) };
        var counter = Label("", Theme.Muted, 13);
        DockPanel.SetDock(counter, Dock.Right);
        replyHeader.Children.Add(counter);
        replyHeader.Children.Add(Label("Your answer", Theme.Ink, 14, true));
        body.Children.Add(replyHeader);
        var frame = new Border
        {
            Background = Theme.Card, BorderThickness = new Thickness(1), BorderBrush = Theme.Line,
            CornerRadius = new CornerRadius(8), Child = _reply
        };
        body.Children.Add(frame);

        AutomationProperties.SetName(_reply, "Your answer");
        AutomationProperties.SetHelpText(_reply, $"Enter starts a new line. Maximum {Limit:N0} characters.");
        void Refresh()
        {
            counter.Text = $"{Answer.Length:N0} / {Limit:N0}";
            counter.Foreground = Answer.Length > Limit ? Theme.Danger : Theme.Muted;
            frame.BorderBrush = Answer.Length > Limit ? Theme.Danger : _reply.IsKeyboardFocused ? Theme.Accent : Theme.Line;
            send.IsEnabled = CanSend();
        }
        _reply.TextChanged += (_, _) => Refresh();
        _reply.IsKeyboardFocusedChanged += (_, _) => Refresh();
        _reply.Text = draft;
        _reply.CaretIndex = Answer.Length;
        Refresh();
        Loaded += (_, _) =>
        {
            // Keep the question visible first on small screens and with long lists of suggestions.
            if (scroll.ScrollableHeight > 0) scroll.ScrollToTop();
            else _reply.Focus();
        };
    }

    private bool CanSend() => Answer.Length <= Limit && !string.IsNullOrWhiteSpace(Answer);

    private static TextBlock Label(string text, Brush colour, double size, bool bold = false) => new()
    {
        Text = text, Foreground = colour, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };
}
