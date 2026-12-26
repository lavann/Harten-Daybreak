using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    // Used only by the hosted shell check, against its newly created fixture.
    // No input is sent to another window or to the user's current desktop.
    internal async Task ExerciseAsync()
    {
        if (!_shell || !ShellTrial.Hosted) throw new InvalidOperationException();
        static void Press(Button button)
        {
            if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("Unavailable control " + button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task Until(Func<bool> ready)
        {
            for (int attempt = 0; attempt < 80; attempt++)
            {
                await Task.Delay(50);
                if (ready()) return;
            }
            throw new TimeoutException();
        }
        static FileItem Pick(FilePane pane, string name)
        {
            var row = pane.Items.Items.Cast<FileItem>().Single(item => item.Name == name);
            pane.Items.SelectedItem = row;
            pane.Items.ScrollIntoView(row);
            return row;
        }

        await Until(() => !Current.Loading && Current.Folder != null);
        var studio = Current;
        string root = studio.Folder!;
        if (Path.GetFileName(root) != "Design studio") throw new InvalidOperationException();
        Press(NewTab);
        await Until(() => _pages.Count == 2 && !Current.Loading && Same(Current.Folder, root));
        ClosePage(_current);
        await Until(() => studio.FavouriteButton.IsVisible);
        if (Current != studio) throw new InvalidOperationException();
        Press(studio.FavouriteButton);
        if (!Favourites.Contains(root)) throw new InvalidOperationException();
        DismissNotice(this, new());
        studio.Query.Text = "launch brief";
        await Until(() => !studio.Loading && studio.Items.Items.Count == 1);
        var brief = Pick(studio, "Launch brief.txt");
        OpenSelected();
        await Until(() => Overlay.IsVisible && Input.Text.StartsWith("Autumn collection", StringComparison.Ordinal));
        Press(Cancel);
        studio.Query.Clear();
        await Until(() => !studio.Loading && studio.Items.Items.Count == 7);
        Press(SplitButton);
        await Until(() => Current != studio && !Current.Loading && Same(Current.Folder, root));
        var artwork = Current;
        Pick(artwork, "Artwork");
        OpenSelected();
        await Until(() => !artwork.Loading && artwork.Caption == "Artwork");
        Press(artwork.Back);
        await Until(() => !artwork.Loading && Same(artwork.Folder, root));
        Press(artwork.Forward);
        await Until(() => !artwork.Loading && artwork.Caption == "Artwork");
        ActivatePane(studio);
        Pick(studio, brief.Name);
        Press(Copy);
        ActivatePane(artwork);
        Press(Paste);
        await Until(() => Confirm.IsVisible);
        Press(Confirm);
        await Until(() => !_writing && !artwork.Loading && artwork.Selected?.Name == brief.Name);
        if (studio.Selected != brief || !Same(studio.Folder, root) || _pending != null ||
            artwork.Items.Items.Count != 4 || _pages.Count != 1) throw new InvalidOperationException();
        UpdateLayout();
    }
}
