namespace SweepX.Core;

/// <summary>Collects the outcome of a cleaning run. Thread-safe.</summary>
public sealed class CleanReport
{
    private readonly object _lock = new();
    public long FreedBytes { get; private set; }
    public int Deleted { get; private set; }
    public int Skipped { get; private set; }
    public List<string> Notes { get; } = new();

    public void AddDeleted(long bytes) { lock (_lock) { FreedBytes += bytes; Deleted++; } }
    public void AddFreed(long bytes, int count) { lock (_lock) { FreedBytes += bytes; Deleted += count; } }
    public void AddSkipped() { lock (_lock) Skipped++; }
    public void Note(string n) { lock (_lock) Notes.Add(n); Log.Write(n); }
}

public abstract class CleanItem : ObservableObject
{
    protected CleanItem(string key, string group, string title, string description)
    {
        Key = key; Group = group; Title = title; Description = description;
    }

    public string Key { get; }
    public string Group { get; }
    public string Title { get; }
    public string Description { get; }

    /// <summary>Red warning style in the UI (passwords, cookies...).</summary>
    public bool IsSensitive { get; init; }
    public bool DefaultChecked { get; init; } = true;

    /// <summary>Process names (without .exe) that must be closed before cleaning.</summary>
    public string[] LockingProcesses { get; init; } = Array.Empty<string>();

    private bool _isChecked;
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    private long _bytes = -1;
    public long Bytes { get => _bytes; private set { if (Set(ref _bytes, value)) OnPropertyChanged(nameof(ResultText)); } }

    private int _count;
    public int Count { get => _count; private set { if (Set(ref _count, value)) OnPropertyChanged(nameof(ResultText)); } }

    private string? _status;
    public string? Status { get => _status; set { if (Set(ref _status, value)) OnPropertyChanged(nameof(ResultText)); } }

    public string ResultText => Status ?? (Bytes < 0 ? "—" : Count == 0 && Bytes == 0 ? "نظيف ✓" : $"{Fmt.Bytes(Bytes)} • {Count} عنصر");

    public void Scan(CancellationToken ct)
    {
        Status = "جاري الفحص...";
        try
        {
            var (b, c) = ScanCore(ct);
            Bytes = b; Count = c;
            Status = null;
        }
        catch (OperationCanceledException) { Status = "أُلغي"; throw; }
        catch (Exception ex) { Status = "تعذّر الفحص"; Log.Write($"Scan {Key}: {ex.Message}"); }
    }

    public void Clean(CleanReport report, CancellationToken ct)
    {
        Status = "جاري التنظيف...";
        try
        {
            CleanCore(report, ct);
            Status = null;
            Bytes = 0; Count = 0;
            Status = "تم التنظيف ✓";
        }
        catch (OperationCanceledException) { Status = "أُلغي"; throw; }
        catch (Exception ex) { Status = "فشل"; report.Note($"خطأ في {Title}: {ex.Message}"); }
    }

    public void ResetResult() { Status = null; Bytes = -1; Count = 0; }

    protected abstract (long Bytes, int Count) ScanCore(CancellationToken ct);
    protected abstract void CleanCore(CleanReport report, CancellationToken ct);
}

/// <summary>A folder (optionally recursive) whose files matching a pattern are deleted.</summary>
public sealed record PathRule(string Dir, string Pattern = "*", bool Recursive = true, bool RemoveEmptyDirs = true);

public sealed class FileCleanItem : CleanItem
{
    private readonly Func<IEnumerable<PathRule>> _rules;
    private readonly Func<IEnumerable<string>> _files;

    public Action<CleanReport>? Before { get; init; }
    public Action<CleanReport>? After { get; init; }

    public FileCleanItem(string key, string group, string title, string description,
        Func<IEnumerable<PathRule>>? rules = null, Func<IEnumerable<string>>? files = null)
        : base(key, group, title, description)
    {
        _rules = rules ?? (() => Array.Empty<PathRule>());
        _files = files ?? (() => Array.Empty<string>());
    }

    private IEnumerable<FileInfo> Targets(CancellationToken ct)
    {
        foreach (var rule in _rules())
        {
            foreach (var f in SafeFs.EnumerateFiles(rule))
            {
                ct.ThrowIfCancellationRequested();
                yield return f;
            }
        }
        foreach (var path in _files())
        {
            ct.ThrowIfCancellationRequested();
            var fi = SafeFs.SafeFile(path);
            if (fi != null) yield return fi;
        }
    }

    protected override (long, int) ScanCore(CancellationToken ct)
    {
        long b = 0; int c = 0;
        foreach (var f in Targets(ct))
        {
            try { b += f.Length; c++; } catch { }
        }
        return (b, c);
    }

    protected override void CleanCore(CleanReport report, CancellationToken ct)
    {
        Before?.Invoke(report);
        try
        {
            foreach (var f in Targets(ct).ToList())
            {
                ct.ThrowIfCancellationRequested();
                long len = 0;
                try { len = f.Length; } catch { }
                if (SafeFs.TryDelete(f)) report.AddDeleted(len);
                else report.AddSkipped();
            }
            foreach (var rule in _rules())
                if (rule.Recursive && rule.RemoveEmptyDirs) SafeFs.RemoveEmptySubdirs(rule.Dir);
        }
        finally
        {
            After?.Invoke(report);
        }
    }
}

/// <summary>An item driven by custom code (recycle bin, DNS cache, registry MRU, SQL...).</summary>
public sealed class ActionCleanItem : CleanItem
{
    private readonly Func<CancellationToken, (long, int)> _scan;
    private readonly Action<CleanReport, CancellationToken> _clean;

    public ActionCleanItem(string key, string group, string title, string description,
        Func<CancellationToken, (long, int)> scan, Action<CleanReport, CancellationToken> clean)
        : base(key, group, title, description)
    {
        _scan = scan; _clean = clean;
    }

    protected override (long, int) ScanCore(CancellationToken ct) => _scan(ct);
    protected override void CleanCore(CleanReport report, CancellationToken ct) => _clean(report, ct);
}
