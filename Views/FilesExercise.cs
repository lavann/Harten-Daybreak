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
        await Until(()=>Drives.Children.OfType<Button>().Any(b=>Same(b.Tag as string,root[..3]) &&
            System.Windows.Automation.AutomationProperties.GetName(b).Contains(" free of ") &&
            b.ContextMenu.Items.OfType<MenuItem>().Any(m=>System.Windows.Automation.AutomationProperties.GetName(m)=="Explore disk usage")));
        var sample=Directory.CreateTempSubdirectory("Daybreak-storage-");
        var scope=sample.CreateSubdirectory("Artwork");
        var child=scope.CreateSubdirectory("Print");
        var image=Path.Join(child.FullName,"Poster.dat");
        var outside=Path.Join(sample.FullName,"Outside.dat");
        var otherVersion=Path.Join(child.FullName,"Outside.dat");
        var photo=Path.Join(sample.FullName,"Sunrise.png");
        var original=_current;
        static MenuItem? SpaceAction(ContextMenu menu)=>menu.Items.OfType<MenuItem>().SingleOrDefault(m=>
            System.Windows.Automation.AutomationProperties.GetName(m)=="Explore disk usage");
        try
        {
            File.WriteAllBytes(image,new byte[12288]);
            File.WriteAllBytes(outside,new byte[1024*1024]);
            NewPage(sample.FullName);
            await Until(()=>_current!=original && !Current.Loading && Current.Folder==sample.FullName);
            static MenuItem SizeChoice(ContextMenu menu)=>menu.Items.OfType<MenuItem>().Single(m=>
                System.Windows.Automation.AutomationProperties.GetName(m)=="Show folder sizes");
            var choice=SizeChoice(FileActionsMenu(null));
            if(choice.IsChecked || !choice.IsCheckable)throw new InvalidOperationException("Expected opt-in sizing.");
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(()=>Current.SizeShown(scope.Name)=="12 KB");
            if(Current.SizeShown("Outside.dat")!="1 MB")throw new InvalidOperationException("File length changed.");
            var enabled=SizeChoice(FileActionsMenu(null));
            if(!enabled.IsChecked)throw new InvalidOperationException("Missing folder size toggle.");
            enabled.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if(Current.SizeShown(scope.Name)!="")throw new InvalidOperationException("Folder size remained after disabling.");
            if(SpaceAction(FileActionsMenu(null))==null)throw new InvalidOperationException("No current folder map.");
            var file=Pick(Current,"Outside.dat");
            if(SpaceAction(FileActionsMenu(file))!=null)throw new InvalidOperationException("Unexpected file map.");
            var folder=Pick(Current,scope.Name);
            var action=SpaceAction(FileActionsMenu(folder))??throw new InvalidOperationException("Missing folder map.");
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var usage=_usage??throw new InvalidOperationException("Folder map did not open.");
            await Until(()=>usage.Rows.Items.Count==1 && !usage.Stop.IsEnabled && usage.Meter.IsVisible);
            if(usage.ScanRoot!=scope.FullName || usage.Location.Text!=scope.FullName || usage.Up.IsEnabled ||
                usage.ScaleDrive.IsVisible || !usage.Free.Text.Contains("in folder"))
                throw new InvalidOperationException("Folder map escaped the selected folder.");
            usage.Rows.SelectedIndex=0;
            Press(usage.Zoom);
            await Until(()=>usage.Location.Text==child.FullName && usage.Rows.Items.Count==1 && !usage.Stop.IsEnabled);
            usage.Rows.SelectedIndex=0;
            Press((Button)usage.Tags.Children[0]);
            if(!usage.Review.Content.ToString()!.EndsWith("1"))throw new InvalidOperationException("Missing review tag.");
            int scans=usage.ScanCount;
            usage.WindowState=WindowState.Minimized;
            await Until(()=>usage.WindowState==WindowState.Minimized || !usage.IsVisible);
            ExploreSpace(scope.FullName);
            await Until(()=>usage.IsVisible && usage.WindowState!=WindowState.Minimized);
            if(_usage!=usage || usage.ScanCount!=scans || usage.Location.Text!=child.FullName ||
                !usage.Review.Content.ToString()!.EndsWith("1"))
                throw new InvalidOperationException("Minimising lost the inventory, zoom or tag.");
            Press(usage.Up);
            if(usage.Location.Text!=scope.FullName || usage.Up.IsEnabled || usage.Stop.IsEnabled)
                throw new InvalidOperationException("Missing parent map.");
            Current.Items.UnselectAll();
            SpaceAction(FileActionsMenu(null))!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(()=>_usage is {Stop.IsEnabled:false} current && current.ScanRoot==sample.FullName &&
                current.Rows.Items.Count==2);
            _usage!.Close();
            File.Copy(outside,otherVersion);
            TransferTo(new([file],true),child.FullName);
            await Until(()=>ReviewVersions.IsVisible && ReviewVersions.IsEnabled && Confirm.IsEnabled);
            if(Plan.SelectedItem is not ReviewItem review || review.Target!=Path.Join(child.FullName,"Outside-1-reconcile.dat"))
                throw new InvalidOperationException("Missing automatic conflict name.");
            var comparison=new ReconcileWindow(this,review.Incoming,null,review.Existing);
            try
            {
                comparison.Show();
                await Until(()=>comparison.Headline.Text=="Exact content match");
            }
            finally{comparison.Close();}
            Press(Cancel);
            if(!File.Exists(outside) || !File.Exists(otherVersion) || Path.Exists(review.Target))
                throw new InvalidOperationException("Read-only comparison changed a file.");
            using (var resource=Application.GetResourceStream(new Uri("/Assets/Daybreak.png",UriKind.Relative)).Stream)
            using (var stream=new FileStream(photo,FileMode.CreateNew,FileAccess.Write)) resource.CopyTo(stream);
            await Current.Navigate(sample.FullName);
            Pick(Current,"Sunrise.png");
            static bool HasImage(DependencyObject root)
            {
                if(root is FileThumbnail {Source:not null,Tile:true})return true;
                for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                    if(HasImage(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))return true;
                return false;
            }
            foreach(int mode in new[]{1,2})
            {
                SetView(mode);
                await Until(()=>Current.Selected?.Path==photo && !Current.Headings.IsVisible &&
                    Current.Items.ItemContainerGenerator.ContainerFromItem(Current.Selected) is ListBoxItem tile &&
                    tile.ActualHeight>100 && HasImage(tile));
            }
            SetView(0);
            await Until(()=>Current.Headings.IsVisible && Current.Selected?.Path==photo);
            PermanentClick();
            if(!Overlay.IsVisible || !Equals(Confirm.Content,PermanentAction) || Plan.Items.Count!=1 ||
                !Equals(Plan.Items[0],photo))throw new InvalidOperationException("Missing permanent delete review.");
            Press(Cancel);
            if(!File.Exists(photo))throw new InvalidOperationException("Cancel deleted the test file.");
            PermanentClick();
            Press(Confirm);
            await Until(()=>!_writing && !Current.Loading && !File.Exists(photo));
        }
        finally
        {
            _usage?.Close();
            if(_current!=original)ClosePage(_current);
            File.Delete(otherVersion);
            File.Delete(photo);
            File.Delete(outside);
            File.Delete(image);
            child.Delete();
            scope.Delete();
            sample.Delete();
        }
        Press(NewTab);
        await Until(() => _pages.Count == 2 && !Current.Loading && Same(Current.Folder, root));
        var secondPage=_current;
        MoveTab(secondPage,0);
        if(_pages[0]!=secondPage || Tabs.Children[0]!=secondPage.Header)throw new InvalidOperationException("Tab reorder failed.");
        ClosePage(_current);
        ReopenTab();
        await Until(()=>_pages.Count==2 && !Current.Loading && Same(Current.Folder,root));
        ClosePage(_current);
        await Until(() => studio.FavouriteButton.IsVisible);
        if (Current != studio) throw new InvalidOperationException();
        await studio.Navigate(Path.Combine(root, "Not present"));
        if (!Same(studio.Folder, root) || studio.Items.Items.Count != 7 || !NoticeBar.IsVisible ||
            !Notice.Text.Contains("Still showing", StringComparison.Ordinal))
            throw new InvalidOperationException("Failed navigation lost the current folder.");
        await studio.Navigate(root);
        if (NoticeBar.IsVisible) throw new InvalidOperationException("Folder error did not clear on retry.");
        Press(studio.FavouriteButton);
        if (!Favourites.Contains(root)) throw new InvalidOperationException();
        DismissNotice(this, new());
        studio.Query.Text = "launch brief";
        await Until(() => !studio.Loading && studio.Items.Items.Count == 1);
        var brief = Pick(studio, "Launch brief.txt");
        ToggleInspector(true);
        if(!ItemInfo.Text.Contains(brief.Path,StringComparison.Ordinal) || Overlay.IsVisible)
            throw new InvalidOperationException("Persistent details failed.");
        ToggleInspector(false);
        await Until(()=>ItemInfo.Text.StartsWith("Autumn collection",StringComparison.Ordinal));
        if(!studio.Items.IsEnabled || Overlay.IsVisible)throw new InvalidOperationException("Preview blocked navigation.");
        ToggleInspector(false);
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
        artwork.Items.SelectAll();
        if (artwork.SelectedCount != 4) throw new InvalidOperationException("Multi-selection failed.");
        Press(Rename);
        Input.Text = "Gallery";
        if (Plan.Items.Count != 4) throw new InvalidOperationException("No batch rename preview.");
        Press(Confirm);
        await Until(() => !_writing && artwork.SelectedCount == 4 && _history.UndoLabel == "Rename");
        Press(UndoFile);
        Press(Confirm);
        await Until(() => !_writing && _history.CanRedo && artwork.Items.Items.Cast<FileItem>().Any(f => f.Name == brief.Name));
        artwork.Items.UnselectAll();
        Pick(artwork, brief.Name);
        Press(InfoButton);
        if (!Input.Text.Contains(brief.Name, StringComparison.Ordinal)) throw new InvalidOperationException("Properties missing.");
        Press(Cancel);
        UpdateLayout();
    }
}

internal sealed partial class FilePane
{
    internal string? SizeShown(string name)=>_sizeCells.FirstOrDefault(c=>c.DataContext is FileItem item && item.Name==name)?.Text;
}
