using System.Security.Cryptography;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Plume;


/// <summary>Chiffre un texte avec le compte Windows de l'utilisateur (DPAPI) : les jetons ne sont jamais écrits en clair.</summary>
static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptProtectData(ref DataBlob dataIn, string? description, IntPtr entropy, IntPtr reserved,
                                        IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved,
                                          IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);

    const int UiForbidden = 0x1;

    public static byte[] Protect(byte[] data) => Run(data, true);
    public static byte[] Unprotect(byte[] data) => Run(data, false);

    static byte[] Run(byte[] data, bool protect)
    {
        var input = new DataBlob { cbData = data.Length, pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            DataBlob output;
            bool ok = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally { Marshal.FreeHGlobal(input.pbData); }
    }
}

/// <summary>
/// Clés d'application et jetons de connexion (Spotify, Google, Deezer), chiffrés avec DPAPI
/// dans %AppData%\Plume\music\auth.dat. Rien n'est écrit dans settings.json.
/// </summary>
static class MusicAuth
{
    static readonly object Lock = new();
    static Dictionary<string, string>? _data;

    static string FilePath => Path.Combine(Settings.Folder, "music", "auth.dat");

    static Dictionary<string, string> Data()
    {
        if (_data != null) return _data;
        try
        {
            if (File.Exists(FilePath))
                _data = JsonSerializer.Deserialize<Dictionary<string, string>>(Dpapi.Unprotect(File.ReadAllBytes(FilePath)));
        }
        catch { /* fichier d'un autre compte Windows ou abîmé : on repart de zéro */ }
        return _data ??= new();
    }

    public static string Get(string key)
    {
        lock (Lock) return Data().TryGetValue(key, out var v) ? v : "";
    }

    public static void Set(string key, string value)
    {
        lock (Lock)
        {
            Data()[key] = value;
            Save();
        }
    }

    /// <summary>Efface toutes les valeurs dont la clé commence par ce préfixe (ex. « spotify.access »).</summary>
    public static void Remove(string prefix, params string[] keep)
    {
        lock (Lock)
        {
            foreach (var key in Data().Keys.Where(k => k.StartsWith(prefix) && !keep.Contains(k)).ToList())
                Data().Remove(key);
            Save();
        }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(Settings.Folder, "music"));
            File.WriteAllBytes(FilePath, Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(Data())));
        }
        catch { }
    }
}
