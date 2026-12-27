using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class ShellNotebookChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        string root=Path.Join(folder,"notebook");
        string file=Path.Join(root,ShellNotebook.FileName);
        var value=new ShellNotebook("Draft\nSecond line",["Check drawings","Review"],DateTimeOffset.UtcNow);
        try
        {
            expect(!File.Exists(file),"no notebook until explicit save");
            value.Save(root,null);
            var saved=ShellNotebook.Load(root);
            expect(saved.Note==value.Note&&saved.Tasks.SequenceEqual(value.Tasks)&&saved.Edited==value.Edited,"restore shell notes and checklist");
            bool guard=false;
            try {value.Save(root,null);}catch(IOException){guard=true;}
            expect(guard,"an existing notebook needs an explicit load");
            var next=value with { Note="Updated", Tasks=[] };
            next.Save(root,saved);
            guard=false;
            try {value.Save(root,saved);}catch(IOException){guard=true;}
            expect(guard && ShellNotebook.Load(root).Note=="Updated","stale saves preserve the newer notebook");
            expect(!(next with{Tasks=[""]}).Valid&&!(next with{Tasks=["a\nb"]}).Valid &&
                !(next with{Note=new string('x',Profile.NoteLimit+1)}).Valid,"validate reminders and text limits");
            var pins=new DesktopPreferences { ShellTiles=new() {["Clock"]=new(.2,.5)} };
            expect(pins.Valid && !(pins with{ShellTiles=new(){["Clock"]=new(.7,2)}}).Valid &&
                !(pins with{ShellTiles=new(){["other"]=new(.2,.5)}}).Valid,"bounded widget positions across screen changes");
            var small=new WorkspaceBounds(-1200,0,1200,890);
            var main=new WorkspaceBounds(0,49,1920,945);
            var slot=new ShellSessionWindow("pulse","removed",small,new(-1200,0,700,660),"Normal");
            var target=slot.Target([new("primary",main,true)],true,true,slot.Bounds);
            expect(slot.Valid && target.Bounds.Left>=main.Left && target.Bounds.Right<=main.Right &&
                target.Bounds.Top>=main.Top && target.Bounds.Bottom<=main.Bottom,"return a detached shell panel to the usable primary screen");
        }
        finally {File.Delete(file);if(Directory.Exists(root))Directory.Delete(root);}
    }
}
