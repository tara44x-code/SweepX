using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SweepX.Core;

namespace SweepX;

/// <summary>Intro animation frames (from the SweepX GIF), loaded once.</summary>
public static class IntroFrames
{
    public const int Count = 30;
    private static BitmapImage[]? _frames;

    public static BitmapImage[] All
    {
        get
        {
            if (_frames != null) return _frames;
            var list = new BitmapImage[Count];
            for (int i = 0; i < Count; i++)
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.UriSource = new Uri($"pack://application:,,,/Assets/intro/f{i:00}.jpg");
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.EndInit();
                b.Freeze();
                list[i] = b;
            }
            return _frames = list;
        }
    }
}

public partial class MainWindow
{
    private bool _ready;
    private readonly ObservableCollection<Threat> _threats = new();
    private readonly ObservableCollection<FindResult> _finds = new();
    private List<string> _findRoots = new();
    private CancellationTokenSource? _shieldCts, _findCts;
    private bool _shieldBusy, _findBusy;
    private readonly DispatcherTimer _usbTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly HashSet<string> _knownUsb = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _bannerTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private int _bannerTick;

    private void InitFeatures()
    {
        // theme controls
        PresetList.ItemsSource = Theme.Presets;
        LoadThemeControls();
        OptIntro.IsChecked = _settings.ShowIntro;

        // shield
        ThreatList.ItemsSource = _threats;
        OptUsbAuto.IsChecked = _settings.AutoScanUsb;
        OptNoAutorun.IsChecked = VirusShield.AutoRunDisabled();
        foreach (var d in VirusShield.RemovableDrives()) _knownUsb.Add(d.Name);
        _usbTimer.Tick += UsbTimer_Tick;

        // finder
        FindList.ItemsSource = _finds;
        FindBox.TextChanged += (_, _) => FindHint.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetFindRoots(new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }, "ملفاتي");

