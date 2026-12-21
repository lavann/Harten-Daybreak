using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Daybreak.Profile;

namespace Daybreak;

internal static class Editors
{
    internal static string? Note(Window? owner, string current)
    {
        var sheet = new NoteSheet(owner, current);
        return sheet.ShowDialog() == true ? sheet.Editor.Text : null;
    }

    internal static List<string>? Reminders(Window? owner, List<string> current)
    {
        var sheet = new ReminderSheet(owner, current);
        return sheet.ShowDialog() == true ? sheet.Pending() : null;
    }

    private static readonly Brush Ink = ColorBrush(0x102532);
    private static readonly Brush Teal = ColorBrush(0x056D79);
    private static readonly Brush Muted = ColorBrush(0x506975);
    private static readonly Brush Line = ColorBrush(0xCEDDE3);

    private static Brush ColorBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private abstract class Sheet : Window
    {
        protected readonly DockPanel Body = new() { Margin = new Thickness(22, 16, 22, 18) };
        protected readonly TextBlock Count = new() { Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };

        protected Sheet(Window? owner, string label, int stripe, double height)
        {
            Title = label + " · Harten Daybreak";
            if (owner?.IsVisible == true) Owner = owner;
            ShowInTaskbar = Owner is null;
            WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            var area = SystemParameters.WorkArea;
            Width = Math.Min(468, area.Width);
            Height = Math.Min(height, area.Height);
            MinWidth = Math.Min(340, Width);
            MinHeight = Math.Min(300, Height);
            Background = ColorBrush(0xF5F9FB);
            Foreground = Ink;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            UseLayoutRounding = true;

            var root = new DockPanel();
            Content = root;
            Place(root, new Border { Height = 5, Background = ColorBrush(stripe) }, Dock.Top);
            root.Children.Add(Body);

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 15) };
            Place(header, Count, Dock.Right);
            header.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, FontSize = 23 });
            Place(Body, header, Dock.Top);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };
            var cancel = ActionButton("_Cancel");
            cancel.IsCancel = true;
            var save = ActionButton("_Save", primary: true);
            save.ToolTip = "Save (Ctrl+Enter)";
            save.Click += (_, _) => DialogResult = true;
            AutomationProperties.SetAcceleratorKey(save, "Ctrl+Enter");
            actions.Children.Add(cancel);
            actions.Children.Add(save);
            Place(Body, actions, Dock.Bottom);

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
                e.Handled = true;
                DialogResult = true;
            };
        }
    }

    private sealed class NoteSheet : Sheet
    {
        internal readonly TextBox Editor = Field("Note text", NoteLimit);

        internal NoteSheet(Window? owner, string current) : base(owner, "Notes", 0xFFDC54, 420)
        {
            Editor.AcceptsReturn = true;
            Editor.TextWrapping = TextWrapping.Wrap;
            Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Editor.VerticalContentAlignment = VerticalAlignment.Top;
            Editor.Padding = new Thickness(14, 12, 10, 12);
            Editor.FontSize = 16;
            Editor.Text = current;
            Editor.CaretIndex = current.Length;
            void UpdateCount() => Count.Text = $"{Editor.Text.Length:N0} / {NoteLimit:N0}";
            Editor.TextChanged += (_, _) => UpdateCount();
            UpdateCount();
            Body.Children.Add(Frame(Editor, ColorBrush(0xFFFEF6)));
            Loaded += (_, _) => Editor.Focus();
        }
    }

    private sealed class ReminderSheet : Sheet
    {
        private readonly List<TextBox> _items = new();
        private readonly StackPanel _rows = new();
        private readonly TextBox _draft = Field("New reminder", ItemLength);
        private readonly Button _add = ActionButton("_Add", width: 70);
        private readonly TextBlock _empty = new()
        {
            Text = "No reminders yet", Foreground = Muted, Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        internal ReminderSheet(Window? owner, List<string> current) : base(owner, "Reminders", 0x65D9FA, 510)
        {
            var entry = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            KeyboardNavigation.SetTabNavigation(entry, KeyboardNavigationMode.Local);
            _draft.TabIndex = 0;
            Place(entry, _add, Dock.Right);
            var prompt = new TextBlock
            {
                Text = "New reminder", Foreground = Muted, Margin = new Thickness(14, 0, 0, 0),
                IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center
            };
            entry.Children.Add(new Grid { Children = { Frame(_draft), prompt } });
            Place(Body, entry, Dock.Top);
            var scroll = new ScrollViewer
            {
                Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly
            };
            _rows.Children.Add(_empty);
            Body.Children.Add(scroll);
            foreach (string text in current) AddRow(text);
            UpdateList();

            void CommitDraft()
            {
                if (!_add.IsEnabled) return;
                AddRow(_draft.Text.Trim());
                _draft.Clear();
                scroll.ScrollToEnd();
                if (_draft.IsEnabled) _draft.Focus();
                else _items[^1].Focus();
            }

            _draft.TextChanged += (_, _) =>
            {
                prompt.Visibility = _draft.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateList();
            };
            _draft.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                CommitDraft();
            };
            _add.Click += (_, _) => CommitDraft();
            Loaded += (_, _) => (_draft.IsEnabled ? _draft : _items[0]).Focus();
        }

        // Save a pending draft even if the user skipped Add.
        internal List<string> Pending() => _items.Append(_draft).Select(item => item.Text.Trim())
            .Where(text => text.Length > 0).Take(ItemLimit).ToList();

        private void UpdateList()
        {
            Count.Text = $"{_items.Count} / {ItemLimit}";
            _empty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _draft.IsEnabled = _items.Count < ItemLimit;
            _add.IsEnabled = _draft.IsEnabled && !string.IsNullOrWhiteSpace(_draft.Text);
        }

        private void AddRow(string text)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var field = Field("Reminder", ItemLength);
            KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Local);
            field.TabIndex = 0;
            field.TextWrapping = TextWrapping.Wrap;
            field.Text = text;
            _items.Add(field);
            var done = ActionButton("Done", width: 70);
            done.ToolTip = "Mark complete and remove from the list";
            void LabelDone() => AutomationProperties.SetName(done, $"Mark as done, {field.Text}");
            field.TextChanged += (_, _) => LabelDone();
            LabelDone();
            done.Click += (_, _) =>
            {
                int index = _items.IndexOf(field);
                _items.RemoveAt(index);
                _rows.Children.Remove(row);
                UpdateList();
                (index < _items.Count ? _items[index] : _draft).Focus();
            };
            Place(row, done, Dock.Right);
            row.Children.Add(Frame(field));
            _rows.Children.Add(row);
        }
    }

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }

    private static TextBox Field(string label, int limit)
    {
        var field = new TextBox
        {
            MaxLength = limit, Padding = new Thickness(10, 7, 10, 7), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Ink, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(field, label);
        return field;
    }

    private static Border Frame(TextBox field, Brush? background = null)
    {
        var frame = new Border
        {
            Child = field, CornerRadius = new CornerRadius(7), Background = background ?? Brushes.White,
            BorderBrush = Line, BorderThickness = new Thickness(1)
        };
        field.IsKeyboardFocusedChanged += (_, _) => frame.BorderBrush = field.IsKeyboardFocused ? Teal : Line;
        return frame;
    }

    private static readonly ControlTemplate RoundedButton = ButtonTemplate();

    private static ControlTemplate ButtonTemplate()
    {
        var edge = new FrameworkElementFactory(typeof(Border));
        edge.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        edge.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        edge.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        edge.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var label = new FrameworkElementFactory(typeof(ContentPresenter));
        label.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        edge.AppendChild(label);
        return new ControlTemplate(typeof(Button)) { VisualTree = edge };
    }

    private static Button ActionButton(string text, bool primary = false, double width = 88)
    {
        var button = new Button
        {
            Template = RoundedButton, Content = text, Background = primary ? Teal : Brushes.White,
            Foreground = primary ? Brushes.White : Teal, BorderBrush = primary ? Teal : Line,
            FontWeight = FontWeights.SemiBold, Width = width, Height = 36,
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand
        };
        button.IsEnabledChanged += (_, _) => button.Opacity = button.IsEnabled ? 1 : 0.48;
        button.MouseEnter += (_, _) => button.Background = ColorBrush(primary ? 0x04535E : 0xE5F6FA);
        button.MouseLeave += (_, _) => button.Background = primary ? Teal : Brushes.White;
        button.IsKeyboardFocusedChanged += (_, _) => button.BorderBrush = button.IsKeyboardFocused ? Ink : primary ? Teal : Line;
        return button;
    }
}
