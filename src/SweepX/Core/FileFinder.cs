using System.IO.Compression;
using System.Text;
using System.Xml;

namespace SweepX.Core;

public sealed class FindResult
{
    public required string FullPath { get; init; }
    public string FileName => Path.GetFileName(FullPath);
    public string Folder => Path.GetDirectoryName(FullPath) ?? "";
    public required string Kind { get; init; }       // W, X, P, T, N
    public required string Snippet { get; init; }
    public int Matches { get; init; }
    public DateTime Modified { get; init; }
    public string Info => $"{Matches} تطابق • {Modified:yyyy/MM/dd}";
}

public sealed class FindOptions
{
    public string Query { get; set; } = "";
    public List<string> Roots { get; set; } = new();
    public bool Word { get; set; } = true;
    public bool Excel { get; set; } = true;
    public bool PowerPoint { get; set; } = true;
    public bool Text { get; set; } = true;
    public bool FileNames { get; set; } = true;
    public bool SmartArabic { get; set; } = true;
    public long MaxFileBytes { get; set; } = 60L * 1024 * 1024;
}

/// <summary>Searches text INSIDE Word, Excel, PowerPoint and text files (Arabic-aware).</summary>
public static class FileFinder
{
    static FileFinder()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    private static readonly string[] WordExt = { ".docx", ".docm", ".dotx", ".doc", ".rtf", ".odt" };
    private static readonly string[] ExcelExt = { ".xlsx", ".xlsm", ".xltx", ".xls", ".csv", ".ods" };
    private static readonly string[] PptExt = { ".pptx", ".pptm", ".ppt", ".odp" };
    private static readonly string[] TextExt =
    {
        ".txt", ".log", ".md", ".json", ".xml", ".html", ".htm", ".ini", ".cfg", ".conf", ".yaml", ".yml",
        ".cs", ".py", ".js", ".ts", ".java", ".c", ".cpp", ".h", ".php", ".sql", ".bat", ".ps1", ".css", ".srt", ".tsv",
    };

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin", "$RECYCLE.BIN",
        "System Volume Information", "node_modules", ".git", ".vs", "bin", "obj", "Recovery", "PerfLogs", "MSOCache",
    };

    public static string KindOf(string path)
    {
        string e = Path.GetExtension(path).ToLowerInvariant();
        if (WordExt.Contains(e)) return "W";
        if (ExcelExt.Contains(e)) return "X";
        if (PptExt.Contains(e)) return "P";
        if (TextExt.Contains(e)) return "T";
        return "N";
    }

    // ───────────────────────── normalization ─────────────────────────

    /// <summary>Lower-cases and (smart) removes Arabic diacritics/tatweel and unifies alef/yaa/taa-marbuta forms.
    /// map[i] = index in the original string of normalized char i.</summary>
    public static string Normalize(string s, bool smart, out int[] map)
    {
        var sb = new StringBuilder(s.Length);
        var m = new List<int>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (smart)
            {
                if ((c >= 'ً' && c <= 'ٟ') || c == 'ٰ' || c == 'ـ' || c == '‌' || c == '‍' || c == '‏' || c == '‎')
                    continue;
                c = c switch
                {
                    'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                    'ى' => 'ي',
                    'ئ' => 'ي',
                    'ؤ' => 'و',
                    'ة' => 'ه',
                    'ک' => 'ك',
                    'ی' => 'ي',
                    _ => c,
                };
                if (char.IsWhiteSpace(c))
                {
                    if (sb.Length > 0 && sb[^1] == ' ') continue;
                    c = ' ';
                }
            }
            sb.Append(char.ToLowerInvariant(c));
            m.Add(i);
        }
        map = m.ToArray();
        return sb.ToString();
    }

    public static string Normalize(string s, bool smart) => Normalize(s, smart, out _);

    // ───────────────────────── text extraction ─────────────────────────

    public static string ExtractText(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".docx": case ".docm": case ".dotx":
                return ZipXmlText(path, e => e.StartsWith("word/") && e.EndsWith(".xml") && !e.Contains("/_rels/")
                    && (e.Contains("document") || e.Contains("header") || e.Contains("footer") || e.Contains("footnotes") || e.Contains("endnotes") || e.Contains("comments")));
            case ".pptx": case ".pptm":
                return ZipXmlText(path, e => (e.StartsWith("ppt/slides/slide") || e.StartsWith("ppt/notesSlides/")) && e.EndsWith(".xml"));
            case ".xlsx": case ".xlsm": case ".xltx":
                return XlsxText(path);
            case ".odt": case ".ods": case ".odp":
                return ZipXmlText(path, e => e == "content.xml", odf: true);
            case ".doc": case ".xls": case ".ppt":
                return BinaryOfficeText(path);
            default:
                return ReadTextFile(path);
        }
    }

    private static string ZipXmlText(string path, Func<string, bool> pick, bool odf = false)
    {
        var sb = new StringBuilder();
        using var zip = ZipFile.OpenRead(path);
        foreach (var e in zip.Entries.Where(e => pick(e.FullName)).OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            using var s = e.Open();
            AppendXmlText(s, sb, odf);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true,
    };

    /// <summary>Text of all &lt;t&gt; elements (Word w:t, PowerPoint a:t, Excel t), with paragraph breaks.
    /// OpenDocument files keep text directly inside their elements, so every text node is taken.</summary>
    private static void AppendXmlText(Stream s, StringBuilder sb, bool odf = false)
    {
        using var r = XmlReader.Create(s, XmlSettings);
        r.Read();
        while (!r.EOF)
        {
            if (r.NodeType == XmlNodeType.Element && !odf && r.LocalName == "t" && !r.IsEmptyElement)
            {
                sb.Append(r.ReadElementContentAsString()); // already moves to the next node
                continue;
            }
            switch (r.NodeType)
            {
                case XmlNodeType.Element:
                    if (r.LocalName == "tab" || (odf && r.LocalName == "s")) sb.Append(' ');
                    else if (r.LocalName == "br" || r.LocalName == "cr" || r.LocalName == "line-break") sb.Append('\n');
                    break;
                case XmlNodeType.Text:
                case XmlNodeType.SignificantWhitespace:
                    if (odf) sb.Append(r.Value);
                    break;
                case XmlNodeType.EndElement:
                    if (IsBreak(r.LocalName)) sb.Append('\n');
                    break;
            }
            r.Read();
        }
    }

    private static bool IsBreak(string localName) => localName is "p" or "si" or "tr" or "h" or "table-row";

    private static string XlsxText(string path)
    {
        var sb = new StringBuilder();
        using var zip = ZipFile.OpenRead(path);
        var ss = zip.GetEntry("xl/sharedStrings.xml");
        if (ss != null)
        {
            using var s = ss.Open();
            AppendXmlText(s, sb);
            sb.Append('\n');
        }
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet") && e.FullName.EndsWith(".xml")))
        {
            using var s = e.Open();
            using var r = XmlReader.Create(s, XmlSettings);
            string? cellType = null;
            r.Read();
            while (!r.EOF)
            {
                if (r.NodeType == XmlNodeType.Element && !r.IsEmptyElement
                    && ((r.LocalName == "v" && cellType != "s") || r.LocalName == "t"))
                {
                    sb.Append(r.ReadElementContentAsString()).Append(' ');
                    continue;
                }
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "c") cellType = r.GetAttribute("t");
                else if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "row") sb.Append('\n');
                r.Read();
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Old binary .doc/.xls/.ppt: read the text that is stored as UTF-16 or 8-bit runs.</summary>
    private static string BinaryOfficeText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var sb = new StringBuilder();
        for (int off = 0; off < 2; off++)
        {
            var run = new StringBuilder();
            for (int i = off; i + 1 < bytes.Length; i += 2)
            {
                char c = (char)(bytes[i] | (bytes[i + 1] << 8));
                bool ok = (c >= 0x20 && c < 0x7F) || (c >= 0x0600 && c <= 0x06FF) || c == '\r' || c == '\n' || c == '\t' || (c >= 0xA0 && c < 0x250);
                if (ok) run.Append(c);
                else { if (run.Length >= 3) sb.Append(run).Append('\n'); run.Clear(); }
            }
            if (run.Length >= 3) sb.Append(run).Append('\n');
        }
        // 8-bit runs (Windows-1256 covers Arabic and Latin)
        var enc = Encoding.GetEncoding(1256);
        int start = -1;
        for (int i = 0; i <= bytes.Length; i++)
        {
            bool printable = i < bytes.Length && (bytes[i] >= 0x20 || bytes[i] == 9 || bytes[i] == 10 || bytes[i] == 13) && bytes[i] != 0x7F;
            if (printable) { if (start < 0) start = i; }
            else if (start >= 0)
            {
                if (i - start >= 4) sb.Append(enc.GetString(bytes, start, i - start)).Append('\n');
                start = -1;
            }
        }
        return sb.ToString();
    }

    public static string ReadTextFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1256).GetString(bytes); }
    }

    // ───────────────────────── search ─────────────────────────

    private static bool Wanted(string path, FindOptions o)
    {
        string k = KindOf(path);
        return (k == "W" && o.Word) || (k == "X" && o.Excel) || (k == "P" && o.PowerPoint) || (k == "T" && o.Text);
    }

    private static IEnumerable<string> Files(string root, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System, RecurseSubdirectories = false };
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            List<string> files, dirs;
            try
            {
                files = Directory.EnumerateFiles(dir, "*", opts).ToList();
                dirs = Directory.EnumerateDirectories(dir, "*", opts).ToList();
            }
            catch { continue; }
            foreach (var f in files) yield return f;
            foreach (var d in dirs)
                if (!SkipDirs.Contains(Path.GetFileName(d)) && !Path.GetFileName(d).StartsWith("~$")) stack.Push(d);
        }
    }

    /// <summary>Searches all roots; onResult/onProgress are called from worker threads.</summary>
    public static (int Scanned, int Found) Search(FindOptions o, Action<FindResult> onResult, Action<int, string>? onProgress, CancellationToken ct)
    {
        string q = Normalize(o.Query.Trim(), o.SmartArabic);
        if (q.Length == 0) return (0, 0);
        int scanned = 0, found = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var all = o.Roots.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(r => Files(r, ct));
        var po = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) };
        try
        {
            Parallel.ForEach(all, po, path =>
            {
                lock (seen) { if (!seen.Add(path)) return; }
                string name = Path.GetFileName(path);
                if (name.StartsWith("~$")) return; // Office lock files
                int n = Interlocked.Increment(ref scanned);
                if (n % 50 == 0) onProgress?.Invoke(n, path);

                bool content = Wanted(path, o);
                bool nameHit = o.FileNames && Normalize(name, o.SmartArabic).Contains(q);
                if (!content && !nameHit) return;

                string snippet = "";
                int count = 0;
                if (content)
                {
                    try
                    {
                        var fi = new FileInfo(path);
                        if (fi.Length <= o.MaxFileBytes)
                        {
                            string text = ExtractText(path);
                            (count, snippet) = FindIn(text, q, o.SmartArabic);
                        }
                    }
                    catch { /* locked, encrypted or corrupt: skip */ }
                }
                if (count == 0 && !nameHit) return;
                if (count == 0) snippet = "الاسم يطابق البحث";

                DateTime mod = DateTime.MinValue;
                try { mod = File.GetLastWriteTime(path); } catch { }
                Interlocked.Increment(ref found);
                onResult(new FindResult { FullPath = path, Kind = KindOf(path), Snippet = snippet, Matches = Math.Max(count, 1), Modified = mod });
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (AggregateException ae) when (ae.InnerExceptions.All(e => e is OperationCanceledException)) { throw new OperationCanceledException(); }
        onProgress?.Invoke(scanned, "");
        return (scanned, found);
    }

    /// <summary>Counts matches and builds a snippet around the first one (from the original text).</summary>
    public static (int Count, string Snippet) FindIn(string text, string normalizedQuery, bool smart)
    {
        string norm = Normalize(text, smart, out var map);
        int idx = norm.IndexOf(normalizedQuery, StringComparison.Ordinal);
        if (idx < 0) return (0, "");
        int count = 0;
        for (int i = idx; i >= 0 && count < 9999; i = norm.IndexOf(normalizedQuery, i + normalizedQuery.Length, StringComparison.Ordinal))
            count++;

        int oStart = map[idx];
        int oEnd = map[Math.Min(idx + normalizedQuery.Length - 1, map.Length - 1)] + 1;
        int from = Math.Max(0, oStart - 60), to = Math.Min(text.Length, oEnd + 60);
        string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ");
        string snippet = (from > 0 ? "…" : "") + Clean(text[from..oStart]) + "«" + Clean(text[oStart..oEnd]) + "»" + Clean(text[oEnd..to]) + (to < text.Length ? "…" : "");
        return (count, snippet.Trim());
    }
}
