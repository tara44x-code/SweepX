using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using SweepX.Core;

namespace SweepX;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly List<CleanItem> _sysItems = new();
    private readonly List<CleanItem> _browserItems = new();
    private List<PrivacyTweak> _privacy = new();
    private CancellationTokenSource? _cts;
    private bool _busy;

    private IEnumerable<CleanItem> AllItems => _sysItems.Concat(_browserItems);

    public MainWindow()
    {
        InitializeComponent();

        _sysItems.AddRange(SystemTargets.Create());
        foreach (var b in BrowserTargets.Installed())
            _browserItems.AddRange(BrowserTargets.Create(b));

        foreach (var item in AllItems)
            item.IsChecked = _settings.Checked.TryGetValue(item.Key, out var c) ? c : item.DefaultChecked;

        SysList.ItemsSource = Grouped(_sysItems);
        BrowserList.ItemsSource = Grouped(_browserItems);
        NoBrowsers.Visibility = _browserItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        OptRestore.IsChecked = _settings.RestorePointBeforeSystemChanges;
        OptAutoClose.IsChecked = _settings.AutoCloseBrowsers;

        Log.Line += OnLogLine;
        Loaded += OnLoaded;
        Closing += (_, _) => { _cts?.Cancel(); _shieldCts?.Cancel(); _findCts?.Cancel(); SaveSettings(); };
        StateChanged += (_, _) =>
        {
            // a borderless maximized window overhangs the screen edges by the resize border
            ((Border)Content).Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };

        SyncMasters();
        UpdateSelectedCount();
        StatusLeft.Text = IsAdmin() ? "✓ يعمل بصلاحيات المسؤول" : "⚠ بدون صلاحيات المسؤول — بعض الخيارات لن تعمل";
        InitFeatures();
    }

    private static ListCollectionView Grouped(List<CleanItem> items)
    {
        var v = new ListCollectionView(items);
        v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanItem.Group)));
        return v;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SysList.GroupStyle.Add((GroupStyle)FindResource("NeonGroup"));
        BrowserList.GroupStyle.Add((GroupStyle)FindResource("NeonGroup"));

        var pulse = new DoubleAnimation(18, 46, TimeSpan.FromSeconds(1.6))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        ringGlow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, pulse);

        RefreshWu();
        OnLoadedFeatures();
        _ = LoadStartupAsync();
        _ = LoadPrivacyAsync();
    }

    public static bool IsAdmin()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    // ─────────────────────────── chrome ───────────────────────────

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHome == null) return; // fired during InitializeComponent
        var map = new Dictionary<RadioButton, FrameworkElement>
        {
            [NavHome] = PageHome, [NavClean] = PageClean, [NavBrowsers] = PageBrowsers, [NavUpdate] = PageUpdate,
            [NavShield] = PageShield, [NavFinder] = PageFinder,
            [NavStartup] = PageStartup, [NavPrivacy] = PagePrivacy, [NavLog] = PageLog,
        };
        foreach (var (nav, page) in map)
            page.Visibility = nav == sender ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavUpdate) RefreshWu();
    }

    // ─────────────────────────── helpers ───────────────────────────

    private MessageBoxResult Ask(string text, MessageBoxButton buttons, MessageBoxImage icon = MessageBoxImage.Question)
        => MessageBox.Show(this, text, "SweepX", buttons, icon, MessageBoxResult.None,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    private void OnLogLine(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (LogBox.Text.Length > 60_000) LogBox.Text = LogBox.Text[^30_000..];
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
    }

    private void SaveSettings()
    {
        foreach (var i in AllItems) _settings.Checked[i.Key] = i.IsChecked;
        _settings.RestorePointBeforeSystemChanges = OptRestore.IsChecked == true;
        _settings.AutoCloseBrowsers = OptAutoClose.IsChecked == true;
        _settings.ShowIntro = OptIntro.IsChecked == true;
        _settings.AutoScanUsb = OptUsbAuto.IsChecked == true;
        _settings.Save();
    }

    private void UpdateSelectedCount() => StatSelected.Text = AllItems.Count(i => i.IsChecked).ToString();

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        BtnScan.IsEnabled = BtnClean.IsEnabled = BtnWuOff.IsEnabled = BtnWuOn.IsEnabled = !busy;
        BtnCancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SpinRing.Opacity = busy ? 1 : 0;
        if (busy)
            spinRot.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.3)) { RepeatBehavior = RepeatBehavior.Forever });
        else
            spinRot.BeginAnimation(RotateTransform.AngleProperty, null);
        if (status != null) HomeStatus.Text = status;
    }

    private void ItemToggle_Click(object sender, RoutedEventArgs e)
    {
        SyncMasters();
        UpdateSelectedCount();
        SaveSettings();
    }

    private void Option_Click(object sender, RoutedEventArgs e) => SaveSettings();

    // browser master switches: checked = delete for every browser
    private void Master_Click(object sender, RoutedEventArgs e)
    {
        var cb = (CheckBox)sender;
        string cat = (string)cb.Tag;
        bool on = cb.IsChecked == true;
        foreach (var i in _browserItems.Where(i => i.Key.EndsWith("." + cat)))
            i.IsChecked = on;
        UpdateSelectedCount();
        SaveSettings();
    }

    private void SyncMasters()
    {
        foreach (var cb in new[] { MasterHistory, MasterCookies, MasterPasswords, MasterAutofill })
        {
            var items = _browserItems.Where(i => i.Key.EndsWith("." + (string)cb.Tag)).ToList();
            cb.IsEnabled = items.Count > 0;
            cb.IsChecked = items.Count > 0 && items.All(i => i.IsChecked);
        }
    }

    // ─────────────────────────── scan / clean ───────────────────────────

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        NavHome.IsChecked = sender == BigScan || sender == BtnScan || NavHome.IsChecked == true;
        await ScanAsync();
    }

    internal async Task ScanAsync()
    {
        var items = AllItems.Where(i => i.IsChecked).ToList();
        foreach (var i in AllItems.Where(i => !i.IsChecked)) i.ResetResult();
        if (items.Count == 0) { HomeStatus.Text = "ما اخترت أي عنصر للفحص"; return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true, "جاري الفحص...");
        BigText.Text = "جاري الفحص";
        long total = 0; int files = 0;
        try
        {
            for (int n = 0; n < items.Count; n++)
            {
                var item = items[n];
                HomeStatus.Text = $"فحص: {item.Group} — {item.Title}";
                BigSub.Text = $"{n + 1} / {items.Count}";
                await Task.Run(() => item.Scan(ct), ct);
                if (item.Bytes > 0) total += item.Bytes;
                files += item.Count;
                HomeProgress.Value = (n + 1) * 100.0 / items.Count;
                StatFound.Text = Fmt.Ui(total);
            }
            StatFoundSub.Text = $"{files} عنصر في {items.Count} قسم";
            HomeStatus.Text = $"اكتمل الفحص: {Fmt.Ui(total)} قابلة للتنظيف";
            BigText.Text = Fmt.Ui(total);
            BigSub.Text = "اضغط «تنظيف الآن»";
            Log.Write($"فحص: {Fmt.Ui(total)} في {files} عنصر");
        }
        catch (OperationCanceledException)
        {
            HomeStatus.Text = "أُلغي الفحص";
            BigText.Text = "فحص ذكي"; BigSub.Text = "اضغط للبدء";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var items = AllItems.Where(i => i.IsChecked).ToList();
        if (items.Count == 0) { Ask("ما اخترت أي عنصر للتنظيف.", MessageBoxButton.OK, MessageBoxImage.Information); return; }

        // 1) confirm anything sensitive
        var sensitive = items.Where(i => i.IsSensitive).ToList();
        if (sensitive.Count > 0)
        {
            string list = string.Join("\n", sensitive.Select(s => $"• {s.Group}: {s.Title}"));
            if (Ask($"راح ينمسح التالي ولا يمكن إرجاعه:\n\n{list}\n\nمتأكد تريد تكمل؟", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        // 2) apps that lock their files must be closed
        var running = items.SelectMany(i => i.LockingProcesses).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p => Process.GetProcessesByName(p).Length > 0).ToList();
        if (running.Count > 0)
        {
            bool close = OptAutoClose.IsChecked == true;
            if (!close)
            {
                var r = Ask($"هذي البرامج مفتوحة حالياً:\n\n{string.Join("، ", running)}\n\nنعم = أسدّها وأنظّف\nلا = أتخطّى تنظيفها\nإلغاء = أوقف العملية",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel || r == MessageBoxResult.None) return;
                close = r == MessageBoxResult.Yes;
            }
            if (close)
            {
                SetBusy(true, "جاري إغلاق البرامج...");
                await Task.Run(() => CloseProcesses(running));
                SetBusy(false);
            }
            else
            {
                items = items.Where(i => !i.LockingProcesses.Any(p => running.Contains(p, StringComparer.OrdinalIgnoreCase))).ToList();
            }
        }

        NavHome.IsChecked = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var report = new CleanReport();
        SetBusy(true, "جاري التنظيف...");
        BigText.Text = "جاري التنظيف";
        try
        {
            for (int n = 0; n < items.Count; n++)
            {
                var item = items[n];
                HomeStatus.Text = $"تنظيف: {item.Group} — {item.Title}";
                BigSub.Text = $"{n + 1} / {items.Count}";
                await Task.Run(() => item.Clean(report, ct), ct);
                HomeProgress.Value = (n + 1) * 100.0 / items.Count;
            }
        }
        catch (OperationCanceledException) { report.Note("أُوقف التنظيف من قبل المستخدم"); }
        finally { SetBusy(false); }

        string summary = $"تم تحرير {Fmt.Ui(report.FreedBytes)} • حُذف {report.Deleted} عنصر";
        if (report.Skipped > 0) summary += $" • تُخطّي {report.Skipped} (مستخدم حالياً)";
        Log.Write("✓ " + summary);
        HomeStatus.Text = summary;
        StatLast.Text = Fmt.Ui(report.FreedBytes);
        StatLastSub.Text = $"{DateTime.Now:yyyy/MM/dd HH:mm} — {report.Deleted} عنصر";
        StatFound.Text = Fmt.Ui(0);
        StatFoundSub.Text = "الجهاز نظيف ✨";
        BigText.Text = "✨ نظيف";
        BigSub.Text = Fmt.Ui(report.FreedBytes) + " تحررت";
    }

    private static void CloseProcesses(IEnumerable<string> names)
    {
        var procs = names.SelectMany(Process.GetProcessesByName).ToList();
        foreach (var p in procs) { try { p.CloseMainWindow(); } catch { } }
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 8000 && procs.Any(p => { try { return !p.HasExited; } catch { return false; } }))
            Thread.Sleep(250);
        foreach (var p in procs)
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
        }
        Thread.Sleep(800); // let file handles release
        foreach (var p in procs) p.Dispose();
    }

    // ─────────────────────────── Windows Update ───────────────────────────

    private void RefreshWu()
    {
        var s = WindowsUpdateControl.GetStatus();
        Color c; string title, sub, side;
        if (s.IsStopped)
        {
            c = (Color)FindResource("RedColor");
            title = "التحديثات موقوفة تماماً";
            sub = "الخدمات معطّلة والسياسة تمنع التحديث التلقائي.";
            side = "⛔ موقوفة";
        }
        else if (s.IsPartial)
        {
            c = Color.FromRgb(0xFF, 0xC1, 0x4D);
            title = "التحديثات موقوفة جزئياً";
            sub = "بعض الإعدادات تغيّرت (ممكن من Windows نفسه). اضغط «إيقاف تام» أو «إعادة التفعيل» لتثبيت الحالة.";
            side = "⚠ جزئياً";
        }
        else
        {
            c = (Color)FindResource("GreenColor");
            title = "التحديثات تعمل";
            sub = "Windows يتحدث تلقائياً.";
            side = "✓ تعمل";
        }
        WuDot.Fill = new SolidColorBrush(c);
        WuDotGlow.Color = c;
        WuTitle.Text = title;
        WuSub.Text = sub;
        SideWuText.Text = side;
        SideWuText.Foreground = new SolidColorBrush(c);
    }

    private async void WuOff_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (Ask("راح يتم إيقاف تحديثات Windows إيقافاً تاماً (الخدمات + السياسة + المهام المجدولة).\n\nتگدر ترجعها بزر «إعادة التفعيل». نكمل؟",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await RunWu(WindowsUpdateControl.Disable, "جاري إيقاف التحديثات...", createRestorePoint: true);
    }

    private async void WuOn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await RunWu(WindowsUpdateControl.Enable, "جاري إعادة تفعيل التحديثات...", createRestorePoint: false);
    }

    private async Task RunWu(Func<List<string>> action, string status, bool createRestorePoint)
    {
        SetBusy(true, status);
        WuLog.Text = status + Environment.NewLine;
        try
        {
            if (createRestorePoint && OptRestore.IsChecked == true)
            {
                WuLog.AppendText("جاري إنشاء نقطة استعادة (قد تاخذ دقيقة)..." + Environment.NewLine);
                var (_, msg) = await Task.Run(() => RestorePoint.EnsureCreated());
                WuLog.AppendText(msg + Environment.NewLine);
            }
            var lines = await Task.Run(() => action());
            foreach (var l in lines) WuLog.AppendText(l + Environment.NewLine);
            WuLog.AppendText("— انتهى —" + Environment.NewLine);
        }
        finally
        {
            SetBusy(false, "جاهز");
            RefreshWu();
        }
    }

    // ─────────────────────────── Startup ───────────────────────────

    private async Task LoadStartupAsync()
    {
        var list = await Task.Run(() => StartupManager.List());
        StartupList.ItemsSource = list;
        NoStartup.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void StartupRefresh_Click(object sender, RoutedEventArgs e) => await LoadStartupAsync();

    // ─────────────────────────── Privacy ───────────────────────────

    private async Task LoadPrivacyAsync()
    {
        _privacy = PrivacyControl.Create();
        await Task.Run(() => _privacy.ForEach(t => t.Refresh()));
        PrivacyList.ItemsSource = _privacy;
    }

    private async void Privacy_Click(object sender, RoutedEventArgs e)
    {
        var cb = (CheckBox)sender;
        if (cb.DataContext is not PrivacyTweak t) return;
        bool want = cb.IsChecked == true;
        if (_busy) { cb.SetCurrentValue(CheckBox.IsCheckedProperty, t.On); return; }

        SetBusy(true, "جاري تطبيق إعداد الخصوصية...");
        cb.IsEnabled = false;
        try
        {
            if (want && OptRestore.IsChecked == true)
                await Task.Run(() => RestorePoint.EnsureCreated());
            await Task.Run(() => t.Toggle(want));
        }
        finally
        {
            cb.IsEnabled = true;
            cb.SetCurrentValue(CheckBox.IsCheckedProperty, t.On);
            SetBusy(false, "جاهز");
        }
    }

    // ─────────────────────────── Settings ───────────────────────────

    private async void RestoreNow_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true, "جاري إنشاء نقطة استعادة...");
        try
        {
            var (ok, msg) = await Task.Run(() => RestorePoint.EnsureCreated());
            Ask(msg, MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally { SetBusy(false, "جاهز"); }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Log.Dir}\"") { UseShellExecute = true });
        }
        catch { }
    }
}
