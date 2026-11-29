using System.IO;
using System.Net.Http;
using System.Reflection;

namespace Plume;

/// <summary>
/// Bloqueur de pubs et de traqueurs par domaine.
/// Chaque requête est comparée à une liste de domaines (et à leurs sous-domaines).
/// </summary>
public static class AdBlocker
{
    static volatile HashSet<string> _domains = new(StringComparer.OrdinalIgnoreCase);

    static string CacheFile => Path.Combine(Settings.Folder, "blocklist.txt");
    static string UserFile => Path.Combine(Settings.Folder, "blocklist-perso.txt");

    public static int Count => _domains.Count;

    public static void Init()
    {
        Rebuild();
        _ = UpdateIfNeededAsync();
    }

    /// <summary>Recharge toutes les listes (intégrée, téléchargée, perso, settings).</summary>
    public static void Rebuild()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Plume.blocklist-base.txt"))
            if (s != null)
                using (var r = new StreamReader(s))
                    Parse(r.ReadToEnd(), set);

        if (File.Exists(CacheFile)) Parse(File.ReadAllText(CacheFile), set);
        if (File.Exists(UserFile)) Parse(File.ReadAllText(UserFile), set);
        foreach (var d in App.Settings.ExtraBlockedDomains) set.Add(d.Trim());

        _domains = set; // remplacement atomique, sans verrou
    }

    /// <summary>Télécharge la liste complète si elle a plus de 7 jours.</summary>
    static async Task UpdateIfNeededAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(App.Settings.BlocklistUrl)) return;
            if (File.Exists(CacheFile) && File.GetLastWriteTimeUtc(CacheFile) > DateTime.UtcNow.AddDays(-7)) return;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var text = await http.GetStringAsync(App.Settings.BlocklistUrl);
            if (text.Length < 1000) return; // réponse suspecte, on garde l'ancienne liste

            Directory.CreateDirectory(Settings.Folder);
            await File.WriteAllTextAsync(CacheFile, text);
            Rebuild();
        }
        catch { /* hors ligne : on garde ce qu'on a */ }
    }

    /// <summary>Accepte le format "hosts" (127.0.0.1 domaine) ou un domaine par ligne.</summary>
    static void Parse(string text, HashSet<string> set)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var domain = parts[^1];
            if (domain is "localhost" or "0.0.0.0" or "127.0.0.1" || !domain.Contains('.')) continue;
            set.Add(domain);
        }
    }

    public static bool IsBlocked(string host)
    {
        var set = _domains;
        if (set.Count == 0 || string.IsNullOrEmpty(host)) return false;

        // exemple : a.b.ads.com -> a.b.ads.com, b.ads.com, ads.com
        var h = host.AsSpan();
        while (true)
        {
            if (set.Contains(h.ToString())) return true;
            int dot = h.IndexOf('.');
            if (dot < 0) return false;
            h = h[(dot + 1)..];
            if (h.IndexOf('.') < 0) return false; // on ne teste pas "com" seul
        }
    }

    public static bool IsWhitelisted(string? pageHost)
    {
        if (string.IsNullOrEmpty(pageHost)) return false;
        foreach (var w in App.Settings.AdBlockWhitelist)
            if (HostMatches(pageHost, w)) return true;
        return false;
    }

    /// <summary>
    /// Vrai si host est le domaine lui-même ou l'un de ses sous-domaines.
    /// "news.example.com" correspond à "example.com", mais pas "myexample.com".
    /// </summary>
    public static bool HostMatches(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
