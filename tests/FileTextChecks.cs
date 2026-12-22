using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static class FileTextChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        string home = Directory.CreateDirectory(Path.Combine(folder, "text-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(home, "Names")).FullName;
            string content = Directory.CreateDirectory(Path.Combine(root, "Content")).FullName;
            string skip = Directory.CreateDirectory(Path.Combine(content, "Excluded")).FullName;
            string outside = Directory.CreateDirectory(Path.Combine(home, "Elsewhere")).FullName;
            var scope = new SearchFolders { Roots = [root], ContentRoots = [content], ContentExcluded = [skip] };
            string PathFor(string name) => Path.Combine(content, name);
            void Bytes(string name, byte[] value) => File.WriteAllBytes(PathFor(name), value);
            void Text(string name, string value) => File.WriteAllText(PathFor(name), value);
            void Package(string name, params (string Path, string Body)[] parts)
            {
                using var archive = ZipFile.Open(PathFor(name), ZipArchiveMode.Create);
                foreach (var (path, body) in parts)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                    writer.Write(body);
                }
            }

            const string sample = "Réseau 東京 🌿\r\nClient notes";
            Text("notes.txt", sample);
            foreach (var (name, encoding) in new (string, Encoding)[]
            {
                ("unicode.MD", new UTF8Encoding(true)), ("little.csv", Encoding.Unicode),
                ("big.json", Encoding.BigEndianUnicode)
            }) File.WriteAllText(PathFor(name), sample, encoding);
            Text("sample.cs", "class Sample {}");
            Text("settings.yaml", "units: test");
            Text("blank.txt", "   \r\n");
            Bytes("invalid.txt", [0xc0, 0x80, 0x41]);
            Bytes("broken.txt", [0xff, 0xfe, 0x41]);
            Bytes("binary.log", [0x41, 0, 0x42]);
            Text("keymaterial.txt", "-----BEGIN PRIVATE KEY-----\nfictional\n-----END PRIVATE KEY-----");
            Text("oversize.txt", new string('X', FileText.MaxBytes + 1));
            Text("too-long.txt", new string('X', FileText.MaxChars + 1));
            Text("maximum.txt", new string('X', FileText.MaxChars));
            Text("stale.txt", "first");
            Text("link.txt", "sample");
            File.WriteAllText(Path.Combine(root, "names-only.txt"), sample);
            File.WriteAllText(Path.Combine(skip, "opted-out.txt"), sample);
            File.WriteAllText(Path.Combine(outside, "outside.txt"), sample);
            const string word = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'>" +
                "<w:body><w:p><w:r><w:t>Dash</w:t></w:r><w:r><w:t>board</w:t></w:r></w:p>" +
                "<w:p><w:r><w:t>Second paragraph</w:t></w:r></w:p></w:body></w:document>";
            Package("notes.docx", ("word/document.xml", word), ("docProps/core.xml", "<t>ignored</t>"));
            Package("slides.pptx", ("ppt/slides/slide1.xml", "<a:p xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main'><a:t>Market report</a:t></a:p>"));
            Package("cells.xlsx", ("xl/sharedStrings.xml", "<sst><si><t>Overview</t></si></sst>"),
                ("xl/worksheets/sheet1.xml", "<ws><c><is><t>Forecast</t></is><f>ignored</f></c></ws>"));
            foreach (var ext in new[] { "odt", "ods", "odp" })
                Package("open." + ext, ("content.xml", "<doc xmlns:text='urn:oasis:names:tc:opendocument:xmlns:text:1.0'><text:p>Report <text:span>summary</text:span></text:p></doc>"));
            Package("macro.docx", ("word/document.xml", word), ("word/vbaProject.bin", "unused"));
            Package("external.docx", ("word/document.xml", word), ("_rels/.rels", "<Relationships><Relationship TargetMode='External' Target='https://example.test/'/></Relationships>"));
            Package("entities.docx", ("word/document.xml", "<!DOCTYPE doc [<!ENTITY item 'hello'>]><doc><t>&item;</t></doc>"));
            Package("traversal.docx", ("word/document.xml", word), ("../outside.txt", "unused"));
            Package("duplicate.docx", ("word/document.xml", word), ("word/document.xml", word));
            Package("expanded.docx", ("word/document.xml", word), ("media/large", new string('X', 8 * 1024 * 1024)));
            Package("many.docx", Enumerable.Range(0, 513).Select(i => (i.ToString(), "unused")).ToArray());
            Text("corrupt.docx", "plain text");

            var files = FileInventory.Scan([root, outside], CancellationToken.None).Files.ToDictionary(file => file.Name);
            string? Read(string name) => FileText.Read(files[name], scope, CancellationToken.None);
            foreach (string name in new[] { "notes.txt", "unicode.MD", "little.csv", "big.json" })
                expect(Read(name) == sample, "strict supported text encodings preserve Unicode and line endings");
            expect(Read("sample.cs") == "class Sample {}" && Read("settings.yaml") == "units: test", "source and config text");
            expect(Read("maximum.txt")?.Length == FileText.MaxChars, "exact character limit is permitted");
            foreach (string name in new[] { "blank.txt", "invalid.txt", "broken.txt", "binary.log", "keymaterial.txt",
                "oversize.txt", "too-long.txt", "names-only.txt", "opted-out.txt", "outside.txt" })
                expect(Read(name) == null, "skip invalid, sensitive, oversized or excluded text: " + name);
            foreach (string name in new[] { "id_rsa.txt", "secrets.json", "credentials.csv", ".env", "test.key",
                "private.key.txt", "tokens.yaml", "vault.json", "test.pfx", "example.pdf", "example.xlsm", "example.docm" })
                expect(!FileText.Supported(files["notes.txt"] with { FullPath = PathFor(name) }), "skip sensitive or unsupported names");
            expect(Read("notes.docx") == "Dashboard\nSecond paragraph", "Word text joins runs and omits document metadata");
            expect(Read("slides.pptx") == "Market report", "PowerPoint slide text");
            expect(Read("cells.xlsx") == "Overview\nForecast", "Excel shared strings and inline cell text without formulas");
            foreach (var ext in new[] { "odt", "ods", "odp" }) expect(Read("open." + ext) == "Report summary", "OpenDocument paragraphs");
            foreach (var name in new[] { "macro", "external", "entities", "traversal", "duplicate", "expanded", "many", "corrupt" })
                expect(Read(name + ".docx") == null, "reject malformed, active or excessive archive: " + name);

            var known = files["notes.txt"];
            expect(FileText.Read(known, scope with { ContentRoots = [] }, default) == null &&
                FileText.Read(known, scope with { Roots = [outside] }, default) == null &&
                FileText.Read(known, scope with { Excluded = [content] }, default) == null,
                "revoking folder or content selection blocks reads of old inventory entries");
            expect(FileText.Read(known with { Size = known.Size - 1 }, scope, default) == null &&
                FileText.Read(known with { Modified = known.Modified.AddSeconds(-1) }, scope, default) == null &&
                FileText.Read(known with { Volume = known.Volume + 1 }, scope, default) == null &&
                FileText.Read(known with { FileId = Guid.NewGuid() }, scope, default) == null,
                "validate size, last-write time, volume and identity");
            var old = files["stale.txt"];
            File.Move(old.FullPath, old.FullPath + ".previous");
            Text("stale.txt", "other");
            File.SetLastWriteTimeUtc(old.FullPath, old.Modified.UtcDateTime);
            expect(Read("stale.txt") == null, "reject replaced file even with identical size and time");
            if (CreateHardLinkW(Path.Combine(outside, "linked.txt"), PathFor("link.txt"), 0))
                expect(Read("link.txt") == null, "deny multi-linked files before reading content");
            else
            {
                int error = Marshal.GetLastPInvokeError();
                if (error is not (1 or 5 or 50 or 1314)) throw new IOException($"Hard link fixture error {error}.");
                Console.WriteLine($"Skipped hard link fixture on restricted storage (Windows error {error}).");
            }
            bool cancelled = false;
            try { FileText.Read(known, scope, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            expect(cancelled, "propagate cancellation");
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newName, string existing, nint security);
}
