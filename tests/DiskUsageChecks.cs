using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class DiskUsageChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var settings=Path.Join(folder,"test-files-view");
        expect(!FilesViewOptions.Load(settings).ShowFolderSizes && !Directory.Exists(settings),
            "folder sizes are off without creating files");
        try
        {
            new FilesViewOptions(true).Save(settings);
            expect(FilesViewOptions.Load(settings).ShowFolderSizes &&
                File.ReadAllText(Path.Join(settings,FilesViewOptions.FileName))=="{\"ShowFolderSizes\":true}",
                "persist only the size preference");
            new FilesViewOptions(false).Save(settings);
            expect(!FilesViewOptions.Load(settings).ShowFolderSizes,"remember disabling folder sizes");
            var tiles = new FilesViewOptions(true) { ShowHidden = true, ThumbnailSize = 1 };
            tiles.Save(settings);
            expect(FilesViewOptions.Load(settings) == tiles, "small photo grid, hidden rows and folder measurements round trip together");
        }
        finally
        {
            File.Delete(Path.Join(settings,FilesViewOptions.FileName));
            if(Directory.Exists(settings))Directory.Delete(settings);
        }
        expect(new FolderSize(0).Label=="0 B" && new FolderSize(1024,true).Label=="≥ 1 KB" &&
            default(FolderSize).Label=="—","empty, partial and unavailable folder sizes are distinct");
        var drive=new DriveSpace(@"C:\",1000,250,120);
        expect(drive.Used==750 && drive.Fraction==.25 && drive.Summary.Contains("120 B"),"drive free space and quota are distinct");
        expect(DriveSpace.Read(@"\\server\share")==null && DriveSpace.Read(@"X:\child")==null,"disk map excludes shares and non-roots");
        var ids=new FileInventory.SpaceIds();
        var compact=new Guid("12345678-1234-5678-0000-000000000000");
        var wide=new Guid("12345678-1234-5678-9012-000000000000");
        expect(!ids.Repeated(compact) && !ids.Repeated(wide) && ids.Repeated(compact) && ids.Repeated(wide),
            "deduplication distinguishes the high 64 bits of file IDs");
        var movie=SpaceFilter.Parse("*.MP4 >500mb <1GiB")!;
        expect(movie.Matches("Demo.mp4",501L<<20) && !movie.Matches("Demo.mp4",500L<<20)
            && !movie.Matches("Demo.mp4",1L<<30) && !movie.Matches("Demo.mp3",501L<<20),"wildcard and size bounds");
        expect(SpaceFilter.Parse(">0.5gb")!.Minimum==(512L<<20)+1 && SpaceFilter.Parse(">foo")==null
            && SpaceFilter.Parse(">2g <1g")==null && SpaceFilter.Parse(">9999999999999tb")==null,"filter validation");
        SpaceItem Tile(long n)=>new("Tile",null,false,n,[]);
        foreach(var set in new[]{new[]{Tile(3),Tile(1)},new[]{Tile(long.MaxValue),Tile(1),Tile(1)},
            Enumerable.Range(1,60).Select(n=>Tile(n)).Reverse().ToArray()})
        {
            var grid=SpaceRect.Layout(set,476,231);
            double area=476*231;
            expect(Math.Abs(grid.Sum(r=>r.Width*r.Height)-area)<.001,"treemap conserves area");
            expect(grid.All(r=>r.X>=0 && r.Y>=0 && r.Width>=0 && r.Height>=0 && r.X+r.Width<=476.001 &&
                r.Y+r.Height<=231.001),"all tiles fit");
            for(int i=0;i<grid.Length;i++)
            {
                var r=grid[i];
                expect(Math.Abs(r.Width*r.Height/area-set[i].Bytes/set.Sum(x=>(double)x.Bytes))<.00001,"proportional tile");
                expect(grid.Skip(i+1).All(o=>o.X>=r.X+r.Width-1e-6 || r.X>=o.X+o.Width-1e-6 ||
                    o.Y>=r.Y+r.Height-1e-6 || r.Y>=o.Y+o.Height-1e-6),"tiles do not overlap");
            }
        }
        if(!OperatingSystem.IsWindows())return;
        var root=Directory.CreateDirectory(Path.Combine(folder,"Storage-map"));
        var clips=root.CreateSubdirectory("Clips");
        var files=clips.CreateSubdirectory("Footage");
        File.WriteAllBytes(Path.Join(files.FullName,"Studio.mp4"),new byte[180000]);
        File.WriteAllBytes(Path.Join(root.FullName,"Small.txt"),new byte[10000]);
        for(int i=0;i<132;i++)File.WriteAllBytes(Path.Join(root.FullName,$"Group {i}.dat"),new byte[4096]);
        try
        {
            var all=FileInventory.ScanSpace(root.FullName,SpaceFilter.Parse("")!,default);
            expect(all.Finished && all.Files==134 && all.Folders==3 && all.Skipped==0 && all.Bytes>0,"scan file metadata");
            expect(all.Items.Length<=129 && all.Items.Any(t=>t.Path==null) && all.Items.Sum(t=>t.Bytes)==all.Bytes,"group small items without losing bytes");
            var clipsRow=all.Items.Single(t=>t.Name=="Clips");
            expect(clipsRow.Children.Single().Name=="Footage" && clipsRow.Children[0].Bytes==clipsRow.Bytes,"nested directory totals");
            var filtered=FileInventory.ScanSpace(root.FullName,SpaceFilter.Parse(">100kb *.mp4")!,default);
            expect(filtered.Files==1 && filtered.Items.Single().Name=="Clips" && filtered.Bytes==clipsRow.Bytes,"filtered subtree");
            var sibling=root.CreateSubdirectory("Clips archive");
            File.WriteAllBytes(Path.Join(sibling.FullName,"Outside.mp4"),new byte[4*1024*1024]);
            var scoped=FileInventory.ScanSpace(clips.FullName,SpaceFilter.Parse("")!,default);
            expect(scoped is {Files:1,Folders:2,Finished:true} && scoped.Items.Single().Path==files.FullName &&
                scoped.Bytes==clipsRow.Bytes,"folder scan excludes parent files and a larger sibling with the same prefix");
            var scopedFilter=FileInventory.ScanSpace(clips.FullName,SpaceFilter.Parse("*.mp4 >1mb")!,default);
            expect(scopedFilter is {Files:0,Folders:2,Bytes:0},"size filter cannot pull in a sibling");
            var rows=FileBrowser.Read(root.FullName,default).Items;
            var small=rows.Single(t=>t.Name=="Clips");
            var large=rows.Single(t=>t.Name=="Clips archive");
            var file=rows.Single(t=>t.Name=="Small.txt");
            var sizes=new Dictionary<FileItem,FolderSize>
            {
                [small]=FileInventory.MeasureFolder(small,default),
                [large]=FileInventory.MeasureFolder(large,default)
            };
            expect(sizes[small]==new FolderSize(180000) && sizes[large]==new FolderSize(4*1024*1024),
                "sum nested lengths per folder without sibling contents or cluster rounding");
            expect(small.Size==0 && small.SizeLabel=="" && file.Size==10000 && file.SizeLabel!="",
                "display totals leave the original listing unchanged");
            var stale=small with {FileId=Guid.NewGuid()};
            expect(FileInventory.MeasureFolder(stale,default).Bytes==null &&
                FileInventory.MeasureFolder(file,default).Bytes==null &&
                FileInventory.MeasureFolder(small with {Path=@"\\server\share\Clips"},default).Bytes==null,
                "reject stale identities, ordinary files and network locations");
            var unknown=small with {Name="A missing folder"};
            FileItem[] entries=[large,file,unknown,small];
            expect(FileBrowser.Filter(entries,"","Size",false,default,sizes).SequenceEqual([small,large,unknown,file]) &&
                FileBrowser.Filter(entries,"","Size",true,default,sizes).SequenceEqual([large,small,unknown,file]),
                "sort folders numerically, leave unavailable folders last and keep files separate");
            var hidden=Path.Join(files.FullName,"Tiny.txt");
            File.WriteAllBytes(hidden,new byte[13]);
            File.SetAttributes(hidden,FileAttributes.Hidden);
            expect(FileInventory.MeasureFolder(small,default)==new FolderSize(180013),"refresh sees hidden and resident files");
            File.Delete(hidden);
            File.Delete(Path.Join(files.FullName,"Studio.mp4"));
            expect(FileInventory.MeasureFolder(small,default)==new FolderSize(0),"empty nested folders measure zero");
            bool sizeCancelled=false;
            try{FileInventory.MeasureFolder(small,new CancellationToken(true));}
            catch(OperationCanceledException){sizeCancelled=true;}
            expect(sizeCancelled,"cancel size measurement before disk access");
            expect(FileInventory.ScanSpace(files.FullName,SpaceFilter.Parse("*.pdf")!,default) is {Bytes:0,Items.Length:0},"no matches");
            bool cancelled=false;
            try{FileInventory.ScanSpace(root.FullName,movie,new CancellationToken(true));}
            catch(OperationCanceledException){cancelled=true;}
            expect(cancelled,"cancellation before disk access");
        }
        finally
        {
            foreach(var path in Directory.EnumerateFiles(root.FullName,"*",SearchOption.AllDirectories))File.Delete(path);
            files.Delete();clips.Delete();
            var archive=Path.Join(root.FullName,"Clips archive");
            if(Directory.Exists(archive))Directory.Delete(archive);
            root.Delete();
        }
    }
}
