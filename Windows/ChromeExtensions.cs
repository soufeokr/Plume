using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Plume;

/// <summary>Une extension Chrome / Opera installée dans Plume.</summary>
public sealed class ChromeExtension
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public string Folder { get; init; } = "";
    public string? IconPath { get; init; }
    public List<ContentScript> Scripts { get; init; } = new();
    /// <summary>Partie d'arrière-plan (service worker MV3, page ou scripts MV2).</summary>
    public BackgroundInfo? Background { get; init; }
    /// <summary>Fenêtre d'action (popup) et page d'options, relatives à la racine de l'extension.</summary>
    public string? Popup { get; init; }
    /// <summary>Panneau latéral : side_panel.default_path (Chrome) ou sidebar_action.default_panel (Opera).</summary>
    public string? SidePanel { get; init; }
    /// <summary>Sites qui peuvent parler à l'extension (externally_connectable.matches).</summary>
    public string[] ExternalMatches { get; init; } = Array.Empty<string>();
    public string? Options { get; init; }
    /// <summary>manifest.json tel quel (rendu par chrome.runtime.getManifest()).</summary>
    public string ManifestJson { get; init; } = "{}";
    /// <summary>Elle filtre le réseau par webRequest bloquant (relié au réseau du moteur, voir WebRequest.cs).</summary>
    public bool NeedsNetworkBlocking { get; init; }
    public bool HasBackground => Background != null;
    public bool HasPopup => Popup != null;
    public Dictionary<string, string> Messages { get; init; } = new();
    public bool Enabled => !App.Settings.DisabledExtensions.Contains(Id);

    /// <summary>Ce que Plume sait faire tourner de cette extension.</summary>
    public string Support => NeedsNetworkBlocking
        ? "Compatible : filtrage du réseau (webRequest), scripts de page, fenêtre, arrière-plan, stockage et messages."
        : Scripts.Count == 0 && !HasBackground && !HasPopup
            ? "Rien à faire tourner : cette extension ne contient ni script, ni fenêtre."
            : "Compatible : scripts de page, fenêtre, arrière-plan, stockage et messages.";
}

public sealed record BackgroundInfo(string? Page, string? ServiceWorker, bool Module, string[] Scripts);

/// <param name="World">« ISOLATED » (monde de l'extension), « MAIN » (la page) ou « USER_SCRIPT » (chrome.userScripts).</param>
/// <param name="Inline">userScripts : fichiers (« f:chemin ») et code (« c:texte ») dans l'ordre donné ; remplace Js.</param>
public sealed record ContentScript(string[] Matches, string[] Excludes, string[] Js, string[] Css, string RunAt, bool AllFrames, string World = "ISOLATED", string[]? Inline = null);

/// <summary>
/// Extensions Chrome (Chrome Web Store, Opera addons, fichier .crx / .zip, ou dossier non empaqueté).
///
/// Le moteur Chromium embarqué de Plume (CEF, rendu dans la fenêtre) ne fait pas tourner le système
/// d'extensions de Chrome. Plume fait donc lui-même tourner la partie la plus courante d'une extension :
/// ses scripts et styles de page (« content scripts »), injectés dans les pages qui correspondent à ses adresses,
/// avec les fonctions chrome.* les plus utilisées (stockage, traductions, adresses de ses fichiers).
/// Les fenêtres d'action (popup) et les parties d'arrière-plan (service workers) ne tournent pas encore.
/// </summary>
public static class ChromeExtensions
{
    /// <summary>Servi par Plume sous https://plume.local/ext/&lt;id&gt;/ (images et styles de l'extension).</summary>
    public static string Folder => Path.Combine(StartPage.Folder, "ext");
    public static List<ChromeExtension> Installed { get; } = new();
    static event Action? ChangedInner;

    /// <summary>Une extension a été installée, retirée, activée ou coupée.</summary>
    public static event Action? Changed { add => ChangedInner += value; remove => ChangedInner -= value; }

    static void RaiseChanged() { _cacheValid = false; _isoCache = null; ChangedInner?.Invoke(); }

