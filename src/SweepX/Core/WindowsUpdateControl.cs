using Microsoft.Win32;

namespace SweepX.Core;

/// <summary>
/// Full stop / restore of Windows Update.
/// Stop = services disabled + group policy + scheduled tasks disabled.
/// Restore = everything back to Windows defaults.
/// </summary>
public static class WindowsUpdateControl
{
    private const string PolicyWU = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string PolicyAU = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";

    // service, default start type, delayed-auto
    private static readonly (string Name, int DefaultStart, bool Delayed)[] Svcs =
    {
        ("wuauserv", 3, false),     // Windows Update
        ("UsoSvc", 2, true),        // Update Orchestrator
        ("WaaSMedicSvc", 3, false), // Update Medic (re-enables updates if left on)
        ("uhssvc", 2, true),        // Microsoft Update Health Service (if present)
    };

    private static readonly string[] TaskFolders =
    {
        @"\Microsoft\Windows\WindowsUpdate\",
        @"\Microsoft\Windows\UpdateOrchestrator\",
        @"\Microsoft\Windows\WaaSMedic\",
    };

    public sealed record Status(bool ServiceDisabled, bool PolicyBlocked, int ServiceStart)
    {
        public bool IsStopped => ServiceDisabled && PolicyBlocked;
        public bool IsPartial => ServiceDisabled != PolicyBlocked;
    }

    public static Status GetStatus()
    {
        int start = Services.GetStartType("wuauserv");
        bool policy = false;
        try
        {
            using var au = Registry.LocalMachine.OpenSubKey(PolicyAU);
            policy = au?.GetValue("NoAutoUpdate") is int v && v == 1;
        }
        catch { }
        return new Status(start == 4, policy, start);
    }

    public static List<string> Disable()
    {
        var log = new List<string>();
        foreach (var (name, _, _) in Svcs)
        {
            if (!Services.Exists(name)) continue;
            if (Services.IsRunning(name)) Services.Stop(name);
            log.Add(Services.SetStartType(name, 4) ? $"✓ أُوقفت الخدمة {name}" : $"✗ تعذّر إيقاف {name}");
        }

        try
        {
            using (var au = Registry.LocalMachine.CreateSubKey(PolicyAU, true))
            {
                au.SetValue("NoAutoUpdate", 1, RegistryValueKind.DWord);
                au.SetValue("AUOptions", 1, RegistryValueKind.DWord);
                au.SetValue("NoAutoRebootWithLoggedOnUsers", 1, RegistryValueKind.DWord);
            }
            using (var wu = Registry.LocalMachine.CreateSubKey(PolicyWU, true))
            {
                wu.SetValue("ExcludeWUDriversInQualityUpdate", 1, RegistryValueKind.DWord);
                wu.SetValue("DisableOSUpgrade", 1, RegistryValueKind.DWord);
            }
            log.Add("✓ تم ضبط سياسة المجموعة لمنع التحديث التلقائي");
        }
        catch (Exception ex) { log.Add("✗ سياسة المجموعة: " + ex.Message); }

        int tasks = SetTasks(enable: false);
        log.Add($"✓ عُطّلت {tasks} مهمة مجدولة للتحديث (بعضها محمي من النظام وقد يُتخطّى)");
        log.ForEach(Log.Write);
        return log;
    }

    public static List<string> Enable()
    {
        var log = new List<string>();
        foreach (var (name, start, delayed) in Svcs)
        {
            if (!Services.Exists(name)) continue;
            log.Add(Services.SetStartType(name, start, delayed) ? $"✓ أُعيدت الخدمة {name}" : $"✗ تعذّر إعادة {name}");
        }

        try
        {
            using (var au = Registry.LocalMachine.OpenSubKey(PolicyAU, true))
            {
                if (au != null)
                    foreach (var v in new[] { "NoAutoUpdate", "AUOptions", "NoAutoRebootWithLoggedOnUsers" })
                        au.DeleteValue(v, false);
            }
            using (var wu = Registry.LocalMachine.OpenSubKey(PolicyWU, true))
            {
                if (wu != null)
                    foreach (var v in new[] { "ExcludeWUDriversInQualityUpdate", "DisableOSUpgrade" })
                        wu.DeleteValue(v, false);
            }
            log.Add("✓ أُزيلت قيود سياسة المجموعة");
        }
        catch (Exception ex) { log.Add("✗ سياسة المجموعة: " + ex.Message); }

        int tasks = SetTasks(enable: true);
        log.Add($"✓ فُعّلت {tasks} مهمة مجدولة");
        Services.Start("wuauserv");
        log.ForEach(Log.Write);
        return log;
    }

    private static int SetTasks(bool enable)
    {
        int n = 0;
        foreach (var folder in TaskFolders)
        {
            var (code, csv) = Shell.Run(Shell.SystemExe("schtasks.exe"), $"/Query /FO CSV /NH /TN \"{folder}\"", 30_000);
            if (code != 0) continue;
            var names = csv.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("\"\\"))
                .Select(l => l.Substring(1, l.IndexOf('"', 1) - 1))
                .Distinct();
            foreach (var tn in names)
            {
                var (c, _) = Shell.Run(Shell.SystemExe("schtasks.exe"), $"/Change /TN \"{tn}\" {(enable ? "/ENABLE" : "/DISABLE")}", 30_000);
                if (c == 0) n++;
            }
        }
        return n;
    }
}
