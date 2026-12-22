using System.Collections.Concurrent;
using CefSharp;

namespace Plume;

/// <summary>Règles DNR appliquées aux requêtes des onglets (fil réseau du moteur, voir PlumeResourceHandler).</summary>
public static partial class DeclarativeNetRequest
{
    /// <summary>Pages autorisées en entier par une règle allowAllRequests (identifiant du navigateur → extension, priorité).</summary>
    static readonly ConcurrentDictionary<int, (string Ext, int Priority)[]> MainAllow = new();
    /// <summary>Même chose pour les cadres (« navigateur:cadre »).</summary>
    static readonly ConcurrentDictionary<string, (string Ext, int Priority)[]> FrameAllow = new();

    /// <summary>
    /// Pages d'extension (https://plume.local/ext/…) vers lesquelles une règle vient de rediriger une navigation
    /// (blocage strict de uBlock Origin Lite) : l'onglet les laisse s'ouvrir (adresse sans #fragment → heure).
    /// </summary>
    static readonly ConcurrentDictionary<string, long> InternalRedirects = new();

    /// <summary>Requêtes d'un site qu'une règle vient d'envoyer vers un fichier de son extension (script de régie neutralisé).</summary>
    static readonly ConcurrentDictionary<ulong, string> FileRedirects = new();

    /// <summary>Cette requête a été redirigée ici par une règle, pas demandée par le site : le fichier est servi, même « use_dynamic_url ».</summary>
    public static bool IsFileRedirect(IRequest request) =>
        // Le numéro peut resservir dans un autre onglet : une seule fois, et pour cette adresse exacte
        !FileRedirects.IsEmpty && FileRedirects.TryRemove(request.Identifier, out var url) && url == request.Url;

    static string NoFragment(string url) { int h = url.IndexOf('#'); return h < 0 ? url : url[..h]; }

    /// <summary>Navigation vers une page de Plume : vient-elle d'une redirection DNR toute récente ? (une seule fois)</summary>
    public static bool IsRedirectTarget(string url) =>
        !InternalRedirects.IsEmpty && InternalRedirects.TryRemove(NoFragment(url), out var at) && Environment.TickCount64 - at < 15000;

    /// <summary>Page d'extension visée par une redirection webRequest de la page principale : l'onglet la laissera s'ouvrir.</summary>
    internal static void AllowRedirectTarget(string url)
    {
        if (InternalRedirects.Count > 100) InternalRedirects.Clear();
        InternalRedirects[NoFragment(url)] = Environment.TickCount64;
    }

    static string FrameKey(int browserId, IFrame frame) => browserId + ":" + frame.Identifier;

