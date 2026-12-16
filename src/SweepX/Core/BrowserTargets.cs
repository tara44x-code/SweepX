namespace SweepX.Core;

public enum BrowserKind { Chromium, Firefox }

public sealed record BrowserDef(string Id, string Name, BrowserKind Kind, string RoamingOrUserData, string? LocalMirror, string[] Processes);

public static class BrowserTargets
{
    public const string CatCache = "cache";
    public const string CatHistory = "history";
    public const string CatCookies = "cookies";
    public const string CatPasswords = "passwords";
    public const string CatAutofill = "autofill";

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static IReadOnlyList<BrowserDef> All => new[]
    {
        new BrowserDef("chrome", "Google Chrome", BrowserKind.Chromium, Path.Combine(Local, @"Google\Chrome\User Data"), null, new[] { "chrome" }),
        new BrowserDef("edge", "Microsoft Edge", BrowserKind.Chromium, Path.Combine(Local, @"Microsoft\Edge\User Data"), null, new[] { "msedge" }),
        new BrowserDef("brave", "Brave", BrowserKind.Chromium, Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data"), null, new[] { "brave" }),
        new BrowserDef("vivaldi", "Vivaldi", BrowserKind.Chromium, Path.Combine(Local, @"Vivaldi\User Data"), null, new[] { "vivaldi" }),
        new BrowserDef("opera", "Opera", BrowserKind.Chromium, Path.Combine(Roaming, @"Opera Software\Opera Stable"), Path.Combine(Local, @"Opera Software\Opera Stable"), new[] { "opera" }),
        new BrowserDef("operagx", "Opera GX", BrowserKind.Chromium, Path.Combine(Roaming, @"Opera Software\Opera GX Stable"), Path.Combine(Local, @"Opera Software\Opera GX Stable"), new[] { "opera" }),
        new BrowserDef("firefox", "Mozilla Firefox", BrowserKind.Firefox, Path.Combine(Roaming, @"Mozilla\Firefox\Profiles"), Path.Combine(Local, @"Mozilla\Firefox\Profiles"), new[] { "firefox" }),
    };

    public static IEnumerable<BrowserDef> Installed() => All.Where(b => Directory.Exists(b.RoamingOrUserData));

    public static (string Title, string Desc, bool DefaultOn, bool Sensitive)[] Categories => new[]
    {
        ("الكاش (الملفات المؤقتة)", "صور وملفات المواقع المخزّنة", true, false),
        ("السجل وعمليات البحث", "المواقع المزارة، عمليات البحث، التنزيلات، الاقتراحات", true, false),
        ("الكوكيز وتسجيلات الدخول", "⚠ يسجّل خروجك من كل المواقع", false, true),
        ("كلمات المرور المحفوظة", "⚠ تنمسح كل الباسوردات — إذا المزامنة مفعّلة ترجع من حسابك", false, true),
        ("الملء التلقائي", "العناوين وبيانات النماذج والبطاقات المحفوظة", false, true),
    };

    private static readonly string[] CatKeys = { CatCache, CatHistory, CatCookies, CatPasswords, CatAutofill };

    public static IEnumerable<CleanItem> Create(BrowserDef b)
    {
        var cats = Categories;
        for (int i = 0; i < CatKeys.Length; i++)
        {
            string cat = CatKeys[i];
            var (title, desc, on, sens) = cats[i];
            string key = $"br.{b.Id}.{cat}";
            CleanItem item = b.Kind == BrowserKind.Chromium
                ? new FileCleanItem(key, b.Name, title, desc, rules: () => ChromiumRules(b, cat), files: () => ChromiumFiles(b, cat))
                {
                    DefaultChecked = on, IsSensitive = sens, LockingProcesses = b.Processes,
                }
                : cat == CatHistory
                    ? FirefoxHistoryItem(b, key, title, desc)
                    : new FileCleanItem(key, b.Name, title, desc, rules: () => FirefoxRules(b, cat), files: () => FirefoxFiles(b, cat))
                    {
                        DefaultChecked = on, IsSensitive = sens, LockingProcesses = b.Processes,
                    };
            yield return item;
        }
    }

    // ───────────────────────── Chromium ─────────────────────────

    /// <summary>Profile folders: those that contain a "Preferences" file (root included, for Opera).</summary>
    public static IEnumerable<string> ChromiumProfiles(string userData)
    {
        if (!Directory.Exists(userData)) yield break;
        if (File.Exists(Path.Combine(userData, "Preferences"))) yield return userData;
        IEnumerable<string> subs;
        try { subs = Directory.EnumerateDirectories(userData).ToList(); } catch { yield break; }
        foreach (var d in subs)
        {
            string n = Path.GetFileName(d);
            if (n.Equals("System Profile", StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(Path.Combine(d, "Preferences"))) yield return d;
        }
    }

    private static readonly string[] ChromiumProfileCacheDirs =
    {
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnWebGPUCache", "DawnGraphiteCache",
        @"Service Worker\CacheStorage", @"Service Worker\ScriptCache", "Media Cache", "Application Cache",
    };

    private static readonly string[] ChromiumRootCacheDirs = { "ShaderCache", "GrShaderCache", "GraphiteDawnCache", "component_crx_cache" };

    private static IEnumerable<PathRule> ChromiumRules(BrowserDef b, string cat)
    {
        var profiles = ChromiumProfiles(b.RoamingOrUserData).ToList();
        switch (cat)
        {
            case CatCache:
                foreach (var p in profiles)
                {
                    foreach (var d in ChromiumProfileCacheDirs)
                    {
                        yield return new PathRule(Path.Combine(p, d));
                        if (b.LocalMirror != null)
                        {
                            // Opera keeps its cache under %LOCALAPPDATA% with the same relative layout
                            string rel = Path.GetRelativePath(b.RoamingOrUserData, p);
                            yield return new PathRule(Path.GetFullPath(Path.Combine(b.LocalMirror, rel, d)));
                        }
                    }
                }
                foreach (var d in ChromiumRootCacheDirs) yield return new PathRule(Path.Combine(b.RoamingOrUserData, d));
                break;

            case CatCookies:
                foreach (var p in profiles)
                {
                    yield return new PathRule(Path.Combine(p, "Local Storage"));
                    yield return new PathRule(Path.Combine(p, "Session Storage"));
                    yield return new PathRule(Path.Combine(p, "IndexedDB"));
                }
                break;
        }
    }

    private static IEnumerable<string> ChromiumFiles(BrowserDef b, string cat)
    {
        string[] names = cat switch
        {
            CatHistory => new[]
            {
                "History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal",
                "Shortcuts", "Shortcuts-journal", "Network Action Predictor", "Network Action Predictor-journal",
                "History Provider Cache",
            },
            CatCookies => new[] { @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal" },
            CatPasswords => new[] { "Login Data", "Login Data-journal", "Login Data For Account", "Login Data For Account-journal" },
            CatAutofill => new[] { "Web Data", "Web Data-journal" },
            _ => Array.Empty<string>(),
        };
        foreach (var p in ChromiumProfiles(b.RoamingOrUserData))
            foreach (var n in names)
                yield return Path.Combine(p, n);
    }

    // ───────────────────────── Firefox ─────────────────────────

    public static IEnumerable<string> FirefoxProfiles(string root)
    {
        if (!Directory.Exists(root)) return Array.Empty<string>();
        try { return Directory.EnumerateDirectories(root).Where(d => File.Exists(Path.Combine(d, "prefs.js")) || File.Exists(Path.Combine(d, "places.sqlite"))).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    private static string LocalProfile(BrowserDef b, string roamingProfile)
        => Path.Combine(b.LocalMirror ?? "", Path.GetFileName(roamingProfile));

    private static IEnumerable<PathRule> FirefoxRules(BrowserDef b, string cat)
    {
        foreach (var p in FirefoxProfiles(b.RoamingOrUserData))
        {
            switch (cat)
            {
                case CatCache:
                    string lp = LocalProfile(b, p);
                    yield return new PathRule(Path.Combine(lp, "cache2"));
                    yield return new PathRule(Path.Combine(lp, "startupCache"));
                    yield return new PathRule(Path.Combine(lp, "thumbnails"));
                    yield return new PathRule(Path.Combine(p, "shader-cache"));
                    break;
                case CatCookies:
                    // per-site storage only (folders named https+++site / http+++site); extension data (moz-extension) is kept
                    string sd = Path.Combine(p, @"storage\default");
                    IEnumerable<string> dirs;
                    try { dirs = Directory.Exists(sd) ? Directory.EnumerateDirectories(sd).ToList() : Enumerable.Empty<string>(); }
                    catch { dirs = Enumerable.Empty<string>(); }
                    foreach (var d in dirs)
                        if (Path.GetFileName(d).StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            yield return new PathRule(d);
                    break;
            }
        }
    }

    private static IEnumerable<string> FirefoxFiles(BrowserDef b, string cat)
    {
        string[] names = cat switch
        {
            CatCookies => new[] { "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm", "webappsstore.sqlite", "webappsstore.sqlite-wal", "webappsstore.sqlite-shm" },
            CatPasswords => new[] { "logins.json", "logins-backup.json" },
            CatAutofill => new[] { "autofill-profiles.json" },
            _ => Array.Empty<string>(),
        };
        foreach (var p in FirefoxProfiles(b.RoamingOrUserData))
            foreach (var n in names)
                yield return Path.Combine(p, n);
    }

    private static CleanItem FirefoxHistoryItem(BrowserDef b, string key, string title, string desc)
    {
        IEnumerable<string> extraFiles() => FirefoxProfiles(b.RoamingOrUserData)
            .SelectMany(p => new[] { "formhistory.sqlite", "formhistory.sqlite-wal", "formhistory.sqlite-shm", "sessionstore.jsonlz4" }
            .Select(n => Path.Combine(p, n)));

        return new ActionCleanItem(key, b.Name, title, desc + " (الإشارات المرجعية تبقى)",
            scan: ct =>
            {
                long bytes = 0; int count = 0;
                foreach (var p in FirefoxProfiles(b.RoamingOrUserData))
                {
                    ct.ThrowIfCancellationRequested();
                    count += FirefoxHistory.CountVisits(Path.Combine(p, "places.sqlite"));
                }
                foreach (var f in extraFiles())
                {
                    var fi = SafeFs.SafeFile(f);
                    if (fi != null) { bytes += fi.Length; count++; }
                }
                return (bytes, count);
            },
            clean: (r, ct) =>
            {
                foreach (var p in FirefoxProfiles(b.RoamingOrUserData))
                {
                    ct.ThrowIfCancellationRequested();
                    try { r.AddFreed(0, FirefoxHistory.Clear(Path.Combine(p, "places.sqlite"))); }
                    catch (Exception ex) { r.Note($"Firefox: تعذّر مسح السجل ({ex.Message})"); }
                }
                foreach (var f in extraFiles())
                {
                    var fi = SafeFs.SafeFile(f);
                    if (fi == null) continue;
                    long len = fi.Length;
                    if (SafeFs.TryDelete(fi)) r.AddDeleted(len); else r.AddSkipped();
                }
            })
        {
            DefaultChecked = true, LockingProcesses = b.Processes,
        };
    }
}
