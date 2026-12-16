using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SweepX.Core;

public enum ThreatKind { Autorun, ShortcutVirus, Script, Executable, HiddenItem, RunEntry, StartupFile, ScheduledTask, Process }

public sealed class Threat : ObservableObject
{
    public required ThreatKind Kind { get; init; }
    public required string Title { get; init; }
    public required string Path { get; init; }
    public string Detail { get; init; } = "";
    public bool High { get; init; } = true;

    // extra data for system threats
    internal string? RegHive { get; init; }
    internal string? RegKey { get; init; }
    internal string? RegValue { get; init; }
    internal int ProcessId { get; init; }

    private bool _selected = true;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    private string? _result;
    public string? Result { get => _result; set => Set(ref _result, value); }

    public string Severity => High ? "خطير" : "مشبوه";
    public string ActionText => Kind switch
    {
        ThreatKind.HiddenItem => "إظهار",
        ThreatKind.RunEntry => "حذف من بدء التشغيل",
        ThreatKind.ScheduledTask => "حذف المهمة",
        ThreatKind.Process => "إيقاف",
        _ => "نقل للحجر",
    };
}

/// <summary>
/// Shortcut / autorun virus hunter for USB and local drives, plus persistence checks,
/// AutoRun policy, drive vaccination, quarantine, and Windows Defender scans.
/// Nothing is deleted: files go to the quarantine folder and can be restored by hand.
/// </summary>
public static class VirusShield
{
    private static readonly string[] ScriptExt = { ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".bat", ".cmd", ".ps1" };
    private static readonly string[] ExeExt = { ".exe", ".scr", ".pif", ".com" };

