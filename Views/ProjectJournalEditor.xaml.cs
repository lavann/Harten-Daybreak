using Microsoft.Win32;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ProjectJournalEditor : Window
{
    private sealed class Reminder(string text)
    {
        public string Text { get; set; } = text;
    }

    private readonly ProjectJournal _current;
    private readonly ObservableCollection<Reminder> _reminders;
    private readonly ObservableCollection<string> _folders;
    internal ProjectJournal? Result { get; private set; }

    internal ProjectJournalEditor(Window owner, string projectName, ProjectJournal current)
    {
        InitializeComponent();
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        if (Owner != null) WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        _current = current;
        Project.Text = projectName;
        Project.ToolTip = projectName;
        Notes.MaxLength = ProjectJournal.NoteLimit;
        Notes.Text = current.Note;
        Draft.MaxLength = ProjectJournal.ReminderLength;
        _reminders = new(current.Reminders.Select(text => new Reminder(text)));
        _folders = new(current.Folders);
        ReminderRows.ItemsSource = _reminders;
        FolderRows.ItemsSource = _folders;
        Notes.TextChanged += (_, _) => UpdateNoteCount();
        Draft.TextChanged += (_, _) => UpdateReminders();
        Draft.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) AddDraft();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            if (!e.IsRepeat) Save();
        };
        UpdateNoteCount();
        UpdateReminders();
        UpdateFolders();
        Loaded += (_, _) => Notes.Focus();
    }

    private void UpdateNoteCount() => NoteCount.Text = $"{Notes.Text.Length:N0} / {ProjectJournal.NoteLimit:N0}";

    private void UpdateReminders()
    {
        ReminderCount.Text = $"{_reminders.Count} / {ProjectJournal.ReminderLimit}";
        Draft.IsEnabled = _reminders.Count < ProjectJournal.ReminderLimit;
        AddReminder.IsEnabled = Draft.IsEnabled && !string.IsNullOrWhiteSpace(Draft.Text);
        Placeholder.Visibility = Draft.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Text = Draft.IsEnabled ? "New reminder" : "Reminder limit reached";
    }

    private void AddClick(object sender, RoutedEventArgs e) => AddDraft();

    private void AddDraft()
    {
        if (!AddReminder.IsEnabled) return;
        _reminders.Add(new Reminder(Draft.Text.Trim()));
        Draft.Clear();
        Checklist.ScrollToEnd();
        if (Draft.IsEnabled) Draft.Focus();
        else LinkFolder.Focus();
    }

    private void DoneClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Reminder reminder } || !_reminders.Remove(reminder)) return;
        UpdateReminders();
        Draft.Focus();
    }

    private void UpdateFolders()
    {
        FolderCount.Text = $"{_folders.Count} / {ProjectJournal.FolderLimit}";
        LinkFolder.IsEnabled = _folders.Count < ProjectJournal.FolderLimit;
        FolderError.Visibility = Visibility.Collapsed;
    }

    private void LinkClick(object sender, RoutedEventArgs e)
    {
        if (!LinkFolder.IsEnabled) return;
        try
        {
            var picker = new OpenFolderDialog { Title = "Link a local project folder", Multiselect = false, AddToRecent = false };
            if (picker.ShowDialog(this) != true) return;
            if (!ProjectJournal.TryFolder(picker.FolderName, out string path) || !WorkspaceTarget.AvailableFolder(path))
                FolderError.Text = "Choose a folder on a local fixed drive. Drive roots, junctions and symbolic links are unsupported.";
            else if (_folders.Contains(path, StringComparer.OrdinalIgnoreCase))
                FolderError.Text = "This folder is already linked.";
            else
            {
                _folders.Add(path);
                UpdateFolders();
                FolderRows.BringIntoView();
                return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            FolderError.Text = "Couldn’t select this folder. Check access and try again.";
        }
        FolderError.Visibility = Visibility.Visible;
        FolderError.BringIntoView();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: string path } || !_folders.Remove(path)) return;
        UpdateFolders();
        LinkFolder.Focus();
    }

    private void SaveClick(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        // Include an unfinished entry even when the user skipped Add. Editing a
        // copy preserves the loaded file's revision and leaves Cancel harmless.
        var reminders = _reminders.Select(item => item.Text).Append(Draft.Text)
            .Select(text => text.Trim()).Where(text => text.Length != 0).ToArray();
        var draft = _current with { Note = Notes.Text, Reminders = reminders, Folders = _folders.ToArray() };
        try { Result = draft.Validate(); }
        catch (InvalidDataException)
        {
            Validation.Text = "Check the character limits and remove any hidden control characters.";
            Validation.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }
}
