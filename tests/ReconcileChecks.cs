using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class ReconcileChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var today=new DateTime(2026,5,4,0,0,0,DateTimeKind.Utc);
        var cv=new FileItem("A","example.person.cv-2-reconcile.docx",false,12,today);
        expect(FileReconcile.OriginalName(cv)=="example.person.cv.docx" &&
            FileReconcile.OriginalName(cv with {Name="dev-1-reconcile",IsFolder=true})=="dev" &&
            FileReconcile.OriginalName(cv with {Name="sample-reconcile.docx"})==null,"recognise generated names only");
        var newer=cv with {ModifiedUtc=today.AddDays(1)};
        expect(FileReconcile.Recency(cv,newer).StartsWith("B ") && FileReconcile.Recency(newer,cv).StartsWith("A "),
            "file dates are independent of size and comparison order");
        var pair=FileReconcile.Pairs([cv,newer with {Name="Removed"}],[newer,newer with {Name="Added"}]);
        expect(pair.Length==3 && pair[0].CanCompare && pair[0].Status.Contains("unchecked") &&
            pair.Count(t=>t.Right==null)==1 && pair.Count(t=>t.Left==null)==1,"folder comparison preserves one-sided rows");
        expect(FileReconcile.VisualScore([0,30,255],[0,30,255])==1 &&
            FileReconcile.VisualScore([0,0],[255,255])==0,"visual sample score endpoints");
        var reordered=FileReconcile.Text("windows and files","files and windows",default);
        expect(!reordered.Identical && reordered.Verdict!="Same extracted text","word overlap cannot prove identity");

        static void Word(string path,string body,string date)
        {
            using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
            void Part(string name,string value)
            {
                using var output=new StreamWriter(zip.CreateEntry(name).Open());
                output.Write(value);
            }
            Part("word/document.xml","<document><p><t>Sample CV</t></p><p><t>"+body+"</t></p></document>");
            Part("docProps/core.xml","<properties xmlns:dcterms=\"http://purl.org/dc/terms/\"><dcterms:modified>"+date+"</dcterms:modified></properties>");
            Part("word/_rels/document.xml.rels","<Relationships><Relationship TargetMode=\"External\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://example.invalid\"/></Relationships>");
        }
        string fixture=Directory.CreateDirectory(Path.Join(folder,"Comparison")).FullName;
        string a=Path.Join(fixture,"A.docx"),b=Path.Join(fixture,"B.docx");
        string video=Path.Join(fixture,"sample.mov"),second=Path.Join(fixture,"renamed.mpg");
        try
        {
            Word(a,"Designed a new desktop and managed releases","2025-01-01T00:00:00Z");
            Word(b,"Designed a new desktop","2026-01-01T00:00:00Z");
            File.SetLastWriteTimeUtc(a,today.AddDays(2));
            File.SetLastWriteTimeUtc(b,today);
            var first=FileBatch.Pick(a);
            var next=FileBatch.Pick(b);
            var revision=FileShares.Compare(first,next,default);
            expect(!revision.Identical && revision.Detail.Contains("A contains 3 more") &&
                revision.Detail.Contains("B has the later saved date") && revision.Detail.Contains("managed releases") &&
                FileReconcile.Recency(first,next).StartsWith("A "),"report word count, changed text, saved dates and filesystem dates separately");
            expect(FileBrowser.Preview(first,default)==null,"comparison leaves external-link preview rules alone");
            var bytes=new byte[600001];bytes[^1]=1;
            File.WriteAllBytes(video,bytes);File.WriteAllBytes(second,bytes);
            var one=FileBatch.Pick(video);
            var two=FileBatch.Pick(second);
            expect(FileShares.Compare(one,two,default).Identical,"identical large media despite different names and extensions");
            bytes[^1]=2;File.WriteAllBytes(second,bytes);
            expect(!FileShares.Compare(one,FileBatch.Pick(second),default).Identical,"read the final partial block");
            bool cancel=false;
            try{FileShares.Compare(one,two,new CancellationToken(true));}catch(OperationCanceledException){cancel=true;}
            expect(cancel,"cancel before accessing either file");
            bool rejected=false;
            try{FileShares.Compare(one with {FileId=Guid.NewGuid()},FileBatch.Pick(second),default);}
            catch(IOException){rejected=true;}
            expect(rejected && File.ReadAllBytes(video)[^1]==1 && File.ReadAllBytes(second)[^1]==2,"stale selection rejected and both files unchanged");
        }
        finally
        {
            foreach(var path in new[]{a,b,video,second})File.Delete(path);
            Directory.Delete(fixture);
        }
    }
}
