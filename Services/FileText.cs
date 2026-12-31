using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace Daybreak;

internal static class FileText
{
    internal const int MaxBytes = 2 * 1024 * 1024, MaxChars = 512 * 1024;
    private const int MaxEntries = 512, MaxExpanded = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly UnicodeEncoding LittleEndian = new(false, true, true), BigEndian = new(true, true, true);
    private static readonly HashSet<string> Plain = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".text", ".md", ".mdx", ".markdown", ".rst", ".adoc", ".log", ".csv", ".tsv", ".tex",
        ".json", ".jsonc", ".jsonl", ".ndjson", ".xml", ".xaml", ".yaml", ".yml", ".toml", ".ini",
        ".cfg", ".conf", ".config", ".properties", ".html", ".htm", ".css", ".less", ".scss", ".sass",
        ".sql", ".graphql", ".proto", ".cs", ".fs", ".vb", ".csproj", ".fsproj", ".vbproj", ".sln",
        ".slnx", ".props", ".targets", ".resx", ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".vue",
        ".svelte", ".php", ".py", ".pyi", ".rb", ".java", ".kt", ".kts", ".swift", ".go", ".rs", ".lua",
        ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".m", ".mm", ".dart", ".r", ".scala", ".pl",
        ".ps1", ".psm1", ".bat", ".cmd", ".sh", ".bash", ".zsh"
    };
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".pptx", ".xlsx", ".odt", ".odp", ".ods" };
    private static readonly HashSet<string> Named = new(StringComparer.OrdinalIgnoreCase)
        { "README", "LICENSE", "Makefile", "Dockerfile" };
    private static readonly string[] Sensitive =
    [
        "password", "passwd", "passphrase", "secret", "credential", "privatekey", "private-key", "private_key",
        "apikey", "api-key", "api_key", "serviceaccount", "service-account", "service_account", "id_rsa",
        "id_dsa", "id_ecdsa", "id_ed25519", "keychain", "keystore", "access_token", "access-token", "accesstoken"
    ];

    internal static bool Supported(SearchFile file)
    {
        if (file is not { Size: > 0 and <= MaxBytes } || string.IsNullOrEmpty(file.FullPath)) return false;
        string name = file.Name;
        string ext = Path.GetExtension(name);
        if (!Plain.Contains(ext) && !Documents.Contains(ext) && !Named.Contains(name)) return false;
        if (name.StartsWith('.') || name.StartsWith("~$", StringComparison.Ordinal) ||
            name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            return false;
        foreach (string term in Sensitive)
            if (file.FullPath.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string part in name.Split('.', '-', '_', ' '))
            if (part.ToLowerInvariant() is "key" or "keys" or "pem" or "pfx" or "env" or "auth" or "token" or "tokens" or
                "cookies" or "vault" or "kubeconfig" or "nuget") return false;
        return true;
    }

    internal static string? Read(SearchFile file, SearchFolders scope, CancellationToken token) =>
        ReadCore(file, scope, null, token);

    internal static string? Preview(FileItem item, CancellationToken token,Action<DateTimeOffset>? wordDate=null)
    {
        token.ThrowIfCancellationRequested();
        if (item.IsFolder || string.IsNullOrEmpty(item.Path)) return null;
        var file = new SearchFile(Path.GetDirectoryName(item.Path) ?? "", item.Path, item.ModifiedUtc, item.Size)
            { Volume = item.Volume, FileId = item.FileId };
        return ReadCore(file, null, item, token,wordDate);
    }

    private static string? ReadCore(SearchFile file, SearchFolders? scope, FileItem? selected, CancellationToken token,
        Action<DateTimeOffset>? wordDate=null)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!Supported(file) || (selected == null && (scope == null || !scope.AllowsContent(file.FullPath)))) return null;
            int length = (int)file.Size;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                var destination = buffer.AsSpan(0, length);
                bool verified = selected != null
                    ? FileBrowser.CheckCurrent(selected, destination, token)
                    : FileInventory.ReadContent(file, scope!, destination, token);
                if (!verified) return null;
                token.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(file.Name).ToLowerInvariant();
                string? text = Documents.Contains(ext) ? Document(buffer, length, ext, token,ext==".docx"?wordDate:null) : Decode(buffer.AsSpan(0, length));
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(text) || text.Length > MaxChars ||
                    (text.Contains("-----BEGIN", StringComparison.OrdinalIgnoreCase) &&
                     text.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))) return null;
                foreach (char c in text)
                    if (char.IsControl(c) && c is not ('\r' or '\n' or '\t' or '\f')) return null;
                token.ThrowIfCancellationRequested();
                return text;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string? Decode(ReadOnlySpan<byte> data)
    {
        Encoding encoding = Utf8;
        if (data.StartsWith(Utf8Bom)) data = data[3..];
        else if (data.StartsWith(LittleEndian.Preamble)) { encoding = LittleEndian; data = data[2..]; }
        else if (data.StartsWith(BigEndian.Preamble)) { encoding = BigEndian; data = data[2..]; }
        return encoding.GetCharCount(data) > MaxChars ? null : encoding.GetString(data);
    }

    private static ReadOnlySpan<byte> Utf8Bom => [0xef, 0xbb, 0xbf];

    private static string? Document(byte[] buffer, int length, string ext, CancellationToken token,Action<DateTimeOffset>? wordDate)
    {
        // Bound the central directory before ZipArchive allocates entries. Simple single-disk,
        // non-ZIP64 packages only. Never extract to disk or resolve a relationship target.
        if (length < 22 || !buffer.AsSpan(0, 4).SequenceEqual("PK\u0003\u0004"u8)) return null;
        var end = buffer.AsSpan(length - 22, 22);
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        if (!end[..4].SequenceEqual("PK\u0005\u0006"u8) || entries is 0 or > MaxEntries ||
            BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) != entries ||
            BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != 0 ||
            (long)BinaryPrimitives.ReadUInt32LittleEndian(end[12..]) + BinaryPrimitives.ReadUInt32LittleEndian(end[16..]) != length - 22)
            return null;

        using var source = new MemoryStream(buffer, 0, length, writable: false);
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        if (zip.Entries.Count != entries) return null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = new StringBuilder();
        int remaining = MaxExpanded, nodes = 150_000;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string path = entry.FullName;
            if (entry.Length < 0 || entry.Length > remaining || path.Length is 0 or > 512 || !seen.Add(path) ||
                path[0] == '/' || path.IndexOfAny(['\\', ':', '\0']) >= 0 || path.Split('/').Any(s => s is "." or "..") ||
                path.Contains("vba", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("xl/macrosheets/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Basic/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase)) return null;
            remaining -= (int)entry.Length;
            bool properties=wordDate!=null && path=="docProps/core.xml";
            bool relationships=path.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);
            bool metadata = properties || path == "[Content_Types].xml" || relationships;
            if (!metadata && !TextPart(ext, path)) continue;
            if (entry.Length is 0 or > MaxBytes) return null;
            if (!metadata && output.Length > 0 && output[^1] != '\n') output.Append('\n');
            if (!ReadXml(entry, metadata ? "" : ext, output, ref nodes, token,
                properties?wordDate:null,relationships && wordDate!=null)) return null;
        }
        return output.ToString().Trim();
    }

    private static bool TextPart(string ext, string path) => ext switch
    {
        ".docx" => path == "word/document.xml",
        ".pptx" => Numbered(path, "ppt/slides/slide"),
        ".xlsx" => path == "xl/sharedStrings.xml" || Numbered(path, "xl/worksheets/sheet"),
        _ => path == "content.xml"
    };

    private static bool Numbered(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal) &&
        path.Length > prefix.Length + 4 && !path.AsSpan(prefix.Length, path.Length - prefix.Length - 4).ContainsAnyExceptInRange('0', '9');

    private static bool ReadXml(ZipArchiveEntry entry, string ext, StringBuilder output, ref int nodes, CancellationToken token,
        Action<DateTimeOffset>? wordDate,bool comparisonRelationships)
    {
        // Check the real decoded length too. Do not trust the sizes declared in a ZIP header.
        int size = (int)entry.Length;
        byte[] bytes = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            using var compressed = entry.Open();
            for (int offset = 0; offset < size;)
            {
                token.ThrowIfCancellationRequested();
                int count = compressed.Read(bytes, offset, Math.Min(32768, size - offset));
                if (count == 0) return false;
                offset += count;
            }
            if (compressed.ReadByte() != -1) return false;
            using var stream = new MemoryStream(bytes, 0, size, writable: false);
            using var xml = XmlReader.Create(stream, new XmlReaderSettings
            {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxBytes,
                MaxCharactersFromEntities = 4096, IgnoreComments = true, IgnoreProcessingInstructions = true
            });
            int capture = -1;
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                if (--nodes < 0 || xml.Depth > 64 || xml.AttributeCount > 128) return false;
                if (xml.NodeType == XmlNodeType.Element)
                {
                    // Reconcile can read the visible text of a CV with hyperlinks.
                    // No relationship is resolved. Search and preview retain the stricter rule.
                    bool hyperlink=comparisonRelationships && xml.LocalName=="Relationship" &&
                        xml.GetAttribute("Type")=="http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";
                    if ((!hyperlink && xml.GetAttribute("TargetMode")?.Equals("External", StringComparison.OrdinalIgnoreCase) == true) ||
                        xml.GetAttribute("ContentType")?.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) == true ||
                        xml.LocalName == "script") return false;
                    if(wordDate!=null && xml.LocalName=="modified" && xml.NamespaceURI=="http://purl.org/dc/terms/" &&
                        DateTimeOffset.TryParse(xml.ReadString(),System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeUniversal,out var saved))wordDate(saved);
                    if (ext == "") continue;
                    string name = xml.LocalName;
                    bool odf = ext is ".odt" or ".ods" or ".odp";
                    bool paragraph = odf ? name is "p" or "h" : name is "p" or "si" or "c" or "br" or "tab";
                    if (paragraph && output.Length > 0 && output[^1] != '\n') output.Append('\n');
                    if (capture < 0 && !xml.IsEmptyElement && (odf ? paragraph : name == "t")) capture = xml.Depth;
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == capture) capture = -1;
                else if (capture >= 0 && xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or
                    XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                {
                    if (xml.Value.Length > MaxChars - output.Length) return false;
                    output.Append(xml.Value);
                }
                if (output.Length > MaxChars) return false;
            }
            return true;
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
    }
}
