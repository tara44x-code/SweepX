using Microsoft.Win32;

namespace SweepX.Core;

/// <summary>
/// Startup programs. Enabling/disabling uses the same "StartupApproved" flags as Task Manager,
/// so nothing is deleted and every change can be reverted (here or in Task Manager).
/// </summary>
public sealed class StartupEntry : ObservableObject
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Location { get; init; }
    internal required RegistryKey Hive { get; init; }
    internal required string ApprovedKey { get; init; }

    private bool _enabled;
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            if (StartupManager.SetEnabled(this, value)) Set(ref _enabled, value);
            else OnPropertyChanged();
        }
    }

    internal void InitEnabled(bool v) => _enabled = v;
}

public static class StartupManager
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        AddRun(list, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "المستخدم");
        AddRun(list, Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "كل المستخدمين");
        AddRun(list, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "كل المستخدمين (32-bit)");
        AddFolder(list, Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "مجلد بدء التشغيل");
        AddFolder(list, Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "مجلد بدء التشغيل العام");
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void AddRun(List<StartupEntry> list, RegistryKey hive, string path, string approvedSub, string where)
    {
        try
        {
            using var k = hive.OpenSubKey(path);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var e = new StartupEntry
                {
                    Name = name,
                    Command = k.GetValue(name)?.ToString() ?? "",
                    Location = where,
                    Hive = hive,
                    ApprovedKey = Approved + approvedSub,
                };
                e.InitEnabled(ReadEnabled(hive, Approved + approvedSub, name));
                list.Add(e);
            }
        }
        catch { }
    }

    private static void AddFolder(List<StartupEntry> list, RegistryKey hive, string dir, string where)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string file = Path.GetFileName(f);
                if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var e = new StartupEntry
                {
                    Name = file,
                    Command = f,
                    Location = where,
                    Hive = hive,
                    ApprovedKey = Approved + "StartupFolder",
                };
                e.InitEnabled(ReadEnabled(hive, Approved + "StartupFolder", file));
                list.Add(e);
            }
        }
        catch { }
    }

    /// <summary>Task Manager format: first byte even (02/06) = enabled, odd (03/07) = disabled; missing = enabled.</summary>
    public static bool IsEnabledBlob(byte[]? blob) => blob == null || blob.Length == 0 || (blob[0] & 1) == 0;

    public static byte[] MakeBlob(bool enabled, DateTime utcNow)
    {
        var b = new byte[12];
        b[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(utcNow.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    private static bool ReadEnabled(RegistryKey hive, string key, string name)
    {
        try
        {
            using var k = hive.OpenSubKey(key);
            return IsEnabledBlob(k?.GetValue(name) as byte[]);
        }
        catch { return true; }
    }

    internal static bool SetEnabled(StartupEntry e, bool enabled)
    {
        try
        {
            using var k = e.Hive.CreateSubKey(e.ApprovedKey, true);
            k.SetValue(e.Name, MakeBlob(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
            Log.Write($"بدء التشغيل: {(enabled ? "تفعيل" : "تعطيل")} {e.Name}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"بدء التشغيل: فشل تغيير {e.Name}: {ex.Message}");
            return false;
        }
    }
}
