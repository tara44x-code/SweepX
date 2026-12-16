using Microsoft.Win32;

namespace SweepX.Core;

/// <summary>Windows service helpers via the registry and sc.exe (no extra packages needed).</summary>
public static class Services
{
    private const string Base = @"SYSTEM\CurrentControlSet\Services\";

    public static bool Exists(string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(Base + name);
        return k != null;
    }

    /// <summary>Start type from the registry: 2 auto, 3 manual, 4 disabled. -1 when missing.</summary>
    public static int GetStartType(string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(Base + name);
        return k?.GetValue("Start") is int v ? v : -1;
    }

    public static bool IsRunning(string name)
    {
        var (_, output) = Shell.Run(Shell.SystemExe("sc.exe"), $"query {name}", 15_000);
        return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    public static void Stop(string name)
    {
        Shell.Run(Shell.SystemExe("sc.exe"), $"stop {name}", 30_000);
        // wait up to ~15s for it to stop
        for (int i = 0; i < 30 && IsRunning(name); i++) Thread.Sleep(500);
    }

    public static void Start(string name) => Shell.Run(Shell.SystemExe("sc.exe"), $"start {name}", 30_000);

    /// <summary>Sets start type with sc.exe; falls back to writing the registry (needed for protected services).</summary>
    public static bool SetStartType(string name, int start, bool delayedAuto = false)
    {
        if (!Exists(name)) return true;
        string mode = start switch { 2 => delayedAuto ? "delayed-auto" : "auto", 3 => "demand", 4 => "disabled", _ => "demand" };
        var (code, _) = Shell.Run(Shell.SystemExe("sc.exe"), $"config {name} start= {mode}", 30_000);
        if (code == 0) return true;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(Base + name, writable: true);
            if (k == null) return false;
            k.SetValue("Start", start, RegistryValueKind.DWord);
            if (start == 2) k.SetValue("DelayedAutostart", delayedAuto ? 1 : 0, RegistryValueKind.DWord);
            return true;
        }
        catch { return false; }
    }
}
