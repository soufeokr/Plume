using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Plume;

/// <summary>Lecture simplifiée de JSON : un chemin de noms, une valeur par défaut si rien n'y est.</summary>
static class MusicJson
{
    public static bool TryGet(this JsonElement e, out JsonElement value, params string[] path)
    {
        var cur = e;
        foreach (var name in path)
        {
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(name, out var next))
            {
                value = default;
                return false;
            }
            cur = next;
        }
        value = cur;
        return cur.ValueKind != JsonValueKind.Null && cur.ValueKind != JsonValueKind.Undefined;
    }

    public static string S(this JsonElement e, params string[] path)
    {
        if (!e.TryGet(out var v, path)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    public static int I(this JsonElement e, params string[] path)
    {
        if (!e.TryGet(out var v, path)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var m)) return m;
        return 0;
    }

    public static double D(this JsonElement e, params string[] path)
    {
        if (!e.TryGet(out var v, path)) return 0;
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;
    }

    public static bool B(this JsonElement e, params string[] path) =>
        e.TryGet(out var v, path) && v.ValueKind == JsonValueKind.True;

    public static IEnumerable<JsonElement> Items(this JsonElement e, params string[] path)
    {
        if (e.TryGet(out var v, path) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray())
                yield return x;
    }
}

/// <summary>Requêtes web de Plume Music : un seul client partagé, pause automatique en cas de limite de débit.</summary>
static class MusicHttp
{
    static readonly HttpClient Client = Create();

    static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PlumeMusic/1.0");
        return client;
    }

    public static Task<JsonDocument> GetAsync(string url, string? bearer, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, url, bearer, null, ct);

    public static Task<JsonDocument> PostFormAsync(string url, Dictionary<string, string> form, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, url, null, () => new FormUrlEncodedContent(form), ct);

    public static Task<JsonDocument> SendJsonAsync(HttpMethod method, string url, string bearer, object? body, CancellationToken ct) =>
        SendAsync(method, url, bearer,
            body == null ? null : () => new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), ct);

    /// <summary>Renvoie le JSON de la réponse ({} si elle est vide). Réessaie après une limite de débit (429).</summary>
    static async Task<JsonDocument> SendAsync(HttpMethod method, string url, string? bearer,
                                              Func<HttpContent?>? body, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (body != null) request.Content = body();

            using var response = await Client.SendAsync(request, ct);

            if (response.StatusCode == (HttpStatusCode)429 && attempt < 3)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 + attempt * 2);
                if (wait > TimeSpan.FromSeconds(15)) wait = TimeSpan.FromSeconds(15);
                await Task.Delay(wait, ct);
                continue;
            }

            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new MusicAuthException("Connexion expirée : reconnecte-toi.");
            if (!response.IsSuccessStatusCode)
                throw new MusicApiException((int)response.StatusCode, Snippet(text));

            return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        }
    }

    static string Snippet(string text)
    {
        text = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}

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
