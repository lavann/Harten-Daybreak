using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class WidgetGallery : Window
{
    private readonly WidgetCatalogue _widgets;
    private readonly bool _shell;
    private WidgetCard? _candidate;
    internal bool Changed { get; private set; }

    internal WidgetGallery(Window? owner, WidgetCatalogue widgets, bool shell)
    {
        _widgets = widgets;
        _shell = shell;
        InitializeComponent();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        if (shell) Browse.Visibility = Visibility.Collapsed;
        BuiltIn.SizeChanged += (_, _) =>
            BuiltIn.Columns = Custom.Columns = Math.Clamp((int)(BuiltIn.ActualWidth / 244), 1, 3);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Editor.IsVisible) { e.Handled = true; if (Editor.IsEnabled) List(); }
        };
        List();
    }

    private void Notice(string text, bool warning = false)
    {
        Status.Foreground = warning ? Theme.Warning : Theme.Muted;
        Status.Text = text;
    }

    private void List()
    {
        Heading.Text = "Widget gallery";
        Intro.Text = "Choose extra widgets, then drag them into place on your desktop.";
        Editor.Visibility = Add.Visibility = Back.Visibility = Visibility.Collapsed;
        Catalogue.Visibility = Done.Visibility = Visibility.Visible;
        BuiltIn.Children.Clear();
        Custom.Children.Clear();
        foreach (var entry in _widgets.Slots)
            (entry.Card == null ? BuiltIn : Custom).Children.Add(Choice(entry));
        Catalogue.IsEnabled = !_widgets.Unavailable;
        Reset.IsEnabled = _widgets.Slots.Any(s => s.X != null);
        Import.IsEnabled = Custom.Children.Count < WidgetCatalogue.MaxCards;
        if (_widgets.Unavailable) Notice("Couldn’t load widgets.json. Check the file and reopen Daybreak.", true);
        else Notice($"{_widgets.Slots.Count(s => s.Visible)} visible  ·  " +
            (_shell ? "This shell session only" : "Saved on this PC"));
    }

    private FrameworkElement Choice(WidgetSlot entry)
    {
        var panel = new StackPanel { Margin = new Thickness(5, 5, 5, 7), Width = 226, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new WidgetBoardFace(entry));
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (entry.Card != null)
        {
            var remove = new Button { Content = "Remove", Style = (Style)FindResource("Pill"),
                Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 6, 8, 6), FontSize = 13 };
            AutomationProperties.SetName(remove, "Remove imported widget " + entry.Title);
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(this, "Remove this card from the gallery and desktop? The original file stays in place.",
                    "Remove widget", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    Commit(() => _widgets.Remove(entry.Key));
            };
            row.Children.Add(remove);
        }
        var toggle = new Button { Content = entry.Visible ? "Hide" : "+  Add",
            Style = (Style)FindResource(entry.Visible ? "Pill" : "Action"), Padding = new Thickness(9, 6, 9, 6), FontSize = 13 };
        AutomationProperties.SetName(toggle, (entry.Visible ? "Hide " : "Add ") + entry.Title);
        toggle.Click += (_, _) => Commit(() => _widgets.SetVisible(entry.Key, !entry.Visible));
        row.Children.Add(toggle);
        panel.Children.Add(row);
        return panel;
    }

    private void Commit(Action change)
    {
        try { change(); }
        catch (Exception ex) when (WidgetCatalogue.Expected(ex))
        {
            Notice("Couldn’t save widgets. Check widgets.json and reopen Daybreak.", true);
            return;
        }
        Changed = true;
        List();
    }

    private void ResetClick(object sender, RoutedEventArgs e) => Commit(_widgets.ResetPositions);

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        Heading.Text = "Import a widget";
        Intro.Text = _shell ? "Paste JSON or edit this example. Your card lasts for this shell session." :
            "Choose a local JSON file or edit this example. Daybreak keeps a copy of the card on this PC.";
        Catalogue.Visibility = Done.Visibility = Visibility.Collapsed;
        Editor.Visibility = Add.Visibility = Back.Visibility = Visibility.Visible;
        SourceText.Text = """
            {
              "version": 1,
              "title": "Studio checklist",
              "value": "6 of 8",
              "detail": "Proofs ready for review",
              "percent": 75
            }
            """;
        Scroller.ScrollToTop();
        SourceText.Focus();
        SourceText.SelectAll();
        UpdatePreview();
    }

    private void BackClick(object sender, RoutedEventArgs e) => List();

    private void SourceChanged(object sender, TextChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        try
        {
            var parsed = WidgetCard.Parse(SourceText.Text);
            Preview.Content = new WidgetBoardFace(new WidgetSlot("sample", parsed));
            bool duplicate = _widgets.Slots.Any(s => s.Card == parsed);
            _candidate = duplicate ? null : parsed;
            Notice(duplicate ? "This card is already in your gallery." : "Ready to add  ·  Text only", duplicate);
        }
        catch (InvalidDataException ex)
        {
            _candidate = null;
            Preview.Content = null;
            Notice(ex.Message, true);
        }
        Add.IsEnabled = _candidate != null;
    }

    private async void BrowseClick(object sender, RoutedEventArgs e)
    {
        if (_shell) return;
        var picker = new OpenFileDialog
        {
            Title = "Choose a local widget", Filter = "Widget JSON (*.json)|*.json",
            DereferenceLinks = false, AddToRecent = false
        };
        if (picker.ShowDialog(this) != true) return;
        Editor.IsEnabled = Add.IsEnabled = Back.IsEnabled = false;
        string path = picker.FileName;
        try
        {
            string text = await Task.Run(() => WidgetCard.ReadLocal(path)).WaitAsync(TimeSpan.FromSeconds(8));
            if (!IsVisible) return;
            SourceText.Text = text;
            UpdatePreview();
        }
        catch (Exception ex) when (WidgetCatalogue.Expected(ex) || ex is TimeoutException)
        {
            SourceText.Clear();
            Notice("Choose an available local UTF-8 JSON file up to 4 KiB.", true);
        }
        finally { Editor.IsEnabled = Back.IsEnabled = true; }
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        if (_candidate is not { } card) return;
        Commit(() => _widgets.Add(card));
        if (Catalogue.IsVisible) Scroller.ScrollToEnd();
    }
}
