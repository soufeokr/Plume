using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Plume;

/// <summary>Appels à Windows : dossier Téléchargements, coins arrondis, plafond de processeur.</summary>
static class Native
{
    // ───────── Dossier Téléchargements ─────────

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    public static string DownloadsFolder()
    {
        try
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                var path = Marshal.PtrToStringUni(ptr);
                Marshal.FreeCoTaskMem(ptr);
                if (!string.IsNullOrEmpty(path)) return path;
            }
        }
        catch { }
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    // ───────── Coins arrondis (Windows 11) ─────────

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void RoundCorners(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
        }
        catch { /* Windows 10 : coins droits, sans importance */ }
    }

    // ───────── Plafond de processeur (objet « job » Windows) ─────────

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref CpuRateInfo info, int size);

    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    struct CpuRateInfo
    {
        public uint ControlFlags;
        public uint CpuRate; // en centièmes de pourcent : 5000 = 50 %
    }

    const int JobObjectCpuRateControlInformation = 15;
    const uint CpuRateEnable = 0x1;
    const uint CpuRateHardCap = 0x4;
    const uint ProcessSetQuota = 0x0100;
    const uint ProcessTerminate = 0x0001;

    static IntPtr _job;
    static readonly HashSet<int> _assigned = new();

    /// <summary>
    /// Plafonne le processeur utilisé par ces processus (100 = pas de limite).
    /// Renvoie le nombre de processus soumis au plafond.
    /// </summary>
    public static int SetCpuLimit(int percent, IEnumerable<int> pids)
    {
        percent = Math.Clamp(percent, 5, 100);
        var current = new HashSet<int>(pids);
        _assigned.RemoveWhere(p => !current.Contains(p));

        if (_job == IntPtr.Zero) _job = CreateJobObject(IntPtr.Zero, null);
        if (_job == IntPtr.Zero) return 0;

        var info = new CpuRateInfo { ControlFlags = CpuRateEnable | CpuRateHardCap, CpuRate = (uint)(percent * 100) };
        if (!SetInformationJobObject(_job, JobObjectCpuRateControlInformation, ref info, Marshal.SizeOf<CpuRateInfo>()))
            return 0;

        foreach (var pid in current)
        {
            if (_assigned.Contains(pid)) continue;
            var handle = OpenProcess(ProcessSetQuota | ProcessTerminate, false, pid);
            if (handle == IntPtr.Zero) continue;
            try { if (AssignProcessToJobObject(_job, handle)) _assigned.Add(pid); }
            finally { CloseHandle(handle); }
        }
        return _assigned.Count;
    }
}