    /// <summary>
    /// Applique les règles des extensions à une requête d'onglet : 0 = rien, 1 = à annuler, 2 = redirigée (request.Url changée).
    /// </summary>
    internal static int OnRequest(IBrowser browser, IFrame? frame, IRequest request, int tabId)
    {
        var url = request.Url ?? "";
        if (!IsWeb(url) || IsPlume(url)) return 0;
        int type = TypeOf(request.ResourceType);
        int browserId = browser.Identifier;
        string? initiator;
        List<(string Ext, int Priority)>? inherited = null;

        if (type == TMainFrame)
        {
            // Navigation de la page : l'initiateur est la page d'où vient le lien (rien si l'adresse est tapée)
            initiator = request.ReferrerUrl;
        }
        else
        {
            string pageUrl;
            using (var main = browser.MainFrame) pageUrl = main?.Url ?? "";
            // Pages de Plume (nouvel onglet, pages d'extension ouvertes dans un onglet) : jamais filtrées
            if (IsPlume(pageUrl)) return 0;
            if (type == TSubFrame)
            {
                using var parent = frame?.Parent;
                var parentUrl = parent?.Url;
                initiator = IsWeb(parentUrl) ? parentUrl : pageUrl;
                if (!FrameAllow.IsEmpty && parent != null) FrameHits(browserId, parent, ref inherited);
            }
            else
            {
                var frameUrl = frame?.Url;
                initiator = IsWeb(frameUrl) ? frameUrl : pageUrl;
                if (!FrameAllow.IsEmpty && frame != null) FrameHits(browserId, frame, ref inherited);
            }
            if (MainAllow.TryGetValue(browserId, out var mainHits)) (inherited ??= new()).AddRange(mainHits);
        }

        var outcome = Decide(new Request(url, initiator, type, MethodIndex(request.Method), tabId), inherited);

        if (type == TMainFrame && outcome.Kind != 2)
        {
            // Nouvelle page : ses autorisations « allowAllRequests » remplacent celles de la précédente
            if (outcome.Kind == 0 && outcome.AllowAll != null) MainAllow[browserId] = outcome.AllowAll;
            else MainAllow.TryRemove(browserId, out _);
            if (!FrameAllow.IsEmpty)
            {
                var prefix = browserId + ":";
                foreach (var key in FrameAllow.Keys) if (key.StartsWith(prefix, StringComparison.Ordinal)) FrameAllow.TryRemove(key, out _);
            }
        }
        else if (type == TSubFrame && outcome.Kind == 0 && outcome.AllowAll != null && frame != null)
        {
            if (FrameAllow.Count > 5000) FrameAllow.Clear();
            FrameAllow[FrameKey(browserId, frame)] = outcome.AllowAll;
        }

        if (outcome.Kind == 1) return 1;
        if (outcome.Kind == 2 && outcome.Url != null)
        {
            if (type == TMainFrame && IsPlume(outcome.Url))
            {
                if (InternalRedirects.Count > 100) InternalRedirects.Clear();
                InternalRedirects[NoFragment(outcome.Url)] = Environment.TickCount64;
            }
            else if (IsPlume(outcome.Url))
            {
                if (FileRedirects.Count > 2000) FileRedirects.Clear();
                FileRedirects[request.Identifier] = outcome.Url;
            }
            try { request.Url = outcome.Url; return 2; }
            catch { return 0; }
        }
        return 0;
    }

    /// <summary>Autorisations allowAllRequests du cadre et de ses parents (jusqu'à la page, exclue).</summary>
    static void FrameHits(int browserId, IFrame start, ref List<(string Ext, int Priority)>? hits)
    {
        IFrame? f = start;
        bool owned = false; // le cadre de départ appartient à CefSharp : on ne le libère pas, les parents oui
        for (int depth = 0; f != null; depth++)
        {
            IFrame? next = null;
            try
            {
                if (depth < 32 && f.IsValid && !f.IsMain)
                {
                    if (FrameAllow.TryGetValue(FrameKey(browserId, f), out var h)) (hits ??= new()).AddRange(h);
                    next = f.Parent;
                }
            }
            finally { if (owned) f.Dispose(); }
            f = next;
            owned = true;
        }
    }

    static bool IsWeb(string? url) => url != null &&
        (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase));

    static bool IsPlume(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>Type de ressource CEF → type DNR.</summary>
    static int TypeOf(ResourceType type)
    {
        switch (type)
        {
            case ResourceType.MainFrame: return TMainFrame;
            case ResourceType.SubFrame: return TSubFrame;
            case ResourceType.Stylesheet: return TStylesheet;
            case ResourceType.Script:
            case ResourceType.Worker:
            case ResourceType.SharedWorker:
            case ResourceType.ServiceWorker: return TScript;
            case ResourceType.Image:
            case ResourceType.Favicon: return TImage;
            case ResourceType.FontResource: return TFont;
            case ResourceType.Media: return TMedia;
            case ResourceType.Xhr: return TXhr;
            case ResourceType.Ping: return TPing;
        }
        // RT_OBJECT (7), RT_CSP_REPORT (16), RT_PLUGIN_RESOURCE (17) de CEF
        return (int)type switch { 7 or 17 => TObject, 16 => TCspReport, _ => TOther };
    }
}
