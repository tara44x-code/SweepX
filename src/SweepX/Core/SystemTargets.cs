using Microsoft.Win32;

namespace SweepX.Core;

public static class SystemTargets
{
    public const string GroupSystem = "ملفات النظام المؤقتة";
    public const string GroupApps = "مخلفات التطبيقات والألعاب";
    public const string GroupTraces = "آثار الاستخدام وعمليات البحث";

    private static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    private static string Win => Env(Environment.SpecialFolder.Windows);
    private static string Local => Env(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Env(Environment.SpecialFolder.ApplicationData);
    private static string ProgData => Env(Environment.SpecialFolder.CommonApplicationData);

    public static IEnumerable<CleanItem> Create()
    {
        // ───────── System ─────────
        yield return new FileCleanItem("sys.usertemp", GroupSystem, "الملفات المؤقتة للمستخدم",
            "مجلد %TEMP% — بقايا البرامج والتنصيبات",
            rules: () => new[] { new PathRule(Path.GetTempPath()) });

        yield return new FileCleanItem("sys.wintemp", GroupSystem, "ملفات Windows المؤقتة",
            @"C:\Windows\Temp",
            rules: () => new[] { new PathRule(Path.Combine(Win, "Temp")) });

        yield return new ActionCleanItem("sys.recycle", GroupSystem, "سلة المحذوفات",
            "تفريغ سلة المحذوفات لكل الأقراص",
            scan: _ => Native.QueryRecycleBin(),
            clean: (r, _) =>
            {
                var (b, c) = Native.QueryRecycleBin();
                if (Native.EmptyRecycleBin()) r.AddFreed(b, c);
                else r.Note("تعذّر تفريغ سلة المحذوفات");
            });

        yield return new FileCleanItem("sys.wucache", GroupSystem, "مخلفات تحديثات Windows",
            "ملفات التحديث المنزّلة سابقاً (SoftwareDistribution\\Download)",
            rules: () => new[] { new PathRule(Path.Combine(Win, "SoftwareDistribution", "Download")) })
        {
            Before = r => { _wuWasRunning = Services.IsRunning("wuauserv"); if (_wuWasRunning) Services.Stop("wuauserv"); },
            After = r => { if (_wuWasRunning) Services.Start("wuauserv"); },
        };

        yield return new FileCleanItem("sys.delivery", GroupSystem, "كاش تحسين التسليم",
            "Delivery Optimization — نسخ التحديثات المشاركة",
            rules: () => new[] { new PathRule(Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")) });

        yield return new FileCleanItem("sys.wer", GroupSystem, "تقارير الأخطاء",
            "Windows Error Reporting",
            rules: () => new[]
            {
                new PathRule(Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportArchive")),
                new PathRule(Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportQueue")),
                new PathRule(Path.Combine(ProgData, @"Microsoft\Windows\WER\Temp")),
                new PathRule(Path.Combine(Local, @"Microsoft\Windows\WER\ReportArchive")),
                new PathRule(Path.Combine(Local, @"Microsoft\Windows\WER\ReportQueue")),
            });

        yield return new ActionCleanItem("sys.dumps", GroupSystem, "ملفات الانهيار (Dumps)",
            "CrashDumps و Minidump و MEMORY.DMP",
            scan: ct => DumpFiles(ct).Aggregate((0L, 0), (a, f) => (a.Item1 + SafeLen(f), a.Item2 + 1)),
            clean: (r, ct) =>
            {
                foreach (var f in DumpFiles(ct).ToList())
                {
                    long len = SafeLen(f);
                    if (SafeFs.TryDelete(f)) r.AddDeleted(len); else r.AddSkipped();
                }
            });

        yield return new FileCleanItem("sys.logs", GroupSystem, "سجلات النظام القديمة",
            "سجلات CBS و DISM",
            rules: () => new[]
            {
                new PathRule(Path.Combine(Win, @"Logs\CBS"), "*.cab", false),
                new PathRule(Path.Combine(Win, @"Logs\CBS"), "CbsPersist_*.log", false),
                new PathRule(Path.Combine(Win, @"Logs\DISM"), "*.log", false),
            });

        yield return new FileCleanItem("sys.thumbs", GroupSystem, "كاش الصور المصغّرة",
            "يُعاد بناؤه تلقائياً (الملفات المقفلة تُتخطّى)",
            rules: () => new[] { new PathRule(Path.Combine(Local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db", false) });

        yield return new FileCleanItem("sys.prefetch", GroupSystem, "ملفات Prefetch",
            "قد يبطئ أول تشغيل للبرامج قليلاً — غير مفعّل افتراضياً",
            rules: () => new[] { new PathRule(Path.Combine(Win, "Prefetch"), "*.pf", false) })
        { DefaultChecked = false };

        // ───────── Apps & games ─────────
        yield return new FileCleanItem("app.shader", GroupApps, "كاش الشيدر (DirectX / NVIDIA / AMD)",
            "يُعاد بناؤه تلقائياً عند تشغيل الألعاب",
            rules: () => new[]
            {
                new PathRule(Path.Combine(Local, "D3DSCache")),
                new PathRule(Path.Combine(Local, @"NVIDIA\DXCache")),
                new PathRule(Path.Combine(Local, @"NVIDIA\GLCache")),
                new PathRule(Path.Combine(Local, @"AMD\DxCache")),
                new PathRule(Path.Combine(Local, @"AMD\DxcCache")),
                new PathRule(Path.Combine(Local, @"AMD\GLCache")),
            });

        yield return new FileCleanItem("app.discord", GroupApps, "كاش Discord",
            "الصور والملفات المؤقتة (لا يمس الحساب)",
            rules: () => new[]
            {
                new PathRule(Path.Combine(Roaming, @"discord\Cache")),
                new PathRule(Path.Combine(Roaming, @"discord\Code Cache")),
                new PathRule(Path.Combine(Roaming, @"discord\GPUCache")),
            })
        { LockingProcesses = new[] { "Discord" } };

        yield return new FileCleanItem("app.spotify", GroupApps, "كاش Spotify",
            "الأغاني المؤقتة (المحمّلة للاستماع بدون نت قد تُعاد)",
            rules: () => new[]
            {
                new PathRule(Path.Combine(Local, @"Spotify\Data")),
                new PathRule(Path.Combine(Local, @"Spotify\Storage")),
            })
        { LockingProcesses = new[] { "Spotify" }, DefaultChecked = false };

        yield return new FileCleanItem("app.steam", GroupApps, "كاش متصفح Steam",
            "htmlcache",
            rules: () => new[] { new PathRule(Path.Combine(Local, @"Steam\htmlcache")) })
        { LockingProcesses = new[] { "steam", "steamwebhelper" } };

        // ───────── Traces ─────────
        yield return new FileCleanItem("trace.recent", GroupTraces, "الملفات المفتوحة مؤخراً",
            "قائمة Recent وقوائم الانتقال (Jump Lists)",
            rules: () => new[]
            {
                new PathRule(Path.Combine(Roaming, @"Microsoft\Windows\Recent"), "*.lnk", false),
                new PathRule(Path.Combine(Roaming, @"Microsoft\Windows\Recent\AutomaticDestinations"), "*", false),
                new PathRule(Path.Combine(Roaming, @"Microsoft\Windows\Recent\CustomDestinations"), "*", false),
            });

        yield return new ActionCleanItem("trace.mru", GroupTraces, "سجل بحث المستكشف والتشغيل",
            "عمليات البحث في مستكشف الملفات، سجل Run، والمسارات المكتوبة",
            scan: _ => (0, MruKeys.Sum(CountValues)),
            clean: (r, _) =>
            {
                int n = 0;
                foreach (var k in MruKeys) n += ClearKey(k);
                r.AddFreed(0, n);
            });

        yield return new ActionCleanItem("trace.dns", GroupTraces, "كاش DNS",
            "تفريغ ذاكرة عناوين المواقع",
            scan: _ => (0, 0),
            clean: (r, _) =>
            {
                try { Native.DnsFlushResolverCache(); }
                catch { Shell.Run(Shell.SystemExe("ipconfig.exe"), "/flushdns"); }
                r.AddFreed(0, 1);
            });

        yield return new ActionCleanItem("trace.clipboard", GroupTraces, "الحافظة (Clipboard)",
            "مسح ما تم نسخه",
            scan: _ => (0, 0),
            clean: (r, _) =>
            {
                try
                {
                    System.Windows.Application.Current?.Dispatcher.Invoke(System.Windows.Clipboard.Clear);
                    r.AddFreed(0, 1);
                }
                catch { r.AddSkipped(); }
            });
    }

    private static bool _wuWasRunning;

    private static long SafeLen(FileInfo f) { try { return f.Length; } catch { return 0; } }

    private static IEnumerable<FileInfo> DumpFiles(CancellationToken ct)
    {
        foreach (var f in SafeFs.EnumerateFiles(new PathRule(Path.Combine(Local, "CrashDumps")))) { ct.ThrowIfCancellationRequested(); yield return f; }
        foreach (var f in SafeFs.EnumerateFiles(new PathRule(Path.Combine(Win, "Minidump"), "*.dmp", false))) { ct.ThrowIfCancellationRequested(); yield return f; }
        var mem = SafeFs.KnownJunkFile(Path.Combine(Win, "MEMORY.DMP"));
        if (mem != null) yield return mem;
    }

    private static readonly string[] MruKeys =
    {
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths",
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\WordWheelQuery",
    };

    private static int CountValues(string path)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(path);
            if (k == null) return 0;
            int n = k.GetValueNames().Count(v => v.Length > 0);
            foreach (var sub in k.GetSubKeyNames()) n += CountValues(path + "\\" + sub);
            return n;
        }
        catch { return 0; }
    }

    private static int ClearKey(string path)
    {
        int n = CountValues(path);
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(path, writable: true);
            if (k == null) return 0;
            foreach (var v in k.GetValueNames()) { try { k.DeleteValue(v, false); } catch { } }
            foreach (var s in k.GetSubKeyNames()) { try { k.DeleteSubKeyTree(s, false); } catch { } }
        }
        catch { return 0; }
        return n;
    }
}