    // Client dédié : IPv4 d'abord, puis IPv6 (sans « happy eyeballs », un IPv6 en panne fait attendre ~20 s par essai),
    // décompression automatique ; pas de délai global (on suit l'avancement nous-mêmes)
    static readonly HttpClient Http = new(NewHandler()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>Connexions directes (IPv4 d'abord), décompression automatique, sans cookies gérés par .NET.</summary>
    internal static System.Net.Http.SocketsHttpHandler NewHandler() => new()
    {
        UseCookies = false,
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        ConnectCallback = async (ctx, ct) =>
        {
            var addresses = await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            Exception? last = null;
            foreach (var ip in addresses.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 1 : 0))
            {
                var socket = new System.Net.Sockets.Socket(ip.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(6));
                    await socket.ConnectAsync(new System.Net.IPEndPoint(ip, ctx.DnsEndPoint.Port), cts.Token);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex) { socket.Dispose(); last = ex; }
            }
            throw last ?? new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound);
        },
    };

    static readonly HashSet<string> Installing = new();
    static readonly System.Collections.Concurrent.ConcurrentQueue<string> LogQueue = new();
    static readonly object LogLock = new();
    static int _logScheduled;
    static bool _logChecked;

    /// <summary>
    /// Journal des installations (Plume\ext-install.log). L'écriture se fait hors du fil appelant, par lots : ouvrir le
    /// fichier à chaque ligne prenait 1 à 2 ms sur le fil de l'interface, des centaines de fois par changement de page.
    /// </summary>
    public static void Log(string line)
    {
        LogQueue.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        if (Interlocked.Exchange(ref _logScheduled, 1) == 1) return;
        _ = Task.Delay(200).ContinueWith(_ => { Interlocked.Exchange(ref _logScheduled, 0); FlushLog(); }, TaskScheduler.Default);
    }

    /// <summary>Écrit tout de suite les lignes en attente (plantage, fermeture).</summary>
    public static void FlushLog()
    {
        try
        {
            lock (LogLock)
            {
                if (LogQueue.IsEmpty) return;
                var file = Path.Combine(Settings.Folder, "ext-install.log");
                // Anciennes versions : la trace pouvait contenir des mots de passe saisis → journaux effacés une fois
                if (!_logChecked)
                {
                    _logChecked = true;
                    foreach (var f in new[] { file, file + ".old" })
                        try { if (File.Exists(f) && File.ReadAllText(f).Contains("FORM_ENTRY", StringComparison.Ordinal)) File.Delete(f); } catch { }
                }
                // Trop gros : on garde l'ancien sous « .old » (le début de session reste lisible)
                // (banc de test : tout est gardé, la trace de plusieurs extensions dépasse vite 2 Mo)
                if (File.Exists(file) && new FileInfo(file).Length > (App.SelfTestMode ? 96 : 2) * 1024 * 1024) File.Move(file, file + ".old", true);
                var text = new StringBuilder();
                while (LogQueue.TryDequeue(out var l)) text.Append(l);
                File.AppendAllText(file, text.ToString());
            }
        }
        catch { }
    }

    /// <summary>Vérifie qu'un paquet .crx / .zip est complet (fin d'archive présente) avant de l'ouvrir.</summary>
    static void CheckPackage(byte[] bytes)
    {
        if (bytes.Length < 100) throw new InvalidOperationException("Le magasin n'a pas fourni l'extension (elle n'existe plus, ou n'est pas disponible).");
        byte[] zip;
        try { zip = GxMods.ZipPart(bytes); }
        catch { throw new InvalidOperationException("Le paquet de l'extension est illisible."); }
        if (zip.Length < 22 || zip[0] != 'P' || zip[1] != 'K') throw new InvalidOperationException("Le paquet de l'extension est illisible (ce n'est pas une archive).");
        int from = Math.Max(0, zip.Length - 66000);
        for (int i = zip.Length - 22; i >= from; i--)
            if (zip[i] == 'P' && zip[i + 1] == 'K' && zip[i + 2] == 5 && zip[i + 3] == 6) return;
        throw new InvalidOperationException("Le téléchargement de l'extension est incomplet. Réessaie.");
    }

    public static void Load()
    {
        _cacheValid = false; _isoCache = null;
        Installed.Clear();
        if (!Directory.Exists(Folder)) return;
        foreach (var dir in Directory.EnumerateDirectories(Folder))
        {
            try { if (Read(dir, Path.GetFileName(dir)) is { } ext) Installed.Add(ext); }
            catch { }
        }
        Installed.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Lit le manifest.json d'une extension (null si ce n'en est pas une, ou si c'est un GX Mod).</summary>
    static ChromeExtension? Read(string dir, string id)
    {
        var path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var m = doc.RootElement;
        if (m.TryGetProperty("mod", out _)) return null; // GX Mod : géré par GxMods

        var messages = LoadMessages(dir, m);
        string Str(string key) => m.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? Localize(v.GetString()!, messages) : "";

        var scripts = new List<ContentScript>();
        if (m.TryGetProperty("content_scripts", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var s in cs.EnumerateArray())
            {
                string[] Arr(string key) => s.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                    ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();
                // « ISOLATED » (par défaut) : monde à part, avec chrome.* ; « MAIN » : dans la page, sans API (comme Chrome)
                scripts.Add(new ContentScript(Arr("matches"), Arr("exclude_matches"), Arr("js"), Arr("css"),
                    s.TryGetProperty("run_at", out var r) ? r.GetString() ?? "document_idle" : "document_idle",
                    s.TryGetProperty("all_frames", out var f) && f.ValueKind == JsonValueKind.True,
                    s.TryGetProperty("world", out var w) && w.ValueKind == JsonValueKind.String && w.GetString() == "MAIN" ? "MAIN" : "ISOLATED"));
            }

        string? icon = null;
        if (m.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Object)
        {
            var best = icons.EnumerateObject().OrderByDescending(p => int.TryParse(p.Name, out var n) ? n : 0).FirstOrDefault();
            if (best.Value.ValueKind == JsonValueKind.String) icon = Path.Combine(dir, best.Value.GetString()!.TrimStart('/'));
        }

        BackgroundInfo? background = null;
        if (m.TryGetProperty("background", out var bgEl) && bgEl.ValueKind == JsonValueKind.Object)
        {
            string? Get(string k) => bgEl.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var bgScripts = bgEl.TryGetProperty("scripts", out var sc) && sc.ValueKind == JsonValueKind.Array
                ? sc.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray() : Array.Empty<string>();
            if (Get("page") != null || Get("service_worker") != null || bgScripts.Length > 0)
                background = new BackgroundInfo(Get("page"), Get("service_worker"), Get("type") == "module", bgScripts);
        }
        string? popup = null;
        foreach (var key in new[] { "action", "browser_action", "page_action" })
            if (popup == null && m.TryGetProperty(key, out var act) && act.ValueKind == JsonValueKind.Object &&
                act.TryGetProperty("default_popup", out var dp) && dp.GetString() is { Length: > 0 } pp) popup = pp;
        string? sidePanel = m.TryGetProperty("side_panel", out var spn) && spn.ValueKind == JsonValueKind.Object && spn.TryGetProperty("default_path", out var spp) ? spp.GetString()
                          : m.TryGetProperty("sidebar_action", out var sba) && sba.ValueKind == JsonValueKind.Object && sba.TryGetProperty("default_panel", out var sbp) ? sbp.GetString() : null;
        string? options = m.TryGetProperty("options_ui", out var ou) && ou.ValueKind == JsonValueKind.Object && ou.TryGetProperty("page", out var op) ? op.GetString()
                        : m.TryGetProperty("options_page", out var opg) ? opg.GetString() : null;
        var perms = new List<string>();
        foreach (var key in new[] { "permissions", "optional_permissions" })
            if (m.TryGetProperty(key, out var pa) && pa.ValueKind == JsonValueKind.Array) perms.AddRange(pa.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : ""));

        return new ChromeExtension
        {
            Background = background,
            Popup = popup,
            SidePanel = sidePanel,
            ExternalMatches = m.TryGetProperty("externally_connectable", out var ec) && ec.ValueKind == JsonValueKind.Object &&
                              ec.TryGetProperty("matches", out var ecm) && ecm.ValueKind == JsonValueKind.Array
                ? ecm.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>(),
            Options = options,
            ManifestJson = m.GetRawText(),
            NeedsNetworkBlocking = perms.Contains("webRequestBlocking"),
            Id = id,
            Name = Str("name") is { Length: > 0 } n ? n : id,
            Version = Str("version"),
            Description = Str("description"),
            Folder = dir,
            IconPath = icon != null && File.Exists(icon) ? icon : null,
            Scripts = scripts,
            Messages = messages,
        };
    }

    /// <summary>Traductions de l'extension (_locales) : français si elle l'a, sinon sa langue par défaut, sinon anglais.</summary>
    static Dictionary<string, string> LoadMessages(string dir, JsonElement manifest)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var locales = new List<string> { "fr", "fr_FR" };
        if (manifest.TryGetProperty("default_locale", out var dl) && dl.GetString() is { } d) locales.Add(d);
        locales.Add("en");
        foreach (var loc in locales)
        {
            var file = Path.Combine(dir, "_locales", loc, "messages.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Value.TryGetProperty("message", out var msg) && !result.ContainsKey(p.Name)) result[p.Name] = msg.GetString() ?? "";
            }
            catch { }
        }
        return result;
    }

    static string Localize(string text, Dictionary<string, string> messages) =>
        Regex.Replace(text, @"__MSG_(\w+)__", m => messages.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

    /// <summary>
    /// Installe une extension depuis un fichier .crx / .zip ou un dossier. Un GX Mod est confié à GxMods.
    /// Renvoie le nom installé.
    /// </summary>
    public static string Install(string path, string? id = null)
    {
        var temp = Path.Combine(Path.GetTempPath(), "plume-ext-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (Directory.Exists(path)) CopyDir(path, temp);
            else
            {
                var bytes = File.ReadAllBytes(path);
                Log($"Install: {Path.GetFileName(path)} {bytes.Length} o");
                CheckPackage(bytes);
                using var zip = new ZipArchive(new MemoryStream(GxMods.ZipPart(bytes)), ZipArchiveMode.Read);
                zip.ExtractToDirectory(temp);
            }
            var root = temp;
            if (!File.Exists(Path.Combine(root, "manifest.json")))
                root = Directory.EnumerateFiles(temp, "manifest.json", SearchOption.AllDirectories)
                    .Select(f => Path.GetDirectoryName(f)!).OrderBy(d => d.Length).FirstOrDefault() ?? root;
            var manifest = Path.Combine(root, "manifest.json");
            if (!File.Exists(manifest)) throw new InvalidOperationException("Ce fichier ne contient pas d'extension (manifest.json introuvable).");

            // Un GX Mod (manifest avec « mod ») : installé comme tel
            if (File.ReadAllText(manifest).Contains("\"mod\"") && GxModsProbe(root)) return GxMods.Install(root).Name;

            var probe = Read(root, "probe") ?? throw new InvalidOperationException("Extension illisible.");
            id ??= Slug(probe.Name) + "-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(probe.Name)))[..6].ToLowerInvariant();
            Directory.CreateDirectory(Folder);
            var dest = Path.Combine(Folder, id);
            if (Directory.Exists(dest))
            {
                // Mise à jour : un fichier encore ouvert (icône affichée…) ne doit pas faire disparaître l'extension
                try { Directory.Delete(dest, true); }
                catch (Exception ex) { Log($"Ancienne version de {id} pas entièrement effacée ({ex.Message}) : remplacement fichier par fichier"); }
            }
            CopyDir(root, dest, tolerant: true);
            // La liste des extensions est lue par l'interface : on la met à jour sur son fil
            Engine.OnUiSync(() =>
            {
                App.Settings.DisabledExtensions.Remove(id);
                App.Settings.Save();
                Load();
                RaiseChanged();
            });
            return probe.Name;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    static bool GxModsProbe(string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("mod", out _);
        }
        catch { return false; }
    }

    /// <summary>
    /// Adresse d'une page du Chrome Web Store ou d'Opera addons → adresse de téléchargement du paquet .crx
    /// (et identifiant de l'extension). Null si l'adresse n'est pas une page d'extension.
    /// </summary>
    public static (string Download, string Id)? StoreDownload(string url)
    {
        url = url.Trim();
        var web = Regex.Match(url, @"chrome(?:webstore)?\.google\.com/(?:webstore/)?detail/(?:[^/?#]+/)?([a-p]{32})", RegexOptions.IgnoreCase);
        if (web.Success)
        {
            var id = web.Groups[1].Value.ToLowerInvariant();
            return ($"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={CefSharp.Cef.ChromiumVersion}&acceptformat=crx2,crx3&x=id%3D{id}%26installsource%3Dondemand%26uc", id);
        }
        if (Regex.IsMatch(url, @"^[a-p]{32}$")) return StoreDownload("https://chromewebstore.google.com/detail/" + url);
        var opera = Regex.Match(url, @"addons\.opera\.com/(?:[a-z-]+/)?extensions/details/([^/?#]+)", RegexOptions.IgnoreCase);
        if (opera.Success)
        {
            var slug = opera.Groups[1].Value.ToLowerInvariant();
            return ($"https://addons.opera.com/extensions/download/{slug}/", ChromeStyleId("opera:" + slug));
        }
        return null;
    }

    /// <summary>Télécharge puis installe une extension du Chrome Web Store ou d'Opera addons.</summary>
    public static async Task<string> InstallFromStoreAsync(string url, IProgress<string>? progress = null)
    {
        var target = StoreDownload(url) ?? throw new InvalidOperationException("Ce n'est pas l'adresse d'une extension du Chrome Web Store ni d'Opera addons.");
        lock (Installing)
            if (!Installing.Add(target.Id)) throw new InvalidOperationException("Cette extension est déjà en cours d'installation.");
        var file = Path.Combine(Path.GetTempPath(), "plume-" + target.Id + "-" + Guid.NewGuid().ToString("N")[..6] + ".crx");
        try
        {
            Log($"Magasin: {target.Id} ← {url}");
            progress?.Report("Téléchargement…");
            byte[]? bytes = null;
            Exception? last = null;
            for (int attempt = 1; attempt <= 3 && bytes == null; attempt++)
            {
                try { bytes = await DownloadAsync(target.Download, progress); }
                catch (Exception ex) when (attempt < 3) { last = ex; Log($"Essai {attempt} raté : {ex.Message}"); await Task.Delay(1500); }
            }
            if (bytes == null) throw last ?? new InvalidOperationException("Téléchargement impossible.");
            CheckPackage(bytes);
            await File.WriteAllBytesAsync(file, bytes);
            progress?.Report("Installation…");
            var name = await Task.Run(() => Install(file, target.Id));
            Log($"Installée : {name}");
            return name;
        }
        catch (Exception ex) { Log("Échec : " + ex); throw; }
        finally
        {
            try { File.Delete(file); } catch { }
            lock (Installing) Installing.Remove(target.Id);
        }
    }

    /// <summary>Télécharge en entier (taille vérifiée), en signalant l'avancement ; abandonne si rien n'arrive pendant 45 s.</summary>
    static async Task<byte[]> DownloadAsync(string address, IProgress<string>? progress)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{CefSharp.Cef.ChromiumVersion} Safari/537.36");
        using var headers = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        Log($"Réponse {(int)response.StatusCode} de {response.RequestMessage?.RequestUri?.Host} — {total?.ToString() ?? "taille inconnue"} o");
        await using var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new MemoryStream(total is > 0 and < 200_000_000 ? (int)total : 1 << 20);
        var chunk = new byte[81920];
        var lastReport = DateTime.UtcNow;
        while (true)
        {
            using var idle = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            int n;
            try { n = await stream.ReadAsync(chunk, idle.Token); }
            catch (OperationCanceledException) { throw new TimeoutException("Le téléchargement est bloqué (plus rien n'arrive)."); }
            if (n == 0) break;
            buffer.Write(chunk, 0, n);
            if (buffer.Length > 300_000_000) throw new InvalidOperationException("Paquet trop gros.");
            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 250)
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(total is > 0 ? $"Téléchargement… {buffer.Length * 100 / total.Value} %" : $"Téléchargement… {Ui.Size(buffer.Length)}");
            }
        }
        Log($"Reçu {buffer.Length} o");
        if (total is > 0 && buffer.Length != total) throw new InvalidOperationException($"Téléchargement incomplet ({buffer.Length} sur {total} octets).");
        return buffer.ToArray();
    }

    public static void Remove(ChromeExtension ext)
    {
        try { Directory.Delete(ext.Folder, true); } catch { }
        lock (DynamicLock) Dynamic.Remove(ext.Id);
        try { File.Delete(DynamicFile(ext.Id)); } catch { }
        lock (DynamicLock) UserDynamic.Remove(ext.Id);
        try { File.Delete(UserScriptFile(ext.Id)); } catch { }
        ExtensionHost.OnUninstalled(ext.Id);
        App.Settings.DisabledExtensions.Remove(ext.Id);
        App.Settings.Save();
        Load();
        RaiseChanged();
    }

    public static void SetEnabled(ChromeExtension ext, bool on)
    {
        App.Settings.DisabledExtensions.Remove(ext.Id);
        if (!on) App.Settings.DisabledExtensions.Add(ext.Id);
        App.Settings.Save();
        RaiseChanged();
    }

    /// <summary>
    /// Scripts du monde de la page, installés au début de chaque page (dans cet ordre) : le pont externally_connectable
    /// des sites autorisés, l'API des pages d'extension ouvertes dans un onglet, puis les scripts « MAIN » de chaque
    /// extension. Chacun est enregistré à part et porte sa propre garde : une extension dont un fichier ne se lit pas
    /// (erreur de syntaxe…) ne prive plus les autres, ni le pont, de leurs scripts. Liste vide sans extension active.
    /// </summary>
    public static IReadOnlyList<string> Scripts() => Parts().Select(p => p.Code).ToList();

    /// <summary>Un script du monde de la page : son code, et quand il sert (pour le rattrapage, voir FallbackScripts).</summary>
    sealed record PagePart(string Code, string Kind, bool AllFrames, string Guard);

    static IReadOnlyList<PagePart> Parts()
    {
        var cache = _cache;
        if (_cacheValid && cache != null) return cache;
        cache = BuildScripts();
        _cache = cache;
        _cacheValid = true;
        return cache;
    }

    static volatile IReadOnlyList<PagePart>? _cache;
    static volatile bool _cacheValid;

    /// <summary>
    /// Filet de sécurité (contexte JavaScript créé, voir BrowserTab) : les scripts du monde de la page utiles à ce cadre,
    /// à relancer s'ils n'ont pas tourné. Chacun a sa garde : rien ne tourne deux fois.
    /// </summary>
    public static List<(string Guard, string Code)> FallbackScripts(string url, bool mainFrame)
    {
        var result = new List<(string Guard, string Code)>();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return result;
        bool plume = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase);
        foreach (var p in Parts())
        {
            if (p.Kind == "pages") { if (plume && mainFrame && url.Contains("/ext/", StringComparison.OrdinalIgnoreCase)) result.Add((p.Guard, p.Code)); }
            else if (plume) continue;
            else if (p.Kind == "external") { if (Installed.Any(e => e.Enabled && e.ExternalMatches.Select(PatternToRegex).Any(r => r != null && Regex.IsMatch(url, r)))) result.Add((p.Guard, p.Code)); }
            else if (mainFrame || p.AllFrames) result.Add((p.Guard, p.Code));
        }
        return result;
    }

    static IReadOnlyList<PagePart> BuildScripts()
    {
        var list = new List<PagePart>();
        var enabled = Installed.Where(e => e.Enabled).ToList();
        if (enabled.Count == 0) return list;
        if (BuildExternal(enabled) is { } external) list.Add(new PagePart(external, "external", true, "__plumeExtX"));
        // Pages de Plume : rien, sauf les pages d'une extension (options, onboarding…) ouvertes dans un onglet, qui reçoivent son chrome.*
        var pages = new StringBuilder();
        pages.Append("(function(){if(location.host!==").Append(Json(BrowserTab.StartHost)).Append("||window.__plumeExtP)return;");
        pages.Append("var href=location.href,pages=[");
        pages.Append(string.Join(',', enabled.Select(e => "[" + Json(e.Id) + "," + Json(BaseUrl(e)) + "]")));
        pages.Append("],hit=null;for(var i=0;i<pages.length;i++)if(href.indexOf(pages[i][1])===0)hit=pages[i];if(!hit)return;");
        pages.Append("try{Object.defineProperty(window,'__plumeExtP',{value:1});}catch(e){}window.__plumeExt=1;");
        pages.Append(ExtensionApi.For());
        pages.Append("var info={");
        pages.Append(string.Join(',', enabled.Select(e => Json(e.Id) + ":[" + JsonSerializer.Serialize(e.Messages) + "," + e.ManifestJson + "]")));
        pages.Append("};var c=__plx.api(hit[0],'page',hit[1],info[hit[0]][0],info[hit[0]][1]);");
        pages.Append("try{Object.defineProperty(window,'chrome',{value:c,configurable:true,writable:true});}catch(e){window.chrome=c;}window.browser=c;})();");
        list.Add(new PagePart(pages.ToString(), "pages", false, "__plumeExtP"));
        // Dans la page elle-même : seulement les scripts « MAIN », sans API ni pont (la page ne voit jamais chrome.* des extensions)
        foreach (var ext in enabled.Where(e => AllScripts(e).Any(s => s.World == "MAIN")))
        {
            try
            {
                var sb = new StringBuilder();
                var guardName = "__plumeM_" + Regex.Replace(ext.Id, "[^A-Za-z0-9_]", "_");
                var guard = Json(guardName);
                sb.Append("(function(){if(location.protocol===").Append(Json(ExtensionWar.Scheme + ":")).Append("||location.host===").Append(Json(BrowserTab.StartHost)).Append("||window[").Append(guard).Append("])return;");
                sb.Append("try{Object.defineProperty(window,").Append(guard).Append(",{value:1});}catch(e){}window.__plumeExt=1;var top=window===window.top,href=location.href;");
                sb.Append(Runtime);
                AppendExtension(sb, ext, mainWorld: true);
                sb.Append("})();");
                list.Add(new PagePart(sb.ToString(), "main", AllScripts(ext).Any(s => s.World == "MAIN" && s.AllFrames), guardName));
            }
            catch (Exception ex) { Log($"Scripts MAIN de {ext.Id} illisibles : {ex.Message}"); }
        }
        return list;
    }

    // ───────── Monde isolé des scripts de contenu (comme Chrome) ─────────

    /// <summary>Nom du monde isolé d'une extension dans les pages.</summary>
    public static string WorldName(ChromeExtension ext) => "plume_" + Regex.Replace(ext.Id, "[^A-Za-z0-9_-]", "_");

    /// <summary>Nom (secret pour la session) de la liaison du moteur par laquelle ce monde parle à Plume.</summary>
    public static string BindingName(ChromeExtension ext) =>
        "__plxb_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(ExtensionHost.Token + "|" + ext.Id)))[..16].ToLowerInvariant();

    /// <summary>Installe l'API chrome.* de l'extension dans son monde isolé (une seule fois par monde).</summary>
    public static string IsolatedBootstrap(ChromeExtension ext) => IsolatedTrustedTypes +
        "var __plxIsoPost=globalThis[" + Json(BindingName(ext)) + "];if(!globalThis.__plxC&&typeof __plxIsoPost==='function'){" + ExtensionApi.For() +
        "globalThis.__plxC=__plx.api(" + Json(ext.Id) + ",'content'," + Json(ExtensionWar.SiteUrl(ext)) + "," + JsonSerializer.Serialize(ext.Messages) + "," + ext.ManifestJson + ");" +
        // Scripts utilisateur (chrome.userScripts) : leurs messages arrivent à runtime.onUserScriptMessage / onUserScriptConnect
        "globalThis.__plxU=__plx.api(" + Json(ext.Id) + ",'userscript'," + Json(ExtensionWar.SiteUrl(ext)) + "," + JsonSerializer.Serialize(ext.Messages) + "," + ext.ManifestJson + ");" +
        "try{Object.defineProperty(globalThis,'chrome',{value:globalThis.__plxC,configurable:true,writable:true});}catch(e){globalThis.chrome=globalThis.__plxC;}globalThis.browser=globalThis.__plxC;}";

    /// <summary>
    /// Trusted Types : dans Chrome, le monde isolé d'une extension a sa propre CSP et n'est pas soumis à
    /// « require-trusted-types-for 'script' » de la page (YouTube…). Sous CEF, un monde créé par DevTools partage la CSP
    /// de la page (aucune CSP de monde possible par le protocole) : innerHTML, script.src… y lèveraient une exception
    /// (SponsorBlock, Return YouTube Dislike). Plume crée donc, dans ce seul monde, la règle « default » qui laisse passer
    /// les valeurs telles quelles : chaque monde a sa propre fabrique trustedTypes, la page et ses règles ne changent pas.
    /// Si l'extension crée elle-même sa règle « default », elle reçoit celle-ci, qui applique alors ses fonctions.
    /// </summary>
    const string IsolatedTrustedTypes =
        "(function(){var T=globalThis.trustedTypes;if(globalThis.__plxTT||!T||typeof T.createPolicy!=='function')return;" +
        "try{Object.defineProperty(globalThis,'__plxTT',{value:1});}catch(e){return;}" +
        "var own=null,f=function(k){return function(s){var r=own&&typeof own[k]==='function'?own[k].apply(own,arguments):s;return r;};},def;" +
        "try{def=T.createPolicy('default',{createHTML:f('createHTML'),createScript:f('createScript'),createScriptURL:f('createScriptURL')});}catch(e){return;}" +
        "var cp=T.createPolicy;try{Object.defineProperty(T,'createPolicy',{configurable:true,writable:true,value:function(n,r){" +
        "if(n==='default'){if(own)throw new TypeError(\"Failed to execute 'createPolicy' on 'TrustedTypePolicyFactory': Policy with name \\\"default\\\" already exists.\");own=r||{};return def;}" +
        "return cp.apply(T,arguments);}});}catch(e){}})();";

    /// <summary>Liaisons à créer dans chaque onglet (une par extension active) : nom de la liaison, nom du monde.</summary>
    public static List<(string Binding, string World)> Bindings() =>
        Installed.Where(e => e.Enabled).Select(e => (BindingName(e), WorldName(e))).ToList();

    /// <summary>Scripts de contenu de chaque extension, à lancer dans son monde isolé : monde, source.</summary>
    static List<(string World, string Source)>? _isoCache;

    public static List<(string World, string Source)> IsolatedScripts() => _isoCache ??= BuildIsolatedScripts();

    static List<(string World, string Source)> BuildIsolatedScripts()
    {
        var list = new List<(string, string)>();
        foreach (var ext in Installed.Where(e => e.Enabled && AllScripts(e).Any(s => s.World != "MAIN")))
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("(function(){if(globalThis.__plumeIsoRan)return;globalThis.__plumeIsoRan=1;var top=window===window.top,href=location.href;");
                sb.Append("if(location.protocol===").Append(Json(ExtensionWar.Scheme + ":")).Append("||location.host===").Append(Json(BrowserTab.StartHost)).Append(")return;");
                sb.Append(Runtime);
                sb.Append(IsolatedBootstrap(ext));
                AppendExtension(sb, ext, mainWorld: false);
                sb.Append("})();");
                list.Add((WorldName(ext), sb.ToString()));
            }
            catch (Exception ex) { Log($"Scripts de {ext.Id} illisibles : {ex.Message}"); }
        }
        return list;
    }

    /// <summary>Identifiant au format de Chrome (32 lettres a→p), dérivé d'un texte : certaines extensions le vérifient.</summary>
    public static string ChromeStyleId(string seed)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var sb = new StringBuilder(32);
        for (int i = 0; i < 16; i++) { sb.Append((char)('a' + (hash[i] >> 4))); sb.Append((char)('a' + (hash[i] & 15))); }
        return sb.ToString();
    }

    /// <summary>
    /// externally_connectable : les sites listés par une extension (ex. account.proton.me pour Proton Pass) reçoivent
    /// chrome.runtime.sendMessage(idExtension, …), comme dans Chrome. Plume vérifie l'adresse réelle du cadre qui parle.
    /// </summary>
    static string? BuildExternal(List<ChromeExtension> enabled)
    {
        var list = enabled.Where(e => e.ExternalMatches.Length > 0)
            .Select(e => "[" + Json(e.Id) + ",[" + string.Join(',', e.ExternalMatches.Select(PatternToRegex).Where(r => r != null).Select(r => Json(r!))) + "]]").ToList();
        if (list.Count == 0) return null;
        return ExternalShim.Replace("__LIST__", string.Join(',', list)).Replace("__DNAME__", Json("__pxd_" + ExtensionHost.DispatchName));
    }

    /// <summary>
    /// chrome.runtime des sites autorisés (voir BuildExternal) : sendMessage et connect vers une extension, comme dans Chrome
    /// (runtime.onMessageExternal / onConnectExternal côté extension). Proton (compte → Pass) appelle sendMessage(id, msg, rappel)
    /// pour chaque identifiant connu de Pass et, faute de chrome.runtime.sendMessage, se rabat sur window.postMessage que
    /// personne n'écoute : 15 s d'attente puis « Une erreur s'est produite ».
    /// D'où : pont de CefSharp lu à chaque appel (il peut manquer au tout début de la page), installation forcée même si
    /// le moteur a déjà un chrome.runtime (le sien ne connaît pas les extensions de Plume), dans l'objet chrome existant
    /// (Proton garde une référence à window.chrome dès le chargement), puis vérifiée.
    /// Erreurs comme Chrome : identifiant inconnu → « Could not establish connection… » ; personne ne répond → rappel sans
    /// valeur avec lastError « The message port closed… », promesse résolue sans valeur ; lastError effacé après le rappel.
    /// </summary>
    const string ExternalShim = """
(function(){try{
var D=Object.defineProperty,href=location.href,X=[__LIST__];
var hit=X.filter(function(x){return x[1].some(function(r){try{return new RegExp(r).test(href);}catch(e){return false;}});});if(!hit.length)return;
if(window.__plumeExtX)return;try{D(window,'__plumeExtX',{value:1});}catch(e){}window.__plumeExt=1;
var NOCONN='Could not establish connection. Receiving end does not exist.',CLOSED='The message port closed before a response was received.';
var pend={},ports={},seq=Math.floor(Math.random()*1e9);
function bridge(){var CS=window.CefSharp||window.cefSharp,p=CS&&(CS.PostMessage||CS.postMessage);return typeof p==='function'?p.bind(CS):null;}
function send(o){var post=bridge();if(!post)return false;var m={p:'plxext'};for(var k in o)if(k!=='p')m[k]=o[k];try{post(JSON.stringify(m));return true;}catch(e){return false;}}
function known(id){return typeof id==='string'&&hit.some(function(x){return x[0]===id;});}
var rt={id:undefined,lastError:undefined};
function withError(msg,f){rt.lastError={message:msg};try{f();}finally{rt.lastError=undefined;}}
function evt(){var l=[];return{addListener:function(f){if(typeof f==='function'&&l.indexOf(f)<0)l.push(f);},removeListener:function(f){var i=l.indexOf(f);if(i>=0)l.splice(i,1);},
 hasListener:function(f){return l.indexOf(f)>=0;},hasListeners:function(){return l.length>0;},_fire:function(a){l.slice().forEach(function(f){try{f.apply(null,a);}catch(e){console.error(e);}});}};}
try{D(window,__DNAME__,{value:function(s){var o=typeof s==='string'?JSON.parse(s):s;if(!o)return;
 if(o.k==='res'){var p=pend[o.cb];if(!p)return;delete pend[o.cb];if(o.noResponse){if(p[2])p[1](new Error(CLOSED));else p[0](undefined);}else if(o.error)p[1](new Error(o.error));else p[0](o.value);return;}
 var pt=ports[o.port];if(!pt)return;
 if(o.k==='port.msg'){pt.onMessage._fire([o.msg,pt]);return;}
 if(o.k==='port.close'){delete ports[o.port];pt._open=false;if(o.error)withError(o.error,function(){pt.onDisconnect._fire([pt]);});else pt.onDisconnect._fire([pt]);}
}});}catch(e){}
var dq=[];function diag(t){dq.push(String(t).slice(0,300));(function f(n){if(!bridge()){if(n<40)setTimeout(function(){f(n+1);},250);return;}while(dq.length)if(!send({diag:dq.shift()}))return;})(0);}
function args(a,name){a=[].slice.call(a);var cb=typeof a[a.length-1]==='function'?a.pop():null;
 if(typeof a[0]!=='string')throw new TypeError('Error in invocation of runtime.'+name+'(): chrome.runtime.'+name+'() called from a webpage must specify an Extension ID (string) for its first argument.');
 return{id:a[0],v:a[1],cb:cb};}
rt.sendMessage=function(){
 var a=args(arguments,'sendMessage'),id=a.id,msg=a.v,cb=a.cb,ok=known(id);
 diag('appel sendMessage id='+id+' type='+(msg&&msg.type)+' connu='+ok+' pont='+!!bridge());
 var pr=new Promise(function(res,rej){
  if(!ok){rej(new Error(NOCONN));return;}
  var c=++seq;pend[c]=[res,rej,!!cb];
  if(!send({ext:id,k:'msg',msg:msg===undefined?null:msg,cb:c})){delete pend[c];rej(new Error(NOCONN));}
 });
 if(!cb)return pr;
 pr.then(function(v){cb(v);},function(e){withError(String(e&&e.message||e),function(){cb();});});
};
rt.connect=function(){
 var a=args(arguments,'connect'),id=a.id,info=a.v&&typeof a.v==='object'?a.v:{},pid='w'+(++seq).toString(36)+Math.random().toString(36).slice(2,8);
 var port={name:String(info.name||''),sender:undefined,_open:true,onMessage:evt(),onDisconnect:evt(),
  postMessage:function(m){if(!port._open)throw new Error('Attempting to use a disconnected port object');send({ext:id,k:'post',port:pid,msg:m===undefined?null:m});},
  disconnect:function(){if(!port._open)return;port._open=false;delete ports[pid];send({ext:id,k:'close',port:pid});}};
 ports[pid]=port;
 diag('appel connect id='+id+' connu='+known(id));
 if(!known(id)||!send({ext:id,k:'connect',port:pid,name:port.name}))setTimeout(function(){if(!ports[pid])return;delete ports[pid];port._open=false;withError(NOCONN,function(){port.onDisconnect._fire([port]);});},0);
 return port;
};
addEventListener('pagehide',function(){Object.keys(ports).forEach(function(k){var pt=ports[k];if(pt&&pt._open)pt.disconnect();});});
function setChrome(v){try{D(window,'chrome',{value:v,configurable:true,writable:true,enumerable:true});}catch(e){try{window.chrome=v;}catch(e2){}}}
var ch=window.chrome;
if(!ch||(typeof ch!=='object'&&typeof ch!=='function')){ch={};setChrome(ch);}
try{D(ch,'runtime',{value:rt,configurable:true,writable:true,enumerable:true});}catch(e){try{ch.runtime=rt;}catch(e2){}}
if(!window.chrome||!window.chrome.runtime||window.chrome.runtime.sendMessage!==rt.sendMessage){
 var c2={};try{for(var k in ch)if(k!=='runtime')c2[k]=ch[k];}catch(e){}c2.runtime=rt;setChrome(c2);
}
var okk=!!(window.chrome&&window.chrome.runtime&&window.chrome.runtime.sendMessage===rt.sendMessage);
if(!okk)console.warn('[Plume] chrome.runtime.sendMessage non installé pour '+location.host);
if(typeof window.browser==='object'&&window.browser&&window.browser!==window.chrome){try{D(window,'browser',{value:undefined,configurable:true,writable:true});}catch(e){}}
diag('installé sur '+href.split('?')[0]+' ok='+okk+' cadre='+(window===window.top?'principal':'iframe')+' tardif='+(document.readyState!=='loading'||!!window.__plumeLate));
}catch(e){try{console.warn('[Plume] externally_connectable',e);}catch(e2){}}})();
""";

    public static string BaseUrl(ChromeExtension ext) => $"https://{BrowserTab.StartHost}/ext/{Uri.EscapeDataString(Path.GetFileName(ext.Folder))}/";

    /// <summary>La page (adresse) fait partie de celles où l'extension injecte ses scripts.</summary>
    public static bool MatchesContent(ChromeExtension ext, string url)
    {
        foreach (var s in AllScripts(ext))
        {
            if (s.Excludes.Select(PatternToRegex).Any(r => r != null && Regex.IsMatch(url, r))) continue;
            if (s.Matches.Select(PatternToRegex).Any(r => r != null && Regex.IsMatch(url, r))) return true;
        }
        return false;
    }

    static void AppendExtension(StringBuilder sb, ChromeExtension ext, bool mainWorld)
    {
        {
            sb.Append(mainWorld ? "(function(){var c=undefined;" : "(function(){var c=globalThis.__plxC;");
            foreach (var s in AllScripts(ext).Where(x => (x.World == "MAIN") == mainWorld))
            {
                var match = s.Matches.Select(PatternToRegex).Where(r => r != null).ToArray();
                if (match.Length == 0) continue;
                var exclude = s.Excludes.Select(PatternToRegex).Where(r => r != null).ToArray();
                sb.Append("if((top||").Append(s.AllFrames ? "true" : "false").Append(")&&__plumeMatch(href,[")
                  .Append(string.Join(',', match.Select(Json))).Append("],[").Append(string.Join(',', exclude.Select(Json))).Append("])){");
                foreach (var css in s.Css)
                    if (ReadFile(ext.Folder, css) is { } text) sb.Append("__plumeCss(").Append(Json(text)).Append(");");
                if (s.Inline != null)
                {
                    // chrome.userScripts : fichiers et code dans l'ordre ; monde USER_SCRIPT = monde isolé avec l'API des scripts utilisateur
                    sb.Append("__plumeRun(").Append(Json(s.RunAt)).Append(",function(){");
                    foreach (var part in s.Inline)
                    {
                        var code = part.StartsWith("f:") ? ReadFile(ext.Folder, part[2..]) : part.StartsWith("c:") ? part[2..] : null;
                        if (code == null) continue;
                        sb.Append(mainWorld ? "try{(function(){\n" : "try{(function(chrome,browser){\n").Append(code)
                          .Append(mainWorld ? "\n}).call(window);}catch(e){console.warn('[Plume] script utilisateur :',e);}" : "\n}).call(window,globalThis.__plxU||c,globalThis.__plxU||c);}catch(e){console.warn('[Plume] script utilisateur :',e);}");
                    }
                    sb.Append("});");
                }
                else if (s.Js.Length > 0)
                {
                    sb.Append("__plumeRun(").Append(Json(s.RunAt)).Append(",function(){");
                    foreach (var js in s.Js)
                        if (ReadFile(ext.Folder, js) is { } code)
                            // Chaque fichier dans sa propre fonction : « chrome » et « browser » désignent l'API de Plume
                            // Monde isolé : ses déclarations de premier niveau sont publiées dans le monde, comme dans Chrome (ContentScriptScope)
                            sb.Append(mainWorld ? "try{(function(){\n" : "try{(function(chrome,browser){\n").Append(mainWorld ? code : ContentScriptScope.WithExports(code)).Append(mainWorld ? "\n}).call(window);}catch(e){console.warn('[Plume] extension " : "\n}).call(window,c,c);}catch(e){console.warn('[Plume] extension ")
                              .Append(Json(ext.Name)[1..^1].Replace("'", "")).Append(" :',e);}");
                    sb.Append("});");
                }
                sb.Append('}');
            }
            sb.Append("})();");
        }
    }

    /// <summary>
    /// Fonctions communes : correspondance d'adresse, styles, moment d'exécution, API chrome.* réduite.
    /// Les scripts de début de page tournent avant que &lt;html&gt; existe : __plumeRoot attend document.documentElement
    /// (comme Chrome le fournit à ses scripts document_start), sans attendre le premier script du site.
    /// </summary>
    const string Runtime = """
function __plumeMatch(u,inc,exc){try{for(var i=0;i<exc.length;i++)if(new RegExp(exc[i]).test(u))return false;for(var j=0;j<inc.length;j++)if(new RegExp(inc[j]).test(u))return true;}catch(e){}return false;}
function __plumeRoot(f){if(document.documentElement)return f();var o=new MutationObserver(function(){if(!document.documentElement)return;o.disconnect();f();});o.observe(document,{childList:true});}
function __plumeCss(t){__plumeRoot(function(){try{var s=new CSSStyleSheet();s.replaceSync(t);document.adoptedStyleSheets=[].concat(document.adoptedStyleSheets,[s]);}catch(e){var st=document.createElement('style');st.textContent=t;(document.head||document.documentElement).appendChild(st);}});}
function __plumeX(o){var g=globalThis,s=g.__plxXs||(g.__plxXs=new Set());for(var k in o){if(k in g&&!s.has(k))continue;try{Object.defineProperty(g,k,{get:o[k][0],set:o[k][1],configurable:true,enumerable:false});s.add(k);}catch(e){}}}
function __plumeRun(at,f){if(at==='document_start')return __plumeRoot(f);if(at==='document_end'){if(document.readyState!=='loading')f();else document.addEventListener('DOMContentLoaded',f,{once:true});return;}var idle=function(){setTimeout(f,0);};if(document.readyState==='complete')idle();else window.addEventListener('load',idle,{once:true});}
""";

    /// <summary>Motif d'adresse d'extension (« *://*.exemple.com/* », « &lt;all_urls&gt; ») → expression régulière.</summary>
    public static string? PatternRegex(string pattern) => PatternToRegex(pattern);

    /// <summary>Code d'une extension exécuté dans une page (scripting.executeScript avec files) : avec son chrome.*.</summary>
    public static string WrapForPage(ChromeExtension ext, string code)
    {
        var baseUrl = ExtensionWar.SiteUrl(ext);
        return "(function(){" + ExtensionApi.For() +
               "var c=__plx.api(" + Json(ext.Id) + ",'content'," + Json(baseUrl) + "," + JsonSerializer.Serialize(ext.Messages) + "," + ext.ManifestJson + ");" +
               "return (function(chrome,browser){\n" + code + "\n}).call(window,c,c);})()";
    }

    static string? PatternToRegex(string pattern)
    {
        if (pattern == "<all_urls>") return "^(https?|file|ftp)://";
        var m = Regex.Match(pattern, @"^(\*|https?|file|ftp|wss?)://([^/]*)(/.*)?$");
        if (!m.Success) return null;
        var scheme = m.Groups[1].Value == "*" ? "https?" : Regex.Escape(m.Groups[1].Value);
        var host = m.Groups[2].Value;
        string hostRe = host == "*" ? "[^/]*"
            : host.StartsWith("*.") ? "([^/]*\\.)?" + Regex.Escape(host[2..])
            : Regex.Escape(host);
        var path = m.Groups[3].Success ? m.Groups[3].Value : "/*";
        var pathRe = string.Join(".*", path.Split('*').Select(Regex.Escape));
        return "^" + scheme + "://" + hostRe + "(:\\d+)?" + pathRe + (path.EndsWith("*") ? "" : "([?#].*)?$");
    }

    static string? ReadFile(string folder, string relative)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, relative.TrimStart('/')));
            if (!full.StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }
        catch { return null; }
    }

    static string Json(string s) => JsonSerializer.Serialize(s);

    // ───────── Scripts de page déclarés à l'exécution (chrome.scripting.registerContentScripts) ─────────

    /// <summary>Script déclaré par l'extension : identifiant, script prêt à injecter, description telle qu'elle l'a donnée.</summary>
    sealed record DynamicScript(string Id, ContentScript Script, JsonElement Raw, bool Persist);

    static readonly Dictionary<string, List<DynamicScript>> Dynamic = new();
    static readonly object DynamicLock = new();

    /// <summary>Les scripts déclarés à l'exécution ont changé : les onglets doivent reprendre leurs scripts.</summary>
    public static event Action? ScriptsChanged;

    static string DynamicFile(string extId) => Path.Combine(Settings.Folder, "extdata", extId + ".scripts.json");

    /// <summary>Scripts du manifeste, puis ceux déclarés à l'exécution.</summary>
    static List<ContentScript> AllScripts(ChromeExtension ext)
    {
        var all = new List<ContentScript>(ext.Scripts);
        lock (DynamicLock)
        {
            all.AddRange(DynamicOf(ext.Id).Select(d => d.Script));
            all.AddRange(UserScriptsOf(ext.Id).Select(d => d.Script));
        }
        return all;
    }

    // ───────── Scripts utilisateur (chrome.userScripts), gardés comme ceux de registerContentScripts ─────────

    static readonly Dictionary<string, List<DynamicScript>> UserDynamic = new();
    static string UserScriptFile(string extId) => Path.Combine(Settings.Folder, "extdata", extId + ".userscripts.json");

    static List<DynamicScript> UserScriptsOf(string extId)
    {
        lock (DynamicLock)
        {
            if (UserDynamic.TryGetValue(extId, out var list)) return list;
            list = new List<DynamicScript>();
            try
            {
                var file = UserScriptFile(extId);
                if (File.Exists(file))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        foreach (var e in doc.RootElement.EnumerateArray())
                            if (ParseUserScript(e.Clone()) is { } d) list.Add(d);
                }
            }
            catch { }
            UserDynamic[extId] = list;
            return list;
        }
    }

    static DynamicScript? ParseUserScript(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return null;
        var id = idEl.GetString() ?? "";
        if (id.Length == 0) return null;
        string[] Arr(string key) => e.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();
        var parts = new List<string>();
        if (e.TryGetProperty("js", out var js) && js.ValueKind == JsonValueKind.Array)
            foreach (var j in js.EnumerateArray())
            {
                if (j.ValueKind != JsonValueKind.Object) continue;
                if (j.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String) parts.Add("f:" + f.GetString());
                else if (j.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) parts.Add("c:" + c.GetString());
            }
        var runAt = e.TryGetProperty("runAt", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "document_idle" : "document_idle";
        var allFrames = e.TryGetProperty("allFrames", out var af) && af.ValueKind == JsonValueKind.True;
        var world = e.TryGetProperty("world", out var wd) && wd.ValueKind == JsonValueKind.String && wd.GetString() == "MAIN" ? "MAIN" : "USER_SCRIPT";
        // includeGlobs / excludeGlobs : ajoutés aux motifs (même effet pour les cas courants « * »)
        var matches = Arr("matches").Concat(Arr("includeGlobs").Select(GlobToPattern).OfType<string>()).ToArray();
        var excludes = Arr("excludeMatches").Concat(Arr("excludeGlobs").Select(GlobToPattern).OfType<string>()).ToArray();
        return new DynamicScript(id, new ContentScript(matches, excludes, Array.Empty<string>(), Array.Empty<string>(), runAt, allFrames, world, parts.ToArray()), e.Clone(), true);
    }

    static string? GlobToPattern(string glob) => glob == "*" ? "<all_urls>" : Regex.IsMatch(glob, @"^(\*|https?)://[^/]*/.*$") ? glob : null;

    /// <summary>userScripts.register (update = false) ou update (update = true). Renvoie l'erreur, ou null.</summary>
    public static string? RegisterUserScripts(string extId, JsonElement scripts, bool update)
    {
        if (scripts.ValueKind != JsonValueKind.Array) return "Invalid scripts.";
        bool changed;
        lock (DynamicLock)
        {
            var list = UserScriptsOf(extId);
            var next = new List<DynamicScript>(list);
            foreach (var e in scripts.EnumerateArray())
            {
                var id = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
                if (id.Length == 0 || id.StartsWith('_')) return "Invalid user script id.";
                int at = next.FindIndex(d => d.Id == id);
                if (update && at < 0) return $"User script with ID '{id}' does not exist.";
                if (!update && at >= 0) return $"Duplicate script ID '{id}'";
                var parsed = ParseUserScript(update ? Merge(next[at].Raw, e) : e);
                if (parsed == null || parsed.Script.Matches.Length == 0) return $"Script with ID '{id}' must specify 'matches' or 'includeGlobs'.";
                if (parsed.Script.Inline == null || parsed.Script.Inline.Length == 0) return $"Script with ID '{id}' must specify at least one js source.";
                if (at >= 0) next[at] = parsed; else next.Add(parsed);
            }
            changed = !next.Select(d => d.Raw.GetRawText()).SequenceEqual(list.Select(d => d.Raw.GetRawText()));
            if (changed) { list.Clear(); list.AddRange(next); SaveUserScripts(extId, list); }
        }
        if (changed) DynamicChanged();
        return null;
    }

    public static void UnregisterUserScripts(string extId, JsonElement filter)
    {
        var ids = FilterIds(filter);
        bool changed;
        lock (DynamicLock)
        {
            var list = UserScriptsOf(extId);
            changed = list.RemoveAll(d => ids == null || ids.Contains(d.Id)) > 0;
            if (changed) SaveUserScripts(extId, list);
        }
        if (changed) DynamicChanged();
    }

    public static JsonElement[] RegisteredUserScripts(string extId, JsonElement filter)
    {
        var ids = FilterIds(filter);
        lock (DynamicLock) return UserScriptsOf(extId).Where(d => ids == null || ids.Contains(d.Id)).Select(d => d.Raw).ToArray();
    }

    static void SaveUserScripts(string extId, List<DynamicScript> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UserScriptFile(extId))!);
            File.WriteAllText(UserScriptFile(extId), "[" + string.Join(",", list.Select(d => d.Raw.GetRawText())) + "]");
        }
        catch { }
    }

    static List<DynamicScript> DynamicOf(string extId)
    {
        lock (DynamicLock)
        {
            if (Dynamic.TryGetValue(extId, out var list)) return list;
            list = new List<DynamicScript>();
            try
            {
                var file = DynamicFile(extId);
                if (File.Exists(file))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        foreach (var e in doc.RootElement.EnumerateArray())
                            if (ParseRegistration(e.Clone()) is { } d) list.Add(d);
                }
            }
            catch { }
            Dynamic[extId] = list;
            return list;
        }
    }

    static DynamicScript? ParseRegistration(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return null;
        var id = idEl.GetString() ?? "";
        if (id.Length == 0) return null;
        string[] Arr(string key) => e.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();
        var runAt = e.TryGetProperty("runAt", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "document_idle" : "document_idle";
        var allFrames = e.TryGetProperty("allFrames", out var f) && f.ValueKind == JsonValueKind.True;
        var persist = !(e.TryGetProperty("persistAcrossSessions", out var p) && p.ValueKind == JsonValueKind.False);
        var world = e.TryGetProperty("world", out var wd) && wd.ValueKind == JsonValueKind.String && wd.GetString() == "MAIN" ? "MAIN" : "ISOLATED";
        return new DynamicScript(id, new ContentScript(Arr("matches"), Arr("excludeMatches"), Arr("js"), Arr("css"), runAt, allFrames, world), e.Clone(), persist);
    }

    /// <summary>Les champs donnés à updateContentScripts remplacent ceux de la déclaration existante.</summary>
    static JsonElement Merge(JsonElement old, JsonElement patch)
    {
        var node = JsonNode.Parse(old.GetRawText()) as JsonObject ?? new JsonObject();
        if (patch.ValueKind == JsonValueKind.Object)
            foreach (var p in patch.EnumerateObject()) node[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        return JsonSerializer.Deserialize<JsonElement>(node.ToJsonString());
    }

    /// <summary>scripting.registerContentScripts (update = false) ou updateContentScripts (update = true). Renvoie l'erreur, ou null.</summary>
    public static string? RegisterScripts(string extId, JsonElement scripts, bool update)
    {
        if (scripts.ValueKind != JsonValueKind.Array) return "Invalid scripts.";
        bool changed;
        lock (DynamicLock)
        {
            var list = DynamicOf(extId);
            var next = new List<DynamicScript>(list);
            foreach (var e in scripts.EnumerateArray())
            {
                var id = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
                if (id.Length == 0 || id.StartsWith('_')) return "Invalid content script id.";
                int at = next.FindIndex(d => d.Id == id);
                if (update && at < 0) return $"Content script with ID '{id}' does not exist.";
                if (!update && at >= 0) return $"Duplicate script ID '{id}'";
                var parsed = ParseRegistration(update ? Merge(next[at].Raw, e) : e);
                if (parsed == null || parsed.Script.Matches.Length == 0) return $"Script with ID '{id}' must specify 'matches'.";
                if (parsed.Script.Js.Length == 0 && parsed.Script.Css.Length == 0) return $"Script with ID '{id}' must specify at least one 'css' or 'js' file.";
                if (at >= 0) next[at] = parsed; else next.Add(parsed);
            }
            changed = !next.Select(d => d.Raw.GetRawText()).SequenceEqual(list.Select(d => d.Raw.GetRawText()));
            if (changed)
            {
                list.Clear();
                list.AddRange(next);
                SaveDynamic(extId, list);
            }
        }
        if (changed) DynamicChanged();
        return null;
    }

    public static void UnregisterScripts(string extId, JsonElement filter)
    {
        var ids = FilterIds(filter);
        bool changed;
        lock (DynamicLock)
        {
            var list = DynamicOf(extId);
            changed = list.RemoveAll(d => ids == null || ids.Contains(d.Id)) > 0;
            if (changed) SaveDynamic(extId, list);
        }
        if (changed) DynamicChanged();
    }

    public static JsonElement[] RegisteredScripts(string extId, JsonElement filter)
    {
        var ids = FilterIds(filter);
        lock (DynamicLock) return DynamicOf(extId).Where(d => ids == null || ids.Contains(d.Id)).Select(d => d.Raw).ToArray();
    }

    static HashSet<string>? FilterIds(JsonElement filter) =>
        filter.ValueKind == JsonValueKind.Object && filter.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet() : null;

    static void SaveDynamic(string extId, List<DynamicScript> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DynamicFile(extId))!);
            File.WriteAllText(DynamicFile(extId), "[" + string.Join(",", list.Where(d => d.Persist).Select(d => d.Raw.GetRawText())) + "]");
        }
        catch { }
    }

    static void DynamicChanged()
    {
        _cacheValid = false; _isoCache = null;
        ScriptsChanged?.Invoke();
    }

    static string Slug(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "extension" : slug.Length > 40 ? slug[..40] : slug;
    }

    static void CopyDir(string from, string to, bool tolerant = false)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            try { File.Copy(file, target, true); }
            // Fichier verrouillé mais identique (même taille) : on le garde
            catch when (tolerant && File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length) { }
        }
    }
}
