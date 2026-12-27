using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

// The shell owns placement, activation and restoration. Construction never shows a window.
internal static class ShellTools
{
    internal static Window Open(string key, string? filesFolder = null, string? selection = null) => key switch
    {
        "note" => Scratchpad(),
        "calc" => Calculator(),
        "files" => new FilesWindow(shell: true, folder: filesFolder) { InitialSelection = selection },
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    private static Window Tool(string title, double width, double height, double minWidth, double minHeight)
    {
        var area = SystemParameters.WorkArea;
        return new Window
        {
            Title = title, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.SingleBorderWindow, ResizeMode = ResizeMode.CanResize, ShowInTaskbar = false,
            Width = Math.Min(width, area.Width), Height = Math.Min(height, area.Height),
            MinWidth = Math.Min(minWidth, area.Width), MinHeight = Math.Min(minHeight, area.Height),
            Background = Theme.Surface, Foreground = Theme.Ink, FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14, UseLayoutRounding = true
        };
    }

    private static Window Scratchpad()
    {
        var window = Tool("Scratchpad", 500, 425, 330, 260);
        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        window.Content = root;
        var editor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalContentAlignment = VerticalAlignment.Top,
            FontSize = 16, Background = Brushes.Transparent, Foreground = Theme.Ink, CaretBrush = Theme.Ink,
            SelectionBrush = Theme.Accent, Padding = new Thickness(14, 12, 12, 12), BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(editor, "Scratchpad text");
        AutomationProperties.SetHelpText(editor, "This unsaved note lasts until you close this window.");
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var wrap = new CheckBox
        {
            Content = "Wrap lines", Foreground = Theme.Ink, IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        void Wrap()
        {
            bool enabled = wrap.IsChecked == true;
            editor.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            editor.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        }
        wrap.Checked += (_, _) => Wrap();
        wrap.Unchecked += (_, _) => Wrap();
        Place(toolbar, wrap, Dock.Right);
        var edit = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (name, command, shortcut) in new[]
        {
            ("Undo", ApplicationCommands.Undo, "Ctrl+Z"), ("Redo", ApplicationCommands.Redo, "Ctrl+Y")
        })
        {
            edit.Children.Add(new Button
            {
                Style = window.TryFindResource("Pill") as Style, Foreground = Theme.Ink, Background = Theme.Soft,
                Content = name, Command = command, CommandTarget = editor, ToolTip = $"{name} ({shortcut})",
                Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0), FontSize = 13
            });
        }
        toolbar.Children.Add(edit);
        Place(root, toolbar, Dock.Top);

        var footer = new DockPanel { Margin = new Thickness(1, 10, 1, 0) };
        var count = Label("0 characters", Theme.Muted, 12);
        count.Margin = new Thickness(12, 0, 0, 0);
        Place(footer, count, Dock.Right);
        var unsaved = Label("Unsaved · Closing discards this note.", Theme.Warning, 12, true);
        unsaved.TextWrapping = TextWrapping.Wrap;
        footer.Children.Add(unsaved);
        Place(root, footer, Dock.Bottom);

        var prompt = Label("Write a note…", Theme.Muted, 16);
        prompt.VerticalAlignment = VerticalAlignment.Top;
        prompt.Margin = new Thickness(16, 12, 0, 0);
        prompt.IsHitTestVisible = false;
        var frame = new Border
        {
            Background = Theme.Card, CornerRadius = new CornerRadius(10), BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1), Child = new Grid { Children = { editor, prompt } }
        };
        root.Children.Add(frame);
        editor.TextChanged += (_, _) =>
        {
            int length = editor.Text.Length;
            count.Text = length == 1 ? "1 character" : $"{length:N0} characters";
            prompt.Visibility = length == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        editor.IsKeyboardFocusedChanged += (_, _) => frame.BorderBrush = editor.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        window.Loaded += (_, _) => editor.Focus();
        return window;
    }