        // animated banner
        _bannerTimer.Tick += (_, _) =>
        {
            _bannerTick++;
            int cycle = IntroFrames.Count + 40; // play once, then rest ~4s on the last frame
            int f = _bannerTick % cycle;
            if (f < IntroFrames.Count) SideBannerBrush.ImageSource = IntroFrames.All[f];
        };
        _ready = true;
    }

    private void OnLoadedFeatures()
    {
        UpdateUsbText();
        _usbTimer.Start();
        _bannerTimer.Start();
    }

    private void SideBanner_Click(object sender, MouseButtonEventArgs e)
    {
        _bannerTick = -1;
        NavHome.IsChecked = true;
    }

    // ───────────────────────── theme ─────────────────────────

    private void LoadThemeControls()
    {
        bool was = _ready;
        _ready = false;
        var t = _settings.Theme;
        OptFrame.IsChecked = t.FrameOn;
        FrameSlider.Value = t.FrameThickness;
        GlowSlider.Value = t.Glow;
        CustomPrimary.Text = t.Primary;
        CustomSecondary.Text = t.Secondary;
        _ready = was;
    }

    private void ApplyTheme()
    {
        Theme.Apply(_settings.Theme);
        SaveSettings();
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not ThemePreset p) return;
        _settings.Theme.Primary = p.Primary;
        _settings.Theme.Secondary = p.Secondary;
        CustomPrimary.Text = p.Primary;
        CustomSecondary.Text = p.Secondary;
        ApplyTheme();
    }

    private void CustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (!Theme.TryParse(CustomPrimary.Text, out _) || !Theme.TryParse(CustomSecondary.Text, out _))
        {
            Ask("اكتب اللون بصيغة ستة أرقام/حروف بعد علامة #\nمثال: 00F0FF#", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _settings.Theme.Primary = CustomPrimary.Text.Trim().StartsWith("#") ? CustomPrimary.Text.Trim() : "#" + CustomPrimary.Text.Trim();
        _settings.Theme.Secondary = CustomSecondary.Text.Trim().StartsWith("#") ? CustomSecondary.Text.Trim() : "#" + CustomSecondary.Text.Trim();
        ApplyTheme();
    }

    private void ThemeControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.Theme.FrameOn = OptFrame.IsChecked == true;
        ApplyTheme();
    }

    private void ThemeSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.Theme.FrameThickness = FrameSlider.Value;
        _settings.Theme.Glow = GlowSlider.Value;
        ApplyTheme();
    }

    private void ThemeReset_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = new ThemeSettings();
        LoadThemeControls();
        ApplyTheme();
    }

    // ───────────────────────── virus shield ─────────────────────────

    private void UpdateUsbText()
    {
        var drives = VirusShield.RemovableDrives();
        UsbDrivesText.Text = drives.Count == 0
            ? "ماكو فلاشة متصلة حالياً"
            : "الفلاشات المتصلة: " + string.Join("، ", drives.Select(d =>
                $"{d.Name.TrimEnd('\\')} {SafeLabel(d)}{(VirusShield.IsVaccinated(d.RootDirectory.FullName) ? " 💉" : "")}"));
    }

    private static string SafeLabel(DriveInfo d)
    {
        try { return $"({(string.IsNullOrWhiteSpace(d.VolumeLabel) ? "فلاشة" : d.VolumeLabel)} • {Fmt.Ui(d.TotalSize)})"; }
        catch { return ""; }
    }

    private void SetShieldBusy(bool busy, string? status = null)
    {
        _shieldBusy = busy;
        BtnShieldStop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BtnShieldFix.IsEnabled = !busy && _threats.Any(t => t.Result == null);
        BtnDefQuick.IsEnabled = BtnDefFull.IsEnabled = BtnDefFolder.IsEnabled = BtnDefUpdate.IsEnabled = !busy;
        if (status != null) ShieldStatus.Text = status;
    }

    internal void ShowThreats(IEnumerable<Threat> list, string status)
    {
        _threats.Clear();
        foreach (var t in list.OrderByDescending(t => t.High)) _threats.Add(t);
        ShieldStatus.Text = status;
        BtnShieldFix.IsEnabled = _threats.Any(t => t.Result == null);
    }

    private static string Summary(List<Threat> found, string where)
    {
        if (found.Count == 0) return $"✓ {where} نظيف — ما لگينا أي تهديد";
        int high = found.Count(t => t.High);
        return $"⚠ لگينا {found.Count} عنصر ({high} خطير) — راجعها واضغط «معالجة المحدد»";
    }

    private async void ShieldUsb_Click(object sender, RoutedEventArgs e) => await RunShieldScan(usbOnly: true);
    private async void ShieldFull_Click(object sender, RoutedEventArgs e) => await RunShieldScan(usbOnly: false);

    private async Task RunShieldScan(bool usbOnly)
    {
        if (_shieldBusy) return;
        var usb = VirusShield.RemovableDrives();
        if (usbOnly && usb.Count == 0)
        {
            ShieldStatus.Text = "ماكو فلاشة متصلة — اربط الفلاشة وحاول مرة ثانية، أو سوّي «فحص شامل»";
            return;
        }
        _threats.Clear();
        _shieldCts = new CancellationTokenSource();
        var ct = _shieldCts.Token;
        SetShieldBusy(true, "جاري الفحص...");
        try
        {
            var found = await Task.Run(() =>
            {
                var list = new List<Threat>();
                foreach (var d in usb)
                {
                    Dispatcher.BeginInvoke(() => ShieldStatus.Text = $"جاري فحص الفلاشة {d.Name}...");
                    list.AddRange(VirusShield.ScanRoot(d.RootDirectory.FullName, usbMode: true, ct));
                }
                if (!usbOnly)
                {
                    foreach (var d in VirusShield.FixedDrives())
                    {
                        Dispatcher.BeginInvoke(() => ShieldStatus.Text = $"جاري فحص القرص {d.Name}...");
                        list.AddRange(VirusShield.ScanRoot(d.RootDirectory.FullName, usbMode: false, ct));
                    }
                    Dispatcher.BeginInvoke(() => ShieldStatus.Text = "جاري فحص بدء التشغيل والمهام المجدولة...");
                    list.AddRange(VirusShield.ScanSystem(ct));
                }
                return list;
            }, ct);
            ShowThreats(found, Summary(found, usbOnly ? "الفلاشة" : "الجهاز"));
            Log.Write($"الدرع: فحص {(usbOnly ? "الفلاشات" : "شامل")} — {found.Count} عنصر");
        }
        catch (OperationCanceledException) { ShieldStatus.Text = "أُوقف الفحص"; }
        finally { SetShieldBusy(false); }
    }

    private void ShieldStop_Click(object sender, RoutedEventArgs e) => _shieldCts?.Cancel();

    private async void ShieldFix_Click(object sender, RoutedEventArgs e)
    {
        if (_shieldBusy) return;
        var sel = _threats.Where(t => t.IsSelected && t.Result == null).ToList();
        if (sel.Count == 0) { ShieldStatus.Text = "ما اخترت أي عنصر"; return; }
        if (Ask($"راح تتم معالجة {sel.Count} عنصر:\n• الملفات الخبيثة تنتقل للحجر الصحي (تگدر ترجعها)\n• الملفات المخفية ترجع تبين\n\nنكمل؟",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SetShieldBusy(true, "جاري المعالجة...");
        try { await Task.Run(() => VirusShield.Fix(sel)); }
        finally { SetShieldBusy(false); }
        int ok = sel.Count(t => t.Result?.StartsWith("✓") == true);
        ShieldStatus.Text = $"✓ عولج {ok} من {sel.Count} — ننصح تلقّح الفلاشة حتى ما ترجع العدوى";
        UpdateUsbText();
    }

    private void Vaccinate_Click(object sender, RoutedEventArgs e)
    {
        var usb = VirusShield.RemovableDrives();
        if (usb.Count == 0) { Ask("ماكو فلاشة متصلة.", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var lines = usb.Select(d =>
        {
            string root = d.RootDirectory.FullName;
            if (VirusShield.IsVaccinated(root)) return $"• {d.Name} ملقّحة مسبقاً ✓";
            return VirusShield.Vaccinate(root) ? $"• {d.Name} تم التلقيح ✓" : $"• {d.Name} تعذّر (نظّفها بالفحص أولاً)";
        });
        Ask("التلقيح يمنع فيروسات الأوتورن من الكتابة على الفلاشة:\n\n" + string.Join("\n", lines), MessageBoxButton.OK, MessageBoxImage.Information);
        UpdateUsbText();
    }

    private void Quarantine_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(VirusShield.QuarantineRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{VirusShield.QuarantineRoot}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void NoAutorun_Click(object sender, RoutedEventArgs e)
    {
        try { VirusShield.SetAutoRunDisabled(OptNoAutorun.IsChecked == true); }
        catch (Exception ex) { Log.Write("AutoRun: " + ex.Message); }
        OptNoAutorun.IsChecked = VirusShield.AutoRunDisabled();
    }

    private void ShieldOption_Click(object sender, RoutedEventArgs e) => SaveSettings();

    private async void UsbTimer_Tick(object? sender, EventArgs e)
    {
        var now = VirusShield.RemovableDrives();
        var names = now.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = now.Where(d => !_knownUsb.Contains(d.Name)).ToList();
        bool removed = _knownUsb.Any(n => !names.Contains(n));
        _knownUsb.Clear();
        foreach (var n in names) _knownUsb.Add(n);
        if (added.Count == 0 && !removed) return;
        UpdateUsbText();
        if (added.Count == 0 || OptUsbAuto.IsChecked != true || _shieldBusy) return;

        foreach (var d in added)
        {
            Log.Write($"الدرع: فلاشة جديدة {d.Name} — فحص تلقائي");
            StatusLeft.Text = $"🛡 جاري فحص الفلاشة {d.Name} تلقائياً...";
            List<Threat> found;
            try { found = await Task.Run(() => VirusShield.ScanRoot(d.RootDirectory.FullName, true, CancellationToken.None)); }
            catch { continue; }
            if (found.Count == 0)
            {
                StatusLeft.Text = $"🛡 الفلاشة {d.Name} نظيفة ✓";
                continue;
            }
            StatusLeft.Text = $"⚠ الفلاشة {d.Name} بيها {found.Count} تهديد";
            ShowThreats(found, $"⚠ الفلاشة {d.Name}: " + Summary(found, "الفلاشة").TrimStart('⚠', ' '));
            NavShield.IsChecked = true;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Ask($"⚠ لگينا {found.Count} عنصر مشبوه بالفلاشة {d.Name}\n(فيروس شورتكات / أوتورن / ملفات مخفية)\n\nراجعها بصفحة «درع الفيروسات» واضغط «معالجة المحدد».",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Defender
    private async Task RunDefender(Func<CancellationToken, Action<string>, (int Code, string Output)> run, string label)
    {
        if (_shieldBusy) return;
        _shieldCts = new CancellationTokenSource();
        var ct = _shieldCts.Token;
        SetShieldBusy(true, label);
        DefenderText.Text = label;
        try
        {
            var (code, output) = await Task.Run(() => run(ct, line =>
            {
                if (!string.IsNullOrWhiteSpace(line)) Dispatcher.BeginInvoke(() => DefenderText.Text = line.Trim());
            }));
            Log.Write("Defender: " + output.Trim());
            DefenderText.Text = code switch
            {
                0 => "✓ Windows Defender: ما لگى أي تهديد",
                2 => "⚠ Windows Defender لگى تهديدات وتعامل وياها — التفاصيل بسجل حماية Windows",
                -1 => output,
                -3 => "أُوقف الفحص",
                _ => "انتهى: " + output.Trim().Split('\n').LastOrDefault(),
            };
        }
        finally { SetShieldBusy(false, "جاهز"); }
    }

    private async void DefQuick_Click(object sender, RoutedEventArgs e)
        => await RunDefender((ct, on) => VirusShield.DefenderScan(1, null, ct, on), "Defender: فحص سريع...");

    private async void DefFull_Click(object sender, RoutedEventArgs e)
        => await RunDefender((ct, on) => VirusShield.DefenderScan(2, null, ct, on), "Defender: فحص كامل (ممكن ياخذ وقت طويل)...");

    private async void DefUpdate_Click(object sender, RoutedEventArgs e)
        => await RunDefender((ct, on) => VirusShield.DefenderUpdate(ct, on), "Defender: تحديث التعريفات...");

    private async void DefFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "اختار المجلد اللي تريد تفحصه" };
        if (dlg.ShowDialog(this) != true) return;
        string path = dlg.FolderName;
        await RunDefender((ct, on) => VirusShield.DefenderScan(3, path, ct, on), $"Defender: فحص {path}...");
    }

    // ───────────────────────── file finder ─────────────────────────

    internal void SetFindRoots(List<string> roots, string label)
    {
        _findRoots = roots;
        FindRootText.Text = $"{label} — {string.Join("، ", roots)}";
    }

    private void FindMine_Click(object sender, RoutedEventArgs e)
        => SetFindRoots(new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }, "ملفاتي");

    private void FindAll_Click(object sender, RoutedEventArgs e)
        => SetFindRoots(VirusShield.FixedDrives().Concat(VirusShield.RemovableDrives()).Select(d => d.RootDirectory.FullName).ToList(), "كل الأقراص");

    private void FindPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "اختار مكان البحث", Multiselect = true };
        if (dlg.ShowDialog(this) == true) SetFindRoots(dlg.FolderNames.ToList(), "مجلد مختار");
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Find_Click(sender, e);
    }

    private async void Find_Click(object sender, RoutedEventArgs e) => await FindAsync();

    private void FindStop_Click(object sender, RoutedEventArgs e) => _findCts?.Cancel();

    internal async Task FindAsync()
    {
        if (_findBusy) return;
        string q = FindBox.Text.Trim();
        if (q.Length == 0) { FindBox.Focus(); FindStatus.Text = "اكتب الكلمة اللي تدور عليها"; return; }
        var opts = new FindOptions
        {
            Query = q, Roots = _findRoots.ToList(),
            Word = FindWord.IsChecked == true, Excel = FindExcel.IsChecked == true, PowerPoint = FindPpt.IsChecked == true,
            Text = FindText.IsChecked == true, FileNames = FindNames.IsChecked == true, SmartArabic = FindSmart.IsChecked == true,
        };
        _finds.Clear();
        _findBusy = true;
        _findCts = new CancellationTokenSource();
        var ct = _findCts.Token;
        BtnFind.IsEnabled = false;
        BtnFindStop.Visibility = Visibility.Visible;

        var queue = new ConcurrentQueue<FindResult>();
        int scanned = 0;
        string current = "";
        var sw = Stopwatch.StartNew();
        var flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        void Flush()
        {
            while (_finds.Count < 5000 && queue.TryDequeue(out var r)) _finds.Add(r);
            FindStatus.Text = $"🔎 فحصنا {scanned} ملف • لگينا {_finds.Count} نتيجة   {current}";
        }
        flush.Tick += (_, _) => Flush();
        flush.Start();
        try
        {
            var (total, found) = await Task.Run(() => FileFinder.Search(opts, queue.Enqueue, (n, path) => { scanned = n; current = path; }, ct), ct);
            current = "";
            Flush();
            FindStatus.Text = found == 0
                ? $"ما لگينا «{q}» — فحصنا {total} ملف بـ {sw.Elapsed.TotalSeconds:0} ثانية"
                : $"✓ لگينا {found} ملف بيه «{q}» — فحصنا {total} ملف بـ {sw.Elapsed.TotalSeconds:0} ثانية" + (found > 5000 ? " (يعرض أول 5000)" : "");
            Log.Write($"البحث: «{q}» — {found} نتيجة من {total} ملف");
        }
        catch (OperationCanceledException)
        {
            current = "";
            Flush();
            FindStatus.Text = $"أُوقف البحث — {_finds.Count} نتيجة لحد الآن";
        }
        finally
        {
            flush.Stop();
            _findBusy = false;
            BtnFind.IsEnabled = true;
            BtnFindStop.Visibility = Visibility.Collapsed;
        }
    }

    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("فتح الملف: " + ex.Message); }
    }

    private void FindOpen_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is FindResult r) OpenPath(r.FullPath);
    }

    private void FindFolder_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not FindResult r) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{r.FullPath}\"") { UseShellExecute = true }); }
        catch { }
    }

    private void FindList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindList.SelectedItem is FindResult r) OpenPath(r.FullPath);
    }
}
