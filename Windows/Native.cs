using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Plume;

/// <summary>Appels à Windows : dossier Téléchargements, coins arrondis, plafond de processeur.</summary>
static class Native
{
    // ───────── Processus du moteur (mesure de la mémoire) ─────────

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);

    public readonly record struct ProcessInfo(int Pid, int Parent, string Name, long PrivateWorkingSet, long PrivateBytes, TimeSpan Cpu, long Started);

    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);

    /// <summary>
    /// Tous les processus de Windows en un seul appel, avec la mémoire que montre le Gestionnaire des tâches (part privée de la
    /// mémoire vive) : ni le code partagé, ni ce qui a été envoyé sur le disque.
    /// </summary>
    public static List<ProcessInfo> Processes()
    {
        var list = new List<ProcessInfo>(300);
        for (int size = 1 << 20; size <= 1 << 25; size *= 2)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(5, buffer, size, out _); // SystemProcessInformation
                if (status == unchecked((int)0xC0000004)) continue; // tampon trop petit
                if (status != 0) return list;
                for (var p = buffer; ;)
                {
                    int length = (ushort)Marshal.ReadInt16(p, 56);
                    var text = Marshal.ReadIntPtr(p, 64);
                    list.Add(new ProcessInfo((int)Marshal.ReadInt64(p, 80), (int)Marshal.ReadInt64(p, 88),
                        text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, length / 2) ?? "",
                        Marshal.ReadInt64(p, 8), Marshal.ReadInt64(p, 200),
                        TimeSpan.FromTicks(Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48)), Marshal.ReadInt64(p, 32)));
                    int next = Marshal.ReadInt32(p);
                    if (next == 0) return list;
                    p += next;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return list;
    }

    /// <summary>Processus parent (0 si Windows ne le dit pas).</summary>
    public static int ParentPid(int pid)
    {
        var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return 0;
        int size = IntPtr.Size * 6; // PROCESS_BASIC_INFORMATION : le parent est le dernier champ
        var buffer = Marshal.AllocHGlobal(size);
        try { return NtQueryInformationProcess(process, 0, buffer, size, out _) == 0 ? (int)Marshal.ReadIntPtr(buffer, IntPtr.Size * 5) : 0; }
        finally { Marshal.FreeHGlobal(buffer); CloseHandle(process); }
    }

    /// <summary>Ligne de commande d'un processus ("" si illisible).</summary>
    public static string CommandLine(int pid)
    {
        var process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return "";
        try { return CommandLineOf(process); }
        finally { CloseHandle(process); }
    }

    static string CommandLineOf(IntPtr process)
    {
        const int commandLine = 60; // ProcessCommandLineInformation : UNICODE_STRING suivie du texte
        NtQueryInformationProcess(process, commandLine, IntPtr.Zero, 0, out var size);
        if (size <= 0 || size > 1 << 20) return "";
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(process, commandLine, buffer, size, out _) != 0) return "";
            int bytes = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, bytes / 2) ?? "";
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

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