    private static Window Calculator()
    {
        var window = Tool("Calculator", 356, 468, 276, 360);
        var calculator = new ShellCalculator();
        var root = new DockPanel { Margin = new Thickness(12) };
        window.Content = root;
        var history = Label("", Theme.Muted, 14);
        history.HorizontalAlignment = HorizontalAlignment.Right;
        history.TextTrimming = TextTrimming.CharacterEllipsis;
        history.Height = 22;
        var value = Label("0", Theme.Ink, 39, true);
        AutomationProperties.SetLiveSetting(value, AutomationLiveSetting.Polite);
        var screen = new StackPanel
        {
            Focusable = true, Margin = new Thickness(6, 0, 6, 9), Children =
            {
                history,
                new Viewbox
                {
                    Height = 55, Child = value, HorizontalAlignment = HorizontalAlignment.Right,
                    StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform
                }
            }
        };
        Place(root, screen, Dock.Top);
        var keypad = new UniformGrid { Columns = 4, Rows = 5 };
        root.Children.Add(keypad);
        void Press(string key)
        {
            calculator.Press(key);
            value.Text = calculator.Display;
            value.Foreground = calculator.HasError ? Theme.Danger : Theme.Ink;
            history.Text = calculator.Expression;
            history.ToolTip = history.Text.Length == 0 ? null : history.Text;
        }
        foreach (string key in new[]
        {
            "C", "CE", "⌫", "÷",
            "7", "8", "9", "×",
            "4", "5", "6", "−",
            "1", "2", "3", "+",
            "±", "0", ".", "="
        })
        {
            bool operation = key is "+" or "−" or "×" or "÷";
            bool function = key is "C" or "CE" or "⌫";
            var button = new Button
            {
                Content = key, Style = window.TryFindResource("Flat") as Style,
                Background = key == "=" ? Theme.Accent : operation || function ? Theme.Soft : Theme.Card,
                Foreground = key == "=" ? Theme.AccentInk : key == "C" ? Theme.Danger : operation ? Theme.Accent : Theme.Ink,
                Margin = new Thickness(3), FontSize = function ? 17 : operation || key == "=" ? 26 : 21,
                FontWeight = FontWeights.SemiBold, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
            };
            string name = key switch
            {
                "C" => "Clear (Esc)", "CE" => "Clear entry (Delete)", "⌫" => "Backspace",
                "±" => "Change sign (F9)", "." => "Decimal point", "=" => "Equals (Enter)",
                "×" => "Multiply", "÷" => "Divide", "+" => "Add", "−" => "Subtract", _ => key
            };
            AutomationProperties.SetName(button, name);
            if (name != key) button.ToolTip = name;
            button.Click += (_, _) => Press(key);
            keypad.Children.Add(button);
        }
        // Text input follows the user's keyboard layout. Function and number pad keys
        // are handled separately so keyboard and pointer input use the same calculation.
        window.PreviewTextInput += (_, e) =>
        {
            if (e.Text.Length != 1 || !"0123456789.+-*/=,×÷−Cc".Contains(e.Text[0])) return;
            Press(e.Text.ToUpperInvariant());
            e.Handled = true;
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            string? key = e.Key switch
            {
                Key.Return => "=", Key.Escape => "C", Key.Delete => "CE", Key.Back => "⌫", Key.F9 => "±",
                Key.Add => "+", Key.Subtract => "−", Key.Multiply => "×", Key.Divide => "÷",
                Key.Decimal or Key.Separator => ".", _ => null
            };
            if (key == null) return;
            if (!e.IsRepeat || e.Key == Key.Back) Press(key);
            e.Handled = true;
        };
        window.Loaded += (_, _) => screen.Focus();
        return window;
    }

    private static TextBlock Label(string text, Brush foreground, double size, bool bold = false) => new()
    {
        Text = text, Foreground = foreground, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static void Place(DockPanel panel, UIElement child, Dock dock)
    {
        DockPanel.SetDock(child, dock);
        panel.Children.Add(child);
    }
}
