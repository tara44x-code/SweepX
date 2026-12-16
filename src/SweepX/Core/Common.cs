using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace SweepX.Core;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler == null) return;
        var args = new PropertyChangedEventArgs(name);
        // always notify on the UI thread (scans run on worker threads)
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) handler(this, args);
        else d.BeginInvoke(() => handler(this, args));
    }

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public static class Fmt
{
    public static string Bytes(long b)
    {
        if (b < 0) b = 0;
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} {u[0]}" : $"{v:0.##} {u[i]}";
    }

    /// <summary>Size with Arabic units, so it reads correctly inside right-to-left text.</summary>
    public static string Ui(long b)
    {
        if (b < 0) b = 0;
        string[] u = { "بايت", "كيلوبايت", "ميغابايت", "غيغابايت", "تيرابايت" };
        double v = b;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} {u[0]}" : $"{v:0.##} {u[i]}";
    }
}

public static class Shell
{
    /// <summary>Runs a console tool hidden, returns (exitCode, output). Never throws.</summary>
    public static (int Code, string Output) Run(string file, string args, int timeoutMs = 120_000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "failed to start");
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-2, "timeout");
            }
            return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    public static string SystemExe(string name)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);
}

public static class Log
{
    private static readonly object Lock = new();
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SweepX", "logs");

    public static event Action<string>? Line;

    public static void Write(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, $"sweepx-{DateTime.Now:yyyy-MM-dd}.log"), line + Environment.NewLine);
            }
        }
        catch { /* logging must never break the app */ }
        Line?.Invoke(line);
    }
}
