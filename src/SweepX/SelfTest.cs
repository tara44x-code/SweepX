using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using SweepX.Core;

namespace SweepX;

/// <summary>
/// Automated checks run on a real Windows machine in CI:  SweepX.exe --selftest report.txt [--wu]
/// Everything happens inside a private sandbox folder, except the optional Windows Update
/// round-trip (--wu) which disables then restores updates.
/// </summary>
public static partial class SelfTest
{
    private static readonly StringBuilder Out = new();
    private static int _fail, _pass;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++; else _fail++;
        Out.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail != null ? "  -> " + detail : "")}");
    }

    private static void Section(string name, Action body)
    {
        Out.AppendLine($"── {name}");
        try { body(); }
        catch (Exception ex) { Check(name + " (exception)", false, ex.ToString()); }
    }

    public static int Run(string reportPath, bool testWindowsUpdate)
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "SweepX-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(sandbox);
        Out.AppendLine($"SweepX self-test  {DateTime.Now:u}  admin={MainWindow.IsAdmin()}  os={Environment.OSVersion}");

        Section("Formatting", () =>
        {
            Check("Fmt 0", Fmt.Bytes(0) == "0 B");
            Check("Fmt 1536", Fmt.Bytes(1536) == "1.5 KB", Fmt.Bytes(1536));
            Check("Fmt 1GB", Fmt.Bytes(1L << 30) == "1 GB", Fmt.Bytes(1L << 30));
            Check("Ui 1.5 MB arabic", Fmt.Ui(1536L * 1024) == "1.5 ميغابايت", Fmt.Ui(1536L * 1024));
        });

        Section("Root guard", () =>
        {
            Check("drive root refused", !SafeFs.IsAllowedRoot(@"C:\"));
            Check("C:\\Windows refused", !SafeFs.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            Check("System32 refused", !SafeFs.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)));
            Check("user profile refused", !SafeFs.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            Check("AppData refused", !SafeFs.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
            Check("Program Files refused", !SafeFs.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
            Check("Documents refused", !SafeFs.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
            Check("Windows\\Temp allowed", SafeFs.IsAllowedRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")));
            Check("sandbox allowed", SafeFs.IsAllowedRoot(sandbox));
        });

        Section("Delete engine + junction safety", () =>
        {
            string target = Path.Combine(sandbox, "target");
            string outside = Path.Combine(sandbox, "outside");
            Directory.CreateDirectory(Path.Combine(target, "sub", "deeper"));
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(target, "a.tmp"), new string('x', 1000));
            File.WriteAllText(Path.Combine(target, "sub", "b.tmp"), "b");
            File.WriteAllText(Path.Combine(target, "sub", "deeper", "c.tmp"), "c");
            string hidden = Path.Combine(target, "hidden.tmp");
            File.WriteAllText(hidden, "h");
            File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
            string ro = Path.Combine(target, "readonly.tmp");
            File.WriteAllText(ro, "r");
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            string keep = Path.Combine(outside, "KEEP-ME.txt");
            File.WriteAllText(keep, "must survive");

            string link = Path.Combine(target, "link-to-outside");
            var (jc, jo) = Shell.Run(Shell.SystemExe("cmd.exe"), $"/c mklink /J \"{link}\" \"{outside}\"");
            Check("junction created", jc == 0 && Directory.Exists(link), jo);

            var item = new FileCleanItem("t.del", "test", "t", "t", rules: () => new[] { new PathRule(target) });
            item.Scan(CancellationToken.None);
            Check("scan counts 5 files (link not followed)", item.Count == 5, $"count={item.Count}");
            Check("scan bytes >= 1000", item.Bytes >= 1000, item.Bytes.ToString());

            var rep = new CleanReport();
            item.Clean(rep, CancellationToken.None);
            Check("deleted 5", rep.Deleted == 5, $"deleted={rep.Deleted} skipped={rep.Skipped}");
            Check("root folder kept", Directory.Exists(target));
            Check("no files left in target", !Directory.EnumerateFiles(target, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Any());
            Check("empty sub-folders removed", !Directory.Exists(Path.Combine(target, "sub")));
            Check("file behind junction SURVIVED", File.Exists(keep));

            // locked file is skipped, not fatal
            string lockedPath = Path.Combine(target, "locked.tmp");
            File.WriteAllText(lockedPath, "l");
            using (var fs = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var rep2 = new CleanReport();
                item.Clean(rep2, CancellationToken.None);
                Check("locked file skipped", rep2.Skipped == 1 && File.Exists(lockedPath), $"skipped={rep2.Skipped}");
            }

            // explicit files in protected folders are refused
            Check("SafeFile refuses C:\\Windows\\win.ini", SafeFs.SafeFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "win.ini")) == null);
            try { Directory.Delete(link); } catch { }
        });

        Section("Chromium browser categories", () =>
        {
            string ud = Path.Combine(sandbox, "Chrome", "User Data");
            string prof = Path.Combine(ud, "Default");
            string prof2 = Path.Combine(ud, "Profile 1");
            foreach (var p in new[] { prof, prof2 })
            {
                Directory.CreateDirectory(Path.Combine(p, "Cache", "Cache_Data"));
                Directory.CreateDirectory(Path.Combine(p, "Network"));
                Directory.CreateDirectory(Path.Combine(p, "Local Storage", "leveldb"));
                foreach (var f in new[] { "Preferences", "Bookmarks", "History", "Visited Links", "Login Data", "Web Data", @"Network\Cookies", @"Cache\Cache_Data\data_1", @"Local Storage\leveldb\000003.log" })
                    File.WriteAllText(Path.Combine(p, f), "x");
            }
            Directory.CreateDirectory(Path.Combine(ud, "ShaderCache"));
            File.WriteAllText(Path.Combine(ud, "ShaderCache", "s.bin"), "s");

            var def = new BrowserDef("fake", "FakeChrome", BrowserKind.Chromium, ud, null, Array.Empty<string>());
            Check("2 profiles detected", BrowserTargets.ChromiumProfiles(ud).Count() == 2);
            var items = BrowserTargets.Create(def).ToDictionary(i => i.Key.Split('.').Last());
            Check("5 categories", items.Count == 5);
            Check("passwords default OFF", !items["passwords"].DefaultChecked && items["passwords"].IsSensitive);
            Check("cookies default OFF", !items["cookies"].DefaultChecked);
            Check("history default ON", items["history"].DefaultChecked);

            var r = new CleanReport();
            items["cache"].Clean(r, CancellationToken.None);
            items["history"].Clean(r, CancellationToken.None);
            foreach (var p in new[] { prof, prof2 })
            {
                Check($"{Path.GetFileName(p)}: cache cleared", !File.Exists(Path.Combine(p, @"Cache\Cache_Data\data_1")));
                Check($"{Path.GetFileName(p)}: history cleared", !File.Exists(Path.Combine(p, "History")) && !File.Exists(Path.Combine(p, "Visited Links")));
                Check($"{Path.GetFileName(p)}: PASSWORDS KEPT", File.Exists(Path.Combine(p, "Login Data")));
                Check($"{Path.GetFileName(p)}: LOGINS (cookies) KEPT", File.Exists(Path.Combine(p, @"Network\Cookies")) && File.Exists(Path.Combine(p, @"Local Storage\leveldb\000003.log")));
                Check($"{Path.GetFileName(p)}: BOOKMARKS KEPT", File.Exists(Path.Combine(p, "Bookmarks")));
                Check($"{Path.GetFileName(p)}: autofill kept", File.Exists(Path.Combine(p, "Web Data")));
                Check($"{Path.GetFileName(p)}: settings kept", File.Exists(Path.Combine(p, "Preferences")));
            }
            Check("shader cache cleared", !File.Exists(Path.Combine(ud, "ShaderCache", "s.bin")));

            items["cookies"].Clean(r, CancellationToken.None);
            items["passwords"].Clean(r, CancellationToken.None);
            Check("cookies removed when chosen", !File.Exists(Path.Combine(prof, @"Network\Cookies")) && !File.Exists(Path.Combine(prof, @"Local Storage\leveldb\000003.log")));
            Check("passwords removed when chosen", !File.Exists(Path.Combine(prof, "Login Data")));
            Check("bookmarks still kept", File.Exists(Path.Combine(prof, "Bookmarks")));
        });

        Section("Firefox history (SQL, keeps bookmarks)", () =>
        {
            string db = Path.Combine(sandbox, "places.sqlite");
            using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"
CREATE TABLE moz_origins (id INTEGER PRIMARY KEY, prefix TEXT, host TEXT);
CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url TEXT, title TEXT, visit_count INTEGER DEFAULT 0, last_visit_date INTEGER, origin_id INTEGER);
CREATE TABLE moz_historyvisits (id INTEGER PRIMARY KEY, place_id INTEGER, visit_date INTEGER);
CREATE TABLE moz_bookmarks (id INTEGER PRIMARY KEY, fk INTEGER, title TEXT);
CREATE TABLE moz_inputhistory (place_id INTEGER, input TEXT);
CREATE TABLE moz_keywords (id INTEGER PRIMARY KEY, keyword TEXT, place_id INTEGER);
INSERT INTO moz_origins VALUES (1,'https://','bookmarked.com'),(2,'https://','secret.com'),(3,'https://','kw.com');
INSERT INTO moz_places VALUES (1,'https://bookmarked.com','B',5,1,1),(2,'https://secret.com','S',9,1,2),(3,'https://kw.com','K',1,1,3);
INSERT INTO moz_historyvisits VALUES (1,1,1),(2,2,1),(3,2,2),(4,3,1);
INSERT INTO moz_bookmarks VALUES (1,NULL,'root'),(2,1,'My bookmark');
INSERT INTO moz_inputhistory VALUES (2,'sec');
INSERT INTO moz_keywords VALUES (1,'k',3);";
                cmd.ExecuteNonQuery();
            }
            Check("count visits = 4", FirefoxHistory.CountVisits(db) == 4);
            int removed = FirefoxHistory.Clear(db);
            Check("cleared 4 visits", removed == 4, removed.ToString());
            using var c2 = new SqliteConnection($"Data Source={db};Pooling=False");
            c2.Open();
            long Q(string sql) { using var q = c2.CreateCommand(); q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar()); }
            Check("no visits left", Q("SELECT COUNT(*) FROM moz_historyvisits") == 0);
            Check("BOOKMARKED page kept", Q("SELECT COUNT(*) FROM moz_places WHERE id=1") == 1);
            Check("bookmark row kept", Q("SELECT COUNT(*) FROM moz_bookmarks WHERE fk=1") == 1);
            Check("keyword page kept", Q("SELECT COUNT(*) FROM moz_places WHERE id=3") == 1);
            Check("history-only page removed", Q("SELECT COUNT(*) FROM moz_places WHERE id=2") == 0);
            Check("typed input cleared", Q("SELECT COUNT(*) FROM moz_inputhistory") == 0);
            Check("orphan origin removed", Q("SELECT COUNT(*) FROM moz_origins WHERE id=2") == 0);
            Check("visit counts reset", Q("SELECT SUM(visit_count) FROM moz_places") == 0);
        });

        Section("Startup flags (Task Manager format)", () =>
        {
            Check("missing = enabled", StartupManager.IsEnabledBlob(null));
            Check("02 = enabled", StartupManager.IsEnabledBlob(StartupManager.MakeBlob(true, DateTime.UtcNow)));
            Check("03 = disabled", !StartupManager.IsEnabledBlob(StartupManager.MakeBlob(false, DateTime.UtcNow)));
            Check("blob is 12 bytes", StartupManager.MakeBlob(false, DateTime.UtcNow).Length == 12);
            var list = StartupManager.List();
            Out.AppendLine($"   startup entries found: {list.Count}");
            Check("startup list readable", list != null);

            // real toggle on a throw-away entry
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKey)) k.SetValue("SweepXSelfTest", "notepad.exe");
            try
            {
                var e = StartupManager.List().FirstOrDefault(x => x.Name == "SweepXSelfTest");
                Check("test entry listed + enabled", e != null && e.Enabled);
                if (e != null)
                {
                    e.Enabled = false;
                    using (var a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(approved))
                        Check("disabled flag written (03)", !StartupManager.IsEnabledBlob(a?.GetValue("SweepXSelfTest") as byte[]));
                    Check("re-listed as disabled", StartupManager.List().First(x => x.Name == "SweepXSelfTest").Enabled == false);
                    e.Enabled = true;
                    Check("re-enabled", StartupManager.List().First(x => x.Name == "SweepXSelfTest").Enabled);
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey))
                        Check("Run entry itself never deleted", k?.GetValue("SweepXSelfTest") != null);
                }
            }
            finally
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey, true)) k?.DeleteValue("SweepXSelfTest", false);
                using (var a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(approved, true)) a?.DeleteValue("SweepXSelfTest", false);
            }
        });

        Section("Real scan of this machine (read-only)", () =>
        {
            var all = SystemTargets.Create().ToList();
            foreach (var b in BrowserTargets.Installed()) all.AddRange(BrowserTargets.Create(b));
            Out.AppendLine($"   browsers installed: {string.Join(", ", BrowserTargets.Installed().Select(b => b.Name))}");
            Check("unique item keys", all.Select(i => i.Key).Distinct().Count() == all.Count);
            foreach (var i in all)
            {
                i.Scan(CancellationToken.None);
                Out.AppendLine($"   {i.Key,-28} {i.ResultText}");
                Check($"scan ok: {i.Key}", i.Status == null, i.Status);
            }
        });

        Section("Privacy tweaks readable", () =>
        {
            var tweaks = PrivacyControl.Create();
            foreach (var t in tweaks) t.Refresh();
            Check("5 privacy tweaks", tweaks.Count == 5);
        });

        Section("Windows Update status", () =>
        {
            var s = WindowsUpdateControl.GetStatus();
            Out.AppendLine($"   before: start={s.ServiceStart} policy={s.PolicyBlocked}");
            Check("status readable", s.ServiceStart != -1);
        });

        if (testWindowsUpdate)
        {
            Section("Windows Update full stop / restore round-trip", () =>
            {
                foreach (var l in WindowsUpdateControl.Disable()) Out.AppendLine("   " + l);
                var off = WindowsUpdateControl.GetStatus();
                Check("after stop: service disabled", off.ServiceDisabled, $"start={off.ServiceStart}");
                Check("after stop: policy set", off.PolicyBlocked);
                Check("after stop: reported as stopped", off.IsStopped);
                Check("after stop: UsoSvc disabled", Services.GetStartType("UsoSvc") == 4, Services.GetStartType("UsoSvc").ToString());
                Check("after stop: wuauserv not running", !Services.IsRunning("wuauserv"));
                Check("after stop: update tasks found & disabled", WindowsUpdateControl.LastTasks.Found > 0 && WindowsUpdateControl.LastTasks.Changed > 0,
                    $"changed={WindowsUpdateControl.LastTasks.Changed} found={WindowsUpdateControl.LastTasks.Found}");

                foreach (var l in WindowsUpdateControl.Enable()) Out.AppendLine("   " + l);
                var on = WindowsUpdateControl.GetStatus();
                Check("after restore: service manual (3)", on.ServiceStart == 3, $"start={on.ServiceStart}");
                Check("after restore: policy removed", !on.PolicyBlocked);
                Check("after restore: not stopped", !on.IsStopped && !on.IsPartial);
                Check("after restore: UsoSvc auto (2)", Services.GetStartType("UsoSvc") == 2, Services.GetStartType("UsoSvc").ToString());
            });
        }

        FeatureTests(sandbox);

        Section("User interface loads", () =>
        {
            var w = new MainWindow();
            w.Show();
            Pump(1500);
            foreach (var nav in new[] { w.NavClean, w.NavBrowsers, w.NavShield, w.NavFinder, w.NavUpdate, w.NavStartup, w.NavPrivacy, w.NavLog, w.NavHome })
            {
                nav.IsChecked = true;
                Pump(300);
            }
            Check("window shown", w.IsVisible);

            // run a real scan through the UI
            var scan = w.ScanAsync();
            var limit = DateTime.Now.AddMinutes(3);
            while (!scan.IsCompleted && DateTime.Now < limit) Pump(200);
            Check("UI scan completed", scan.IsCompleted && !scan.IsFaulted, scan.Exception?.ToString());
            Check("UI shows a total", w.StatFound.Text != "—", w.StatFound.Text);
            Out.AppendLine($"   UI status: {w.HomeStatus.Text}");
            Pump(500);
            var first = (CleanItem)w.SysList.Items[0];
            Check("UI item has scan result", first.Bytes >= 0, first.ResultText);
            Check("system list populated", w.SysList.Items.Count > 10, w.SysList.Items.Count.ToString());
            Check("home page visible at end", w.PageHome.Visibility == Visibility.Visible);

            // populate shield + finder pages with the sandbox data
            if (_lastThreats != null) w.ShowThreats(_lastThreats, "⚠ لگينا 4 عنصر (3 خطير) — مثال من الفحص التجريبي");
            if (_corpus != null)
            {
                w.SetFindRoots(new List<string> { _corpus }, "مجلد الاختبار");
                w.FindBox.Text = "الايجار";
                var find = w.FindAsync();
                var lim = DateTime.Now.AddSeconds(60);
                while (!find.IsCompleted && DateTime.Now < lim) Pump(200);
                Pump(400);
                Check("UI finder found the docx", w.FindList.Items.Count >= 1, w.FindList.Items.Count.ToString());
                w.FindBox.Text = "عقد";
            }

            // screenshots of each page, for visual review
            string shots = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "screens");
            Directory.CreateDirectory(shots);
            var pages = new (System.Windows.Controls.RadioButton Nav, string Name)[]
            {
                (w.NavHome, "1-home"), (w.NavClean, "2-system"), (w.NavBrowsers, "3-browsers"), (w.NavShield, "4-shield"),
                (w.NavFinder, "5-finder"), (w.NavUpdate, "6-updates"), (w.NavStartup, "7-startup"), (w.NavPrivacy, "8-privacy"), (w.NavLog, "9-settings"),
            };
            foreach (var (nav, name) in pages)
            {
                nav.IsChecked = true;
                Pump(500);
                Snap(w, Path.Combine(shots, name + ".png"));
            }
            // a second theme, to check live re-coloring
            Theme.Apply(new ThemeSettings { Primary = "#39FF14", Secondary = "#00FFC8", FrameThickness = 3, Glow = 30 });
            Check("theme resource changed", Application.Current.Resources["Cyan"] is System.Windows.Media.SolidColorBrush cb
                && cb.Color == System.Windows.Media.Color.FromRgb(0x39, 0xFF, 0x14));
            w.NavHome.IsChecked = true;
            Pump(600);
            Snap(w, Path.Combine(shots, "10-theme-green.png"));
            Theme.Apply(new ThemeSettings());
            Pump(200);
            Check("screenshots saved", Directory.GetFiles(shots, "*.png").Length == pages.Length + 1);
            w.Close();
        });

        try { Directory.Delete(sandbox, true); } catch { }
        Out.AppendLine($"\nRESULT: {_pass} passed, {_fail} failed");
        File.WriteAllText(reportPath, Out.ToString(), new UTF8Encoding(true));
        return _fail;
    }

    private static void Snap(Window w, string file)
    {
        var root = (FrameworkElement)w.Content;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    private static void Pump(int ms)
    {
        var until = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < until)
        {
            Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(30);
        }
    }
}
