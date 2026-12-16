namespace SweepX.Core;

/// <summary>
/// File-system access with safety rails:
///  - never follows junctions / symbolic links (so deletion can't escape the target folder)
///  - refuses shallow or protected roots (drive roots, Windows, Program Files, user profile root...)
///  - never deletes the root folder itself
/// </summary>
public static class SafeFs
{
    private static readonly EnumerationOptions Opts = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // include hidden/system files, skip links
        ReturnSpecialDirectories = false,
    };

    private static readonly EnumerationOptions OptsRecursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    private static string Norm(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    private static readonly Lazy<HashSet<string>> Protected = new(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p) { if (!string.IsNullOrWhiteSpace(p)) { try { set.Add(Norm(p)); } catch { } } }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.System));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        try { Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")); } catch { }
        Add(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))); // C:\Users
        return set;
    });

    /// <summary>True when a folder may be used as a cleaning root.</summary>
    public static bool IsAllowedRoot(string dir)
    {
        try
        {
            string full = Norm(dir);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            if (string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase)) return false;
            // require at least two levels below the drive root, e.g. C:\Windows\Temp
            var rel = full.Substring(root.Length).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            if (rel.Length < 2) return false;
            if (Protected.Value.Contains(full)) return false;
            return true;
        }
        catch { return false; }
    }

    private static bool IsUsableDir(string dir)
    {
        if (!IsAllowedRoot(dir)) return false;
        try
        {
            var di = new DirectoryInfo(dir);
            if (!di.Exists) return false;
            if (di.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false; // root itself is a link
            return true;
        }
        catch { return false; }
    }

    public static IEnumerable<FileInfo> EnumerateFiles(PathRule rule)
    {
        if (!IsUsableDir(rule.Dir)) yield break;
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(rule.Dir).EnumerateFiles(rule.Pattern, rule.Recursive ? OptsRecursive : Opts);
        }
        catch { yield break; }

        using var e = files.GetEnumerator();
        while (true)
        {
            FileInfo? cur;
            try
            {
                if (!e.MoveNext()) break;
                cur = e.Current;
            }
            catch { break; }
            if (cur != null) yield return cur;
        }
    }

    /// <summary>A single explicit file, only if its folder is an allowed root and it is not a link.</summary>
    public static FileInfo? SafeFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            if (fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            if (fi.DirectoryName == null || !IsAllowedRoot(fi.DirectoryName)) return null;
            return fi;
        }
        catch { return null; }
    }

    /// <summary>A hard-coded, well-known junk file that lives in a protected folder (e.g. C:\Windows\MEMORY.DMP).</summary>
    public static FileInfo? KnownJunkFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return fi;
        }
        catch { return null; }
    }

    public static bool TryDelete(FileInfo f)
    {
        try
        {
            f.Refresh();
            if (!f.Exists) return true;
            if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if ((f.Attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
                f.Attributes = FileAttributes.Normal;
            f.Delete();
            return true;
        }
        catch { return false; } // locked / in use / access denied: skipped
    }

    /// <summary>Removes empty sub-folders (deepest first). Never removes the root or follows links.</summary>
    public static void RemoveEmptySubdirs(string root)
    {
        if (!IsUsableDir(root)) return;
        List<DirectoryInfo> dirs;
        try { dirs = new DirectoryInfo(root).EnumerateDirectories("*", OptsRecursive).ToList(); }
        catch { return; }
        foreach (var d in dirs.OrderByDescending(x => x.FullName.Length))
        {
            try
            {
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!d.EnumerateFileSystemInfos().Any()) d.Delete(false);
            }
            catch { }
        }
    }

    /// <summary>Total size of files under a folder (no links followed).</summary>
    public static (long Bytes, int Count) Measure(string dir)
    {
        long b = 0; int c = 0;
        foreach (var f in EnumerateFiles(new PathRule(dir)))
        {
            try { b += f.Length; c++; } catch { }
        }
        return (b, c);
    }
}
