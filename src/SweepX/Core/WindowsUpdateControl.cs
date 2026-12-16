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
        // the "healing" services go first: WaaSMedic/Orchestrator re-enable wuauserv if they are still alive
        foreach (var (name, _, _) in Svcs.AsEnumerable().Reverse())
        {
            if (!Services.Exists(name)) continue;
            Services.SetStartType(name, 4);
            if (Services.IsRunning(name)) Services.Stop(name);
            log.Add(Services.GetStartType(name) == 4 ? $"✓ أُوقفت الخدمة {name}" : $"✗ تعذّر إيقاف {name}");
        }
        // verify: if anything switched wuauserv back on meanwhile, stop it again
        for (int i = 0; i < 5 && (Services.GetStartType("wuauserv") != 4 || Services.IsRunning("wuauserv")); i++)
        {
            Services.SetStartType("wuauserv", 4);
            Services.Stop("wuauserv");
            Thread.Sleep(1000);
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
        log.Add($"✓ عُطّلت {tasks} من {LastTasks.Found} مهمة مجدولة للتحديث (المحمية من النظام تُتخطّى، والخدمات الموقوفة تمنعها من العمل)");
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
        log.Add($"✓ فُعّلت {tasks} من {LastTasks.Found} مهمة مجدولة");
        Services.Start("wuauserv");
        log.ForEach(Log.Write);
        return log;
    }

    /// <summary>Tasks changed / found by the last Disable or Enable (for the UI and the self-test).</summary>
    public static (int Changed, int Found) LastTasks { get; private set; }

    private static int SetTasks(bool enable)
    {
        // list every task once, keep only those in the update folders
        var (code, csv) = Shell.Run(Shell.SystemExe("schtasks.exe"), "/Query /FO CSV /NH", 60_000);
        var names = new List<string>();
        _ = code; // schtasks may report access-denied folders yet still list the rest
        {
            foreach (var raw in csv.Split('\n'))
            {
                string l = raw.Trim();
                if (!l.StartsWith("\"\\")) continue;
                int end = l.IndexOf('"', 1);
                if (end <= 1) continue;
                string tn = l.Substring(1, end - 1);
                if (TaskFolders.Any(f => tn.StartsWith(f, StringComparison.OrdinalIgnoreCase)) && !names.Contains(tn))
                    names.Add(tn);
            }
        }
        int n = 0;
        foreach (var tn in names)
        {
            var (c, _) = Shell.Run(Shell.SystemExe("schtasks.exe"), $"/Change /TN \"{tn}\" {(enable ? "/ENABLE" : "/DISABLE")}", 30_000);
            if (c == 0) n++;
        }
        LastTasks = (n, names.Count);
        return n;
    }
}
