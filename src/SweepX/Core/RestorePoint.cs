using System.Text.Json;
using Microsoft.Win32;

namespace SweepX.Core;

public static class RestorePoint
{
    private static bool _createdThisSession;
    private const string SrKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";

    /// <summary>Creates a system restore point once per app session. Returns a user-facing message.</summary>
    public static (bool Ok, string Message) EnsureCreated()
    {
        if (_createdThisSession) return (true, "نقطة الاستعادة موجودة لهذه الجلسة");

        // Windows allows only one restore point per 24h by default; lift that limit temporarily.
        object? oldFreq = null;
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(SrKey, true);
            oldFreq = k.GetValue("SystemRestorePointCreationFrequency");
            k.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);
        }
        catch { }

        var (code, output) = Shell.Run(Shell.SystemExe(@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Checkpoint-Computer -Description 'SweepX' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop\"",
            300_000);

        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(SrKey, true);
            if (k != null)
            {
                if (oldFreq == null) k.DeleteValue("SystemRestorePointCreationFrequency", false);
                else k.SetValue("SystemRestorePointCreationFrequency", oldFreq, RegistryValueKind.DWord);
            }
        }
        catch { }

        if (code == 0)
        {
            _createdThisSession = true;
            Log.Write("✓ أُنشئت نقطة استعادة للنظام");
            return (true, "✓ أُنشئت نقطة استعادة للنظام");
        }
        Log.Write("نقطة الاستعادة فشلت: " + output);
        return (false, "تعذّر إنشاء نقطة استعادة (قد تكون حماية النظام مطفأة).");
    }
}

public sealed class AppSettings
{
    public Dictionary<string, bool> Checked { get; set; } = new();
    public bool RestorePointBeforeSystemChanges { get; set; } = true;
    public bool AutoCloseBrowsers { get; set; } = false;
    public bool AutoScanUsb { get; set; } = true;
    public bool ShowIntro { get; set; } = true;
    public ThemeSettings Theme { get; set; } = new();

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SweepX", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
