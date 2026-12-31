using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal sealed record Comparison(string Verdict,string Detail,bool Identical=false);
internal sealed record FilePair(FileItem? Left,FileItem? Right)
{
    public string Name=>(Left??Right)!.Name;
    public string Status=>Left==null?"Only in B":Right==null?"Only in A":
        Left.IsFolder!=Right.IsFolder?"Different types":Left.IsFolder?"Two folders":
        Left.Size==Right.Size?"Same size · unchecked":"Different sizes";
    public bool CanCompare=>Left!=null && Right!=null && Left.IsFolder==Right.IsFolder;
}

internal static class FileReconcile
{
    internal static string? OriginalName(FileItem row)
    {
        string extension=row.IsFolder || row.Name.LastIndexOf('.')<=0?"":Path.GetExtension(row.Name);
        string stem=row.Name[..(row.Name.Length-extension.Length)];
        const string suffix="-reconcile";
        if(!stem.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))return null;
        var head=stem[..^suffix.Length];
        int dash=head.LastIndexOf('-');
        if(dash<1 || dash==head.Length-1 || head.AsSpan(dash+1).ContainsAnyExceptInRange('0','9'))return null;
        return head[..dash]+extension;
    }

    internal static FilePair[] Pairs(FileItem[] left,FileItem[] right)
    {
        // Never collapse two distinct case-sensitive names into one result.
        var remaining=right.ToLookup(i=>i.Name,StringComparer.OrdinalIgnoreCase);
        var used=new HashSet<FileItem>(ReferenceEqualityComparer.Instance);
        var pairs=new List<FilePair>();
        foreach(var a in left)
        {
            var matches=remaining[a.Name];
            var b=matches.FirstOrDefault(t=>t.Name==a.Name && !used.Contains(t));
            if(b==null && matches.Count()==1 && !used.Contains(matches.First()))b=matches.First();
            if(b!=null)used.Add(b);
            pairs.Add(new(a,b));
        }
        pairs.AddRange(right.Where(i=>!used.Contains(i)).Select(i=>new FilePair(null,i)));
        return pairs.OrderByDescending(p=>p.CanCompare).ThenBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string Recency(FileItem a,FileItem b)
    {
        if(a.ModifiedUtc==b.ModifiedUtc)return "Both have the same modification time.";
        return (a.ModifiedUtc>b.ModifiedUtc?"A":"B")+" was modified more recently. A timestamp alone cannot establish which version is better.";
    }

    internal static Comparison Text(string a,string b,CancellationToken token)
    {
        static string[] Words(string text)
        {
            var chars=text.ToCharArray();
            for(int i=0;i<chars.Length;i++)if(!char.IsLetterOrDigit(chars[i]))chars[i]=' ';
            return new string(chars).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        }
        token.ThrowIfCancellationRequested();
        var left=Words(a);
        var right=Words(b);
        string stats=$"A   {left.Length:N0} words   ·   {a.Length:N0} characters\nB   {right.Length:N0} words   ·   {b.Length:N0} characters";
        if(a==b)return new("Same extracted text",stats+"\n\nThe files differ. Formatting, images or document properties may have changed.");
        var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var word in left)counts[word]=counts.GetValueOrDefault(word)+1;
        int common=0;
        foreach(var word in right)
        {
            token.ThrowIfCancellationRequested();
            if(counts.TryGetValue(word,out int n) && n>0){common++;counts[word]=n-1;}
        }
        int delta=left.Length-right.Length;
        string more=delta==0?"Same word count.":$"{(delta>0?"A":"B")} contains {Math.Abs(delta):N0} more words.";
        double overlap=2d*common/Math.Max(1,left.Length+right.Length);
        string summary=$"{stats}\n\n{more}   {overlap:P0} word overlap.\n"+
            $"Unmatched words   A {left.Length-common:N0}   ·   B {right.Length-common:N0}\n"+
            "Overlap ignores order, case and punctuation. The extracted text differs.";
        var linesA=a.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        var linesB=b.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        static string Snippet(string[] one,string[] other)
        {
            var first=one.Except(other,StringComparer.Ordinal).FirstOrDefault();
            return first==null?"":first.Length>220?first[..220]+"…":first;
        }
        var onlyA=Snippet(linesA,linesB);
        var onlyB=Snippet(linesB,linesA);
        if(onlyA!="")summary+="\n\nExample unique to A\n"+onlyA;
        if(onlyB!="")summary+="\n\nExample unique to B\n"+onlyB;
        return new(overlap>=.65?"Similar text · different versions":"Different text",summary);
    }

    // Scores describe only a pair of decoded visual samples. They are never
    // used as an equality test or as input to copy, move or deletion.
    internal static double VisualScore(byte[] a,byte[] b)
    {
        if(a.Length!=b.Length || a.Length==0)return 0;
        double error=0;
        for(int i=0;i<a.Length;i++){double d=a[i]-b[i];error+=d*d;}
        return Math.Clamp(1-Math.Sqrt(error/a.Length)/255,0,1);
    }
}

internal static partial class FileShares
{
    // Explicit, read-only comparison. Both streams and their containing paths
    // remain pinned throughout the comparison. No indexing or background walk.
    internal static Comparison Compare(FileItem a,FileItem b,CancellationToken token,
        Func<SafeFileHandle,SafeFileHandle,Comparison?>? media=null,Action<long>? progress=null)
    {
        token.ThrowIfCancellationRequested();
        using var cpu=DaybreakCpu.Measure(CpuArea.Files);
        if(a.IsFolder || b.IsFolder || a.FileId==Guid.Empty || b.FileId==Guid.Empty ||
            Normalize(a.Path)!=a.Path || Normalize(b.Path)!=b.Path || a.Path==b.Path)
            throw new IOException("Select two different files.");
        using var one=Pin(Path.GetDirectoryName(a.Path)!,token);
        using var two=Pin(Path.GetDirectoryName(b.Path)!,token);
        using var input=OpenChecked(a.Path,1,FileShare.Read,out var ai);
        using var output=OpenChecked(b.Path,1,FileShare.Read,out var bi);
        if((a.OnShare?Inspect(a.Path,ai):FileOperations.Pick(a.Path))!=a ||
           (b.OnShare?Inspect(b.Path,bi):FileOperations.Pick(b.Path))!=b)
            throw new IOException("A selected file changed. Refresh and compare again.");
        if(a.Size==b.Size && FileOperations.SameBytes(input,output,a.Size,token,progress))
            return new("Exact content match","Every byte of the two file contents matched. Names, dates and other file properties can differ.",true);
        token.ThrowIfCancellationRequested();
        DateTimeOffset? savedA=null,savedB=null;
        if(FileText.Preview(a,token,d=>savedA=d) is {} textA && FileText.Preview(b,token,d=>savedB=d) is {} textB)
        {
            var comparison=FileReconcile.Text(textA,textB,token);
            if(savedA!=null && savedB!=null)
            {
                string order=savedA==savedB?"Same saved date.":(savedA>savedB?"A":"B")+" has the later saved date.";
                string dates=$"Word document properties   ·   {order}\nA   {savedA.Value.ToLocalTime():g}     B   {savedB.Value.ToLocalTime():g}";
                return comparison with {Detail=dates+"\n\n"+comparison.Detail};
            }
            return comparison;
        }
        return media?.Invoke(input,output)??new("Different file contents",
            "The files differ. No supported text or visual comparison was available. Both versions have been kept.");
    }
}