    private static readonly HashSet<string> SafeHidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information", "$RECYCLE.BIN", "desktop.ini", "Thumbs.db", "IndexerVolumeGuid",
        "WPSettings.dat", "autorun.inf" /* our vaccine folder; an autorun.inf FILE is handled separately */,
        ".Spotlight-V100", ".Trashes", ".fseventsd", "._.Trashes",
    };

    private static readonly Regex BadCommand = new(
        @"wscript|cscript|mshta|\bcmd(\.exe)?\s*/[ck]|powershell[^\n]*(-e(nc|ncodedcommand)?\s|hidden|downloadstring|iex)|" +
        @"rundll32[^\n]*javascript|regsvr32[^\n]*/i:|\.(vbs|vbe|jse|wsf|wsh|hta)\b|\\[^\\""]+\.js\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string QuarantineRoot => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SweepX", "Quarantine");

    // ───────────────────────── drives ─────────────────────────

    public static List<DriveInfo> RemovableDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady).ToList(); }
        catch { return new List<DriveInfo>(); }
    }

    public static List<DriveInfo> FixedDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList(); }
        catch { return new List<DriveInfo>(); }
    }

    /// <summary>
    /// Scans a drive root (or any folder treated like one).
    /// usbMode = full recursive scan incl. hidden items; otherwise only the root level is checked
    /// for autorun/shortcut/script droppers (safe for C:\).
    /// </summary>
    public static List<Threat> ScanRoot(string root, bool usbMode, CancellationToken ct)
    {
        var found = new List<Threat>();
        if (!Directory.Exists(root)) return found;

        // 1) autorun.inf file at the root
        string ai = System.IO.Path.Combine(root, "autorun.inf");
        if (File.Exists(ai))
        {
            string content = "";
            try { content = File.ReadAllText(ai); } catch { }
            found.Add(new Threat
            {
                Kind = ThreatKind.Autorun, Title = "ملف تشغيل تلقائي (autorun.inf)", Path = ai,
                Detail = content.Contains("open", StringComparison.OrdinalIgnoreCase) || content.Contains("shellexecute", StringComparison.OrdinalIgnoreCase)
                    ? "يشغّل برنامج تلقائياً عند فتح القرص" : "يُستخدم من فيروسات الفلاشات",
            });
        }

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = usbMode,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MaxRecursionDepth = 12,
        };

        // names of hidden folders, to spot "folder replaced by shortcut"
        var hiddenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var flagged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<FileSystemInfo> entries;
        try { entries = new DirectoryInfo(root).EnumerateFileSystemInfos("*", opts); }
        catch { return found; }

        var all = new List<FileSystemInfo>();
        foreach (var e in SafeEnum(entries))
        {
            ct.ThrowIfCancellationRequested();
            all.Add(e);
            if (e is DirectoryInfo d && IsHiddenOrSystem(d.Attributes))
                hiddenDirs.Add(d.FullName);
            if (all.Count > 200_000) break;
        }

        foreach (var e in all)
        {
            ct.ThrowIfCancellationRequested();
            if (e is not FileInfo f) continue;
            string ext = f.Extension.ToLowerInvariant();
            bool hidden = IsHiddenOrSystem(f.Attributes);
            bool atRoot = string.Equals(f.DirectoryName?.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (!usbMode && !atRoot) continue;

            if (ext == ".lnk")
            {
                string text = LnkText(f.FullName);
                string twin = System.IO.Path.Combine(f.DirectoryName ?? "", System.IO.Path.GetFileNameWithoutExtension(f.Name));
                bool replacesFolder = hiddenDirs.Contains(twin);
                var m = BadCommand.Match(text);
                if (m.Success || replacesFolder)
                {
                    found.Add(new Threat
                    {
                        Kind = ThreatKind.ShortcutVirus, Title = "اختصار وهمي (فيروس الشورتكات)", Path = f.FullName,
                        Detail = replacesFolder ? "اختصار بدل مجلدك المخفي" + (m.Success ? $" — يشغّل {m.Value}" : "") : $"يشغّل {m.Value}",
                    });
                    flagged.Add(f.FullName);
                }
            }
            else if (ScriptExt.Contains(ext))
            {
                if (hidden || atRoot)
                {
                    found.Add(new Threat
                    {
                        Kind = ThreatKind.Script, Title = hidden ? "سكربت مخفي" : "سكربت بجذر القرص", Path = f.FullName,
                        Detail = hidden ? "سكربت مخفي — أسلوب فيروسات الفلاشات" : "تأكد إنه مالتك قبل المعالجة",
                        High = hidden,
                    });
                    found[^1].IsSelected = hidden;
                    flagged.Add(f.FullName);
                }
            }
            else if (ExeExt.Contains(ext))
            {
                bool risky = hidden || ext is ".scr" or ".pif";
                if (risky)
                {
                    found.Add(new Threat
                    {
                        Kind = ThreatKind.Executable, Title = hidden ? "برنامج مخفي" : "ملف تنفيذي مشبوه", Path = f.FullName,
                        Detail = hidden ? "ملف تنفيذي مخفي على القرص" : "امتداد يُستخدم للتمويه",
                    });
                    flagged.Add(f.FullName);
                }
            }
        }

        // 2) hidden user files/folders (USB only): unhide them
        if (usbMode)
        {
            foreach (var e in all)
            {
                if (!IsHiddenOrSystem(e.Attributes) || flagged.Contains(e.FullName)) continue;
                if (SafeHidden.Contains(e.Name)) continue;
                if (e is FileInfo fi && fi.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsInsideSystemFolder(e.FullName, root)) continue;
                // only report the top-most hidden item of a hidden tree
                var parent = (e as FileInfo)?.Directory ?? (e as DirectoryInfo)?.Parent;
                if (parent != null && hiddenDirs.Contains(parent.FullName)) continue;
                found.Add(new Threat
                {
                    Kind = ThreatKind.HiddenItem, Title = e is DirectoryInfo ? "مجلد مخفي" : "ملف مخفي", Path = e.FullName,
                    Detail = "غالباً خفاه الفيروس — راح يرجع يبين", High = false,
                });
            }
        }
        return found;
    }

    private static bool IsInsideSystemFolder(string path, string root)
    {
        string rel = System.IO.Path.GetRelativePath(root, path);
        string first = rel.Split('\\')[0];
        return first.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
            || first.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
            || first.Equals("autorun.inf", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<FileSystemInfo> SafeEnum(IEnumerable<FileSystemInfo> src)
    {
        using var en = src.GetEnumerator();
        while (true)
        {
            FileSystemInfo? cur;
            try { if (!en.MoveNext()) yield break; cur = en.Current; }
            catch { yield break; }
            if (cur != null) yield return cur;
        }
    }

    private static bool IsHiddenOrSystem(FileAttributes a) => (a & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    /// <summary>All readable strings inside a .lnk (target path, arguments, working dir), lower-cased.</summary>
    public static string LnkText(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length > 1_000_000) return "";
            var sb = new StringBuilder();
            // ASCII runs
            var run = new StringBuilder();
            foreach (var b in bytes)
            {
                if (b >= 0x20 && b < 0x7F) run.Append((char)b);
                else { if (run.Length >= 3) sb.Append(run).Append(' '); run.Clear(); }
            }
            if (run.Length >= 3) sb.Append(run).Append(' ');
            // UTF-16LE runs (both alignments)
            for (int off = 0; off < 2; off++)
            {
                run.Clear();
                for (int i = off; i + 1 < bytes.Length; i += 2)
                {
                    char c = (char)(bytes[i] | (bytes[i + 1] << 8));
                    if (c >= 0x20 && c != 0xFFFF && !char.IsControl(c) && !char.IsSurrogate(c)) run.Append(c);
                    else { if (run.Length >= 3) sb.Append(run).Append(' '); run.Clear(); }
                }
                if (run.Length >= 3) sb.Append(run).Append(' ');
            }
            return sb.ToString().ToLowerInvariant();
        }
        catch { return ""; }
    }

    // ───────────────────────── system persistence ─────────────────────────

    private static readonly (RegistryKey Hive, string HiveName, string Key)[] RunKeys =
    {
        (Registry.CurrentUser, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run"),
        (Registry.CurrentUser, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
        (Registry.LocalMachine, "HKLM", @"Software\Microsoft\Windows\CurrentVersion\Run"),
        (Registry.LocalMachine, "HKLM", @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
        (Registry.LocalMachine, "HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
    };

    public static bool IsBadCommand(string cmd) => BadCommand.IsMatch(cmd);

    public static List<Threat> ScanSystem(CancellationToken ct)
    {
        var found = new List<Threat>();

        foreach (var (hive, hiveName, key) in RunKeys)
        {
            try
            {
                using var k = hive.OpenSubKey(key);
                if (k == null) continue;
                foreach (var name in k.GetValueNames())
                {
                    string cmd = k.GetValue(name)?.ToString() ?? "";
                    var m = BadCommand.Match(cmd);
                    if (!m.Success) continue;
                    found.Add(new Threat
                    {
                        Kind = ThreatKind.RunEntry, Title = $"بدء تشغيل مشبوه: {name}", Path = cmd,
                        Detail = $"{hiveName}\\…\\{System.IO.Path.GetFileName(key)} — يشغّل {m.Value}",
                        RegHive = hiveName, RegKey = key, RegValue = name,
                    });
                }
            }
            catch { }
        }
        ct.ThrowIfCancellationRequested();

        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    string text = ext == ".lnk" ? LnkText(f) : f.ToLowerInvariant();
                    bool bad = ScriptExt.Contains(ext) || (ext == ".lnk" && BadCommand.IsMatch(text));
                    if (!bad) continue;
                    found.Add(new Threat
                    {
                        Kind = ThreatKind.StartupFile, Title = "ملف مشبوه بمجلد بدء التشغيل", Path = f,
                        Detail = "يشتغل ويه كل تشغيل للويندوز",
                    });
                }
            }
            catch { }
        }
        ct.ThrowIfCancellationRequested();

        // scheduled tasks outside \Microsoft\ that run scripts
        var (code, csv) = Shell.Run(Shell.SystemExe("schtasks.exe"), "/Query /FO CSV /V /NH", 90_000);
        _ = code;
        foreach (var line in csv.Split('\n'))
        {
            var cols = ParseCsvLine(line.Trim());
            if (cols.Count < 9) continue;
            string tn = cols[1], run = cols[8];
            if (!tn.StartsWith("\\") || tn.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            var m = BadCommand.Match(run);
            if (!m.Success || found.Any(t => t.Kind == ThreatKind.ScheduledTask && t.Path == tn)) continue;
            found.Add(new Threat
            {
                Kind = ThreatKind.ScheduledTask, Title = $"مهمة مجدولة مشبوهة", Path = tn,
                Detail = $"تشغّل {m.Value}",
            });
        }

        foreach (var name in new[] { "wscript", "cscript", "mshta" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                found.Add(new Threat
                {
                    Kind = ThreatKind.Process, Title = $"سكربت شغّال الآن: {name}.exe", Path = $"PID {p.Id}",
                    Detail = "فيروسات الفلاشات تشتغل بهذا الأسلوب", ProcessId = p.Id, High = false,
                });
                p.Dispose();
            }
        }
        return found;
    }

    public static List<string> ParseCsvLine(string line)
    {
        var cols = new List<string>();
        var sb = new StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') q = false;
                else sb.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { cols.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        cols.Add(sb.ToString());
        return cols;
    }

    // ───────────────────────── fixing ─────────────────────────

    private static string? _sessionQuarantine;

    private static string SessionQuarantine()
    {
        if (_sessionQuarantine == null)
        {
            _sessionQuarantine = System.IO.Path.Combine(QuarantineRoot, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(_sessionQuarantine);
        }
        return _sessionQuarantine;
    }

    private static void IndexLine(string text)
    {
        try { File.AppendAllText(System.IO.Path.Combine(SessionQuarantine(), "index.txt"), text + Environment.NewLine, Encoding.UTF8); }
        catch { }
    }

    /// <summary>Moves a file into quarantine (renamed with .quarantine so it can't run). Returns true on success.</summary>
    public static bool QuarantineFile(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return true;
        try { fi.Attributes = FileAttributes.Normal; } catch { }
        string dest = System.IO.Path.Combine(SessionQuarantine(), $"{Guid.NewGuid():N}_{fi.Name}.quarantine");
        try
        {
            File.Move(path, dest);
            IndexLine($"{System.IO.Path.GetFileName(dest)}\t<=\t{path}");
            return true;
        }
        catch
        {
            try
            {
                File.Copy(path, dest, true);
                File.Delete(path);
                IndexLine($"{System.IO.Path.GetFileName(dest)}\t<=\t{path}");
                return true;
            }
            catch { return false; }
        }
    }

    public static bool Unhide(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var d = new DirectoryInfo(path);
                d.Attributes &= ~(FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
                return !IsHiddenOrSystem(new DirectoryInfo(path).Attributes);
            }
            if (File.Exists(path))
            {
                var a = File.GetAttributes(path) & ~(FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
                File.SetAttributes(path, a == 0 ? FileAttributes.Normal : a);
                return !IsHiddenOrSystem(File.GetAttributes(path));
            }
        }
        catch { }
        return false;
    }

    public static void Fix(IEnumerable<Threat> threats)
    {
        // processes first so their files unlock
        foreach (var t in threats.OrderBy(t => t.Kind == ThreatKind.Process ? 0 : t.Kind == ThreatKind.HiddenItem ? 2 : 1))
        {
            bool ok;
            try
            {
                switch (t.Kind)
                {
                    case ThreatKind.Process:
                        try { using var p = Process.GetProcessById(t.ProcessId); p.Kill(true); ok = true; }
                        catch (ArgumentException) { ok = true; } // already gone
                        break;
                    case ThreatKind.HiddenItem:
                        ok = Unhide(t.Path);
                        break;
                    case ThreatKind.RunEntry:
                        var hive = t.RegHive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;
                        using (var k = hive.OpenSubKey(t.RegKey!, true))
                        {
                            IndexLine($"[registry]\t{t.RegHive}\\{t.RegKey}\t{t.RegValue}\t=\t{t.Path}");
                            k?.DeleteValue(t.RegValue!, false);
                        }
                        ok = true;
                        break;
                    case ThreatKind.ScheduledTask:
                        var (_, xml) = Shell.Run(Shell.SystemExe("schtasks.exe"), $"/Query /TN \"{t.Path}\" /XML", 30_000);
                        try { File.WriteAllText(System.IO.Path.Combine(SessionQuarantine(), $"task_{Guid.NewGuid():N}.xml"), xml); } catch { }
                        IndexLine($"[task]\t{t.Path}");
                        ok = Shell.Run(Shell.SystemExe("schtasks.exe"), $"/Delete /TN \"{t.Path}\" /F", 30_000).Code == 0;
                        break;
                    default:
                        ok = QuarantineFile(t.Path);
                        break;
                }
            }
            catch { ok = false; }
            t.Result = ok ? "✓ تمت المعالجة" : "✗ تعذّرت";
            Log.Write($"الدرع: {t.Title} — {t.Path} — {(ok ? "تمت" : "فشلت")}");
        }
        _sessionQuarantine = null;
    }

    // ───────────────────────── protection ─────────────────────────

    /// <summary>Creates a protected "autorun.inf" FOLDER so viruses cannot write an autorun.inf file.</summary>
    public static bool Vaccinate(string root)
    {
        try
        {
            string p = System.IO.Path.Combine(root, "autorun.inf");
            if (File.Exists(p)) return false; // clean it first
            var d = Directory.CreateDirectory(p);
            Directory.CreateDirectory(System.IO.Path.Combine(p, "SweepX-protect"));
            d.Attributes = FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly;
            return true;
        }
        catch { return false; }
    }

    public static bool IsVaccinated(string root) => Directory.Exists(System.IO.Path.Combine(root, "autorun.inf"));

    private const string ExplorerPolicy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    public static bool AutoRunDisabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(ExplorerPolicy);
            return k?.GetValue("NoDriveTypeAutoRun") is int v && v == 0xFF;
        }
        catch { return false; }
    }

    public static void SetAutoRunDisabled(bool disabled)
    {
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var k = hive.CreateSubKey(ExplorerPolicy, true);
            if (disabled) k.SetValue("NoDriveTypeAutoRun", 0xFF, RegistryValueKind.DWord);
            else k.DeleteValue("NoDriveTypeAutoRun", false);
        }
        Log.Write($"الدرع: التشغيل التلقائي للأقراص {(disabled ? "معطّل" : "مفعّل")}");
    }

    // ───────────────────────── Windows Defender ─────────────────────────

    public static string? DefenderExe()
    {
        try
        {
            string platform = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform");
            if (Directory.Exists(platform))
            {
                var latest = Directory.EnumerateDirectories(platform)
                    .Select(d => System.IO.Path.Combine(d, "MpCmdRun.exe")).Where(File.Exists)
                    .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (latest != null) return latest;
            }
            string pf = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
            return File.Exists(pf) ? pf : null;
        }
        catch { return null; }
    }

    /// <summary>scanType: 1 quick, 2 full, 3 custom (path). Returns exit code (0 clean, 2 threats) and output.</summary>
    public static (int Code, string Output) DefenderScan(int scanType, string? path, CancellationToken ct, Action<string>? onLine = null)
    {
        string? exe = DefenderExe();
        if (exe == null) return (-1, "Windows Defender غير متوفر على هذا الجهاز (ممكن عندك مضاد فيروسات ثاني).");
        string args = scanType == 3 ? $"-Scan -ScanType 3 -File \"{path}\"" : $"-Scan -ScanType {scanType}";
        return RunCancellable(exe, args, ct, onLine);
    }

    public static (int Code, string Output) DefenderUpdate(CancellationToken ct, Action<string>? onLine = null)
    {
        string? exe = DefenderExe();
        if (exe == null) return (-1, "Windows Defender غير متوفر على هذا الجهاز.");
        return RunCancellable(exe, "-SignatureUpdate", ct, onLine);
    }

    private static (int, string) RunCancellable(string exe, string args, CancellationToken ct, Action<string>? onLine)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var sb = new StringBuilder();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (sb) sb.AppendLine(e.Data); onLine?.Invoke(e.Data); } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (sb) sb.AppendLine(e.Data); onLine?.Invoke(e.Data); } };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        while (!p.WaitForExit(500))
        {
            if (ct.IsCancellationRequested)
            {
                try { p.Kill(true); } catch { }
                return (-3, sb + "\nأُوقف الفحص.");
            }
        }
        p.WaitForExit();
        return (p.ExitCode, sb.ToString());
    }
}
