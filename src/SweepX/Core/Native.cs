using System.Runtime.InteropServices;

namespace SweepX.Core;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential, Pack = 0)]
    public struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    public const uint SHERB_NOCONFIRMATION = 0x1;
    public const uint SHERB_NOPROGRESSUI = 0x2;
    public const uint SHERB_NOSOUND = 0x4;

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    public static extern uint DnsFlushResolverCache();

    /// <summary>Shell APIs are safest on an STA thread.</summary>
    private static T Sta<T>(Func<T> f)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() => { try { result = f(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (error != null) throw error;
        return result;
    }

    public static (long Bytes, int Count) QueryRecycleBin() => Sta(QueryRecycleBinCore);

    public static bool EmptyRecycleBin() => Sta(EmptyRecycleBinCore);

    private static (long Bytes, int Count) QueryRecycleBinCore()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        int hr = SHQueryRecycleBin(null, ref info);
        return hr == 0 ? (info.i64Size, (int)Math.Min(int.MaxValue, info.i64NumItems)) : (0, 0);
    }

    private static bool EmptyRecycleBinCore()
    {
        int hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        // S_OK, or E_UNEXPECTED (0x8000FFFF) when already empty
        return hr == 0 || unchecked((uint)hr) == 0x8000FFFF;
    }
}
