using Microsoft.Win32;

namespace SweepX.Core;

/// <summary>A reversible privacy tweak with a live state.</summary>
public sealed class PrivacyTweak : ObservableObject
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required Func<bool> IsApplied { get; init; }
    public required Action Apply { get; init; }
    public required Action Revert { get; init; }

    private bool _on;
    public bool On { get => _on; private set => Set(ref _on, value); }

    public void Refresh() { try { On = IsApplied(); } catch { On = false; } }

    public void Toggle(bool apply)
    {
        try
        {
            if (apply) Apply(); else Revert();
            Log.Write($"الخصوصية: {(apply ? "تفعيل" : "إلغاء")} — {Title}");
        }
        catch (Exception ex) { Log.Write($"الخصوصية: فشل {Title}: {ex.Message}"); }
        Refresh();
    }
}

public static class PrivacyControl
{
    private static int? ReadDword(RegistryKey hive, string key, string name)
    {
        try { using var k = hive.OpenSubKey(key); return k?.GetValue(name) is int v ? v : null; }
        catch { return null; }
    }

    private static void SetDword(RegistryKey hive, string key, string name, int value)
    {
        using var k = hive.CreateSubKey(key, true);
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static void DeleteValue(RegistryKey hive, string key, string name)
    {
        using var k = hive.OpenSubKey(key, true);
        k?.DeleteValue(name, false);
    }

    private const string DataCollection = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection";
    private const string SystemPolicy = @"SOFTWARE\Policies\Microsoft\Windows\System";
    private const string AdInfo = @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string BingSearch = @"Software\Policies\Microsoft\Windows\Explorer";

    public static List<PrivacyTweak> Create() => new()
    {
        new PrivacyTweak
        {
            Title = "إيقاف تتبع Windows (Telemetry)",
            Description = "يوقف إرسال بيانات الاستخدام لمايكروسوفت وخدمة DiagTrack",
            IsApplied = () => ReadDword(Registry.LocalMachine, DataCollection, "AllowTelemetry") == 0 && Services.GetStartType("DiagTrack") == 4,
            Apply = () =>
            {
                SetDword(Registry.LocalMachine, DataCollection, "AllowTelemetry", 0);
                if (Services.IsRunning("DiagTrack")) Services.Stop("DiagTrack");
                Services.SetStartType("DiagTrack", 4);
            },
            Revert = () =>
            {
                DeleteValue(Registry.LocalMachine, DataCollection, "AllowTelemetry");
                Services.SetStartType("DiagTrack", 2);
                Services.Start("DiagTrack");
            },
        },
        new PrivacyTweak
        {
            Title = "إيقاف سجل النشاطات",
            Description = "يمنع Windows من حفظ ورفع سجل البرامج والملفات اللي تفتحها",
            IsApplied = () => ReadDword(Registry.LocalMachine, SystemPolicy, "PublishUserActivities") == 0,
            Apply = () =>
            {
                SetDword(Registry.LocalMachine, SystemPolicy, "PublishUserActivities", 0);
                SetDword(Registry.LocalMachine, SystemPolicy, "UploadUserActivities", 0);
                SetDword(Registry.LocalMachine, SystemPolicy, "EnableActivityFeed", 0);
            },
            Revert = () =>
            {
                DeleteValue(Registry.LocalMachine, SystemPolicy, "PublishUserActivities");
                DeleteValue(Registry.LocalMachine, SystemPolicy, "UploadUserActivities");
                DeleteValue(Registry.LocalMachine, SystemPolicy, "EnableActivityFeed");
            },
        },
        new PrivacyTweak
        {
            Title = "إيقاف معرّف الإعلانات",
            Description = "يمنع التطبيقات من تتبعك لعرض إعلانات مخصصة",
            IsApplied = () => ReadDword(Registry.CurrentUser, AdInfo, "Enabled") == 0,
            Apply = () => SetDword(Registry.CurrentUser, AdInfo, "Enabled", 0),
            Revert = () => SetDword(Registry.CurrentUser, AdInfo, "Enabled", 1),
        },
        new PrivacyTweak
        {
            Title = "إيقاف الاقتراحات والإعلانات في Windows",
            Description = "تطبيقات مقترحة بقائمة ابدأ ونصائح وإعلانات شاشة القفل",
            IsApplied = () => ReadDword(Registry.CurrentUser, Cdm, "SystemPaneSuggestionsEnabled") == 0,
            Apply = () =>
            {
                foreach (var v in new[] { "SystemPaneSuggestionsEnabled", "SilentInstalledAppsEnabled", "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled", "SubscribedContent-310093Enabled", "RotatingLockScreenOverlayEnabled" })
                    SetDword(Registry.CurrentUser, Cdm, v, 0);
            },
            Revert = () =>
            {
                foreach (var v in new[] { "SystemPaneSuggestionsEnabled", "SilentInstalledAppsEnabled", "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled", "SubscribedContent-310093Enabled", "RotatingLockScreenOverlayEnabled" })
                    SetDword(Registry.CurrentUser, Cdm, v, 1);
            },
        },
        new PrivacyTweak
        {
            Title = "إيقاف بحث Bing بقائمة ابدأ",
            Description = "البحث بقائمة ابدأ يبقى محلي على جهازك فقط",
            IsApplied = () => ReadDword(Registry.CurrentUser, BingSearch, "DisableSearchBoxSuggestions") == 1,
            Apply = () => SetDword(Registry.CurrentUser, BingSearch, "DisableSearchBoxSuggestions", 1),
            Revert = () => DeleteValue(Registry.CurrentUser, BingSearch, "DisableSearchBoxSuggestions"),
        },
    };
}
