using System.IO.Compression;
using System.Text;
using System.Windows;
using SweepX.Core;

namespace SweepX;

public static partial class SelfTest
{
    private static List<Threat>? _lastThreats;
    private static string? _corpus;

    private static void FeatureTests(string sandbox)
    {
        Section("Virus shield: command heuristics", () =>
        {
            Check("wscript+vbs flagged", VirusShield.IsBadCommand(@"C:\Windows\System32\wscript.exe x.vbs"));
            Check("powershell -enc flagged", VirusShield.IsBadCommand("powershell -w hidden -enc SQBFAFgA"));
            Check("mshta flagged", VirusShield.IsBadCommand("mshta vbscript:Execute(\"x\")"));
            Check("cmd /c flagged", VirusShield.IsBadCommand("cmd.exe /c start x.exe"));
            Check("Chrome NOT flagged", !VirusShield.IsBadCommand("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" --no-startup-window"));
            Check("OneDrive NOT flagged", !VirusShield.IsBadCommand("\"C:\\Users\\a\\AppData\\Local\\Microsoft\\OneDrive\\OneDrive.exe\" /background"));
            Check("Discord NOT flagged", !VirusShield.IsBadCommand("C:\\Users\\a\\AppData\\Local\\Discord\\Update.exe --processStart Discord.exe"));
            Check("json path NOT flagged", !VirusShield.IsBadCommand("app.exe --config C:\\x\\settings.json"));
        });

        Section("Virus shield: fake infected USB (shortcut virus)", () =>
        {
            string usb = Path.Combine(sandbox, "FAKE-USB");
            string photos = Path.Combine(usb, "Photos");
            Directory.CreateDirectory(photos);
            File.WriteAllText(Path.Combine(photos, "family.txt"), "my precious file");
            new DirectoryInfo(photos).Attributes = FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System;

            string vbs = Path.Combine(usb, "x.vbs");
            File.WriteAllText(vbs, "' SweepX harmless test file - does nothing");
            File.SetAttributes(vbs, FileAttributes.Hidden | FileAttributes.System);
            File.WriteAllText(Path.Combine(usb, "autorun.inf"), "[autorun]\r\nopen=wscript.exe x.vbs\r\n");
            File.WriteAllText(Path.Combine(usb, "report.docx"), "not really a docx");
            string thumbs = Path.Combine(usb, "Thumbs.db");
            File.WriteAllText(thumbs, "t");
            File.SetAttributes(thumbs, FileAttributes.Hidden);

            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic bad = shell.CreateShortcut(Path.Combine(usb, "Photos.lnk"));
            bad.TargetPath = Shell.SystemExe("wscript.exe");
            bad.Arguments = "x.vbs";
            bad.Save();
            dynamic good = shell.CreateShortcut(Path.Combine(usb, "Readme.lnk"));
            good.TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
            good.Save();

            var found = VirusShield.ScanRoot(usb, usbMode: true, CancellationToken.None);
            foreach (var t in found) Out.AppendLine($"   found: {t.Kind} {t.Path} — {t.Detail}");
            Check("4 threats found", found.Count == 4, found.Count.ToString());
            Check("autorun.inf detected", found.Any(t => t.Kind == ThreatKind.Autorun));
            Check("fake Photos.lnk detected", found.Any(t => t.Kind == ThreatKind.ShortcutVirus && t.Path.EndsWith("Photos.lnk")));
            Check("hidden x.vbs detected", found.Any(t => t.Kind == ThreatKind.Script && t.Path.EndsWith("x.vbs")));
            Check("hidden Photos folder to unhide", found.Any(t => t.Kind == ThreatKind.HiddenItem && t.Path.EndsWith("Photos")));
            Check("Readme.lnk (notepad) NOT flagged", !found.Any(t => t.Path.EndsWith("Readme.lnk")));
            Check("Thumbs.db NOT flagged", !found.Any(t => t.Path.EndsWith("Thumbs.db")));
            Check("family.txt NOT flagged separately", !found.Any(t => t.Path.EndsWith("family.txt")));

            VirusShield.Fix(found);
            _lastThreats = found;
            Check("all fixed", found.All(t => t.Result?.StartsWith("✓") == true), string.Join(" | ", found.Select(t => t.Result)));
            Check("Photos folder visible again", (new DirectoryInfo(photos).Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0);
            Check("YOUR FILE SURVIVED (family.txt)", File.ReadAllText(Path.Combine(photos, "family.txt")) == "my precious file");
            Check("fake shortcut removed", !File.Exists(Path.Combine(usb, "Photos.lnk")));
            Check("virus script removed", !File.Exists(vbs));
            Check("autorun.inf removed", !File.Exists(Path.Combine(usb, "autorun.inf")));
            Check("normal files untouched", File.Exists(Path.Combine(usb, "report.docx")) && File.Exists(Path.Combine(usb, "Readme.lnk")));
            var qFiles = Directory.GetFiles(VirusShield.QuarantineRoot, "*.quarantine", SearchOption.AllDirectories);
            Check("3 files kept in quarantine", qFiles.Count(f => f.Contains("x.vbs") || f.Contains("Photos.lnk") || f.Contains("autorun.inf")) >= 3, qFiles.Length.ToString());
            Check("quarantine index written", Directory.GetFiles(VirusShield.QuarantineRoot, "index.txt", SearchOption.AllDirectories).Any());

            Check("vaccinate", VirusShield.Vaccinate(usb) && VirusShield.IsVaccinated(usb));
            var again = VirusShield.ScanRoot(usb, true, CancellationToken.None);
            Check("clean after fix + vaccine", again.Count == 0, string.Join(", ", again.Select(t => t.Path)));
            File.WriteAllText(Path.Combine(usb, "x2.txt"), "a");
            Check("virus can't write autorun.inf anymore", !TryWrite(Path.Combine(usb, "autorun.inf")));
        });

        Section("Virus shield: system scan + AutoRun policy", () =>
        {
            var sys = VirusShield.ScanSystem(CancellationToken.None);
            Out.AppendLine($"   system findings on this machine: {sys.Count}");
            foreach (var t in sys) Out.AppendLine($"   {t.Kind}: {t.Path} — {t.Detail}");
            Check("system scan ran", sys != null);
            var cols = VirusShield.ParseCsvLine("\"a\",\"b, c\",\"d \"\"q\"\"\"");
            Check("csv parser", cols.Count == 3 && cols[1] == "b, c" && cols[2] == "d \"q\"");

            bool before = VirusShield.AutoRunDisabled();
            VirusShield.SetAutoRunDisabled(true);
            Check("AutoRun disabled", VirusShield.AutoRunDisabled());
            VirusShield.SetAutoRunDisabled(false);
            Check("AutoRun restored", !VirusShield.AutoRunDisabled());
            if (before) VirusShield.SetAutoRunDisabled(true);
        });

        Section("Virus shield: Windows Defender engine", () =>
        {
            string? exe = VirusShield.DefenderExe();
            Out.AppendLine($"   MpCmdRun: {exe ?? "not found"}");
            if (exe == null) { Out.AppendLine("   (Defender not available here — skipped)"); return; }
            string dir = Path.Combine(sandbox, "defender-scan");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "clean.txt"), "hello");
            var (code, output) = VirusShield.DefenderScan(3, dir, CancellationToken.None);
            Out.AppendLine("   " + output.Trim().Replace("\n", "\n   "));
            Check("Defender custom scan: clean folder => code 0", code == 0, code.ToString());
        });

        Section("File finder: text inside documents", () =>
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string c = Path.Combine(sandbox, "corpus");
            string sub = Path.Combine(c, "عقود", "2026");
            Directory.CreateDirectory(sub);
            _corpus = c;

            MakeZip(Path.Combine(sub, "contract.docx"), new()
            {
                ["word/document.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
                    "<w:p><w:r><w:t>هذا </w:t></w:r><w:r><w:t>عَقدُ ال</w:t></w:r><w:r><w:t>إيجار</w:t></w:r><w:r><w:t xml:space=\"preserve\"> للشقة رقم 12</w:t></w:r></w:p>" +
                    "<w:p><w:r><w:t>Tenant: Mohanad</w:t></w:r></w:p></w:body></w:document>",
            });
            MakeZip(Path.Combine(c, "invoices.xlsx"), new()
            {
                ["xl/sharedStrings.xml"] = "<?xml version=\"1.0\"?><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>فاتورة رقم 7781</t></si><si><t>Customer</t></si></sst>",
                ["xl/worksheets/sheet1.xml"] = "<?xml version=\"1.0\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\"><v>445566</v></c><c r=\"C1\" t=\"inlineStr\"><is><t>بغداد</t></is></c></row></sheetData></worksheet>",
            });
            MakeZip(Path.Combine(c, "talk.pptx"), new()
            {
                ["ppt/slides/slide1.xml"] = "<?xml version=\"1.0\"?><p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>مرحباً بالعالم</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>",
            });
            File.WriteAllText(Path.Combine(c, "notes.txt"), "Meeting with MOHANAD tomorrow", new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(c, "old-arabic.txt"), Encoding.GetEncoding(1256).GetBytes("السلام عليكم ورحمة الله"));
            var doc = new List<byte>(new byte[600]);
            doc.AddRange(Encoding.Unicode.GetBytes("تقرير سري للإدارة"));
            doc.AddRange(new byte[300]);
            File.WriteAllBytes(Path.Combine(c, "legacy.doc"), doc.ToArray());
            File.WriteAllText(Path.Combine(c, "خطة_المشروع.txt"), "x");
            File.WriteAllText(Path.Combine(c, "~$contract.docx"), "lock file عقد الايجار");
            File.WriteAllText(Path.Combine(c, "image.bin"), "عقد الايجار inside an unsupported type");

            List<FindResult> Find(string q, bool smart = true)
            {
                var list = new List<FindResult>();
                FileFinder.Search(new FindOptions { Query = q, Roots = new() { c }, SmartArabic = smart }, r => { lock (list) list.Add(r); }, null, CancellationToken.None);
                return list;
            }

            var r1 = Find("عقد الايجار");
            Check("docx: Arabic phrase split over runs + diacritics + hamza", r1.Count == 1 && r1[0].FileName == "contract.docx", string.Join(",", r1.Select(x => x.FileName)));
            Check("snippet marks the match", r1.Count == 1 && r1[0].Snippet.Contains("«") && r1[0].Snippet.Contains("»"), r1.FirstOrDefault()?.Snippet);
            Check("lock file ~$ ignored", !r1.Any(x => x.FileName.StartsWith("~$")));
            Check("unsupported type ignored", !r1.Any(x => x.FileName == "image.bin"));
            Check("strict mode: no hamza-folding", Find("عقد الايجار", smart: false).Count == 0);
            Check("xlsx shared string", Find("7781").Any(x => x.FileName == "invoices.xlsx"));
            Check("xlsx numeric cell", Find("445566").Any(x => x.FileName == "invoices.xlsx"));
            Check("xlsx inline string", Find("بغداد").Any(x => x.FileName == "invoices.xlsx"));
            Check("pptx slide (مرحبا without tanween)", Find("مرحبا").Any(x => x.FileName == "talk.pptx"));
            var m = Find("mohanad");
            Check("case-insensitive in txt + docx", m.Any(x => x.FileName == "notes.txt") && m.Any(x => x.FileName == "contract.docx"), string.Join(",", m.Select(x => x.FileName)));
            Check("Windows-1256 Arabic text file", Find("السلام عليكم").Any(x => x.FileName == "old-arabic.txt"));
            Check("old binary .doc", Find("تقرير سري").Any(x => x.FileName == "legacy.doc"));
            Check("file-name match", Find("خطه").Any(x => x.FileName == "خطة_المشروع.txt"));
            Check("no false hits", Find("zzqqxx").Count == 0);
            var many = Find("عقد");
            Check("searched inside Arabic-named sub-folders", many.Any(x => x.FullPath.Contains("عقود")));
        });

        Section("Intro animation (GIF frames)", () =>
        {
            Check("30 intro frames embedded", IntroFrames.All.Length == 30 && IntroFrames.All.All(f => f.PixelWidth == 640));
            var s = new SplashWindow();
            s.Show();
            Pump(2000);
            Check("splash shown", s.IsVisible);
            s.Close();
            Pump(300);
        });
    }

    private static bool TryWrite(string path)
    {
        try { File.WriteAllText(path, "[autorun]"); return true; }
        catch { return false; }
    }

    private static void MakeZip(string path, Dictionary<string, string> entries)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(content);
        }
    }
}
