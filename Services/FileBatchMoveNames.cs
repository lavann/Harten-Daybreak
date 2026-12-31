using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static partial class FileShares
{
    // Only top-level moves are renamed. The chosen folder is a new, exclusive
    // root. Never merge children into an existing destination tree.
    internal static string[] MoveTargets(IReadOnlyList<FileItem> items,string destination,
        CancellationToken token,string[]? reviewed=null)
    {
        token.ThrowIfCancellationRequested();
        destination=Normalize(destination);
        if(items.Count is 0 or > FileBrowser.Limit || items.Any(i=>i.OnShare || IsMapped(i.Path)))
            throw new InvalidOperationException("Choose local items to move.");
        using var pin=Pin(destination,token);
        var targets=new string[items.Count];
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var originalNames=items.Select(i=>i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<items.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var item=items[i];
            if(item.Name.Length==0 || Path.GetFileName(item.Path)!=item.Name ||
               FileBrowser.Normalize(item.Path)!=item.Path || item.FileId==Guid.Empty)
                throw new IOException("Refresh the selection before moving.");
            string path=Normalize(Path.Join(destination,item.Name));
            if(path.Equals(item.Path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("This item is already in the destination folder.");
            if(item.IsFolder && path.StartsWith(item.Path+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("A folder cannot be moved inside itself.");
            if(reserved.Contains(item.Name) || Occupied(path))
            {
                int number=next.GetValueOrDefault(item.Name,1);
                while(true)
                {
                    token.ThrowIfCancellationRequested();
                    if(number>FileBrowser.Limit)throw new IOException("Too many name conflicts. Choose another folder.");
                    string candidate=ReconcileName(item.Name,item.IsFolder,number++);
                    if(originalNames.Contains(candidate) || reserved.Contains(candidate))continue;
                    path=Normalize(Path.Join(destination,candidate));
                    if(!Occupied(path))break;
                }
                next[item.Name]=number;
            }
            reserved.Add(Path.GetFileName(path));
            targets[i]=path;
        }
        // Preview is never authority to overwrite. Recompute on confirmation
        // and retain exclusive creation/rename at the actual point of use.
        if(reviewed!=null && !targets.SequenceEqual(reviewed,StringComparer.Ordinal))
            throw new IOException("Destination names changed. Review the move again.");
        return targets;
    }

    private static bool Occupied(string path)
    {
        try{_=File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
    }

    internal static string ReconcileName(string name,bool folder,int number)
    {
        int dot=folder?-1:name.LastIndexOf('.');
        string extension=dot>0?name[dot..]:"";
        string stem=dot>0?name[..dot]:name;
        string suffix="-"+number.ToString(CultureInfo.InvariantCulture)+"-reconcile";
        int length=Math.Min(stem.Length,255-extension.Length-suffix.Length);
        if(length>0 && char.IsHighSurrogate(stem[length-1]))length--;
        if(length<=0)throw new IOException("There isn’t enough room for the reconciliation suffix. Rename the file first.");
        return stem[..length]+suffix+extension;
    }
}
