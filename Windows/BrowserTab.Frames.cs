using System.Collections.Concurrent;
using System.Text.Json;
using CefSharp;
using CefSharp.DevTools;

namespace Plume;

/// <summary>
/// Cadres de la page, vus comme Chrome les présente aux extensions : frameId, adresse, documentId.
/// Une seule numérotation des cadres dans Plume : celle de <see cref="FrameIds"/> (cadres du moteur, 0 = cadre principal),
/// partagée par webRequest, webNavigation, tabs.executeScript / insertCSS, contextMenus et les messages.
/// Le moteur DevTools (Page.frameNavigated, Runtime.executionContextCreated) apporte ce que CEF ne donne pas : le cadre
/// d'un contexte JavaScript (monde isolé d'un script de contenu → sender.frameId, sender.url, sender.documentId ;
/// tabs.sendMessage vers un cadre) et le documentId (loaderId). Un cadre DevTools est rattaché au cadre du moteur de même
/// adresse, même nom et même parent (une seule fois : deux cadres identiques ne sont jamais confondus).
/// Plus le filet de sécurité des scripts du monde de la page (voir PageScriptsHandler).
/// </summary>
public partial class BrowserTab
{
    /// <summary>Un cadre : frameId (numérotation de FrameIds, -1 si le cadre du moteur est introuvable), parent, adresse, documentId.</summary>
    public sealed record FrameInfo(int Id, int ParentId, string Url, string? DocumentId);

    /// <summary>Cadre vu par DevTools : identifiant DevTools, parent (null pour la page), adresse, nom, document chargé.</summary>
    sealed record DevFrame(string DevId, string? ParentDevId, string Url, string Name, string? LoaderId);

    readonly ConcurrentDictionary<string, DevFrame> _frames = new();      // identifiant DevTools → cadre
    readonly ConcurrentDictionary<int, string> _contextFrames = new();    // contexte JavaScript → identifiant DevTools
    readonly ConcurrentDictionary<string, int> _devFrameIds = new();      // identifiant DevTools → frameId (FrameIds), à la demande
    DevToolsClient? _framesClient;

    /// <summary>Identifiant du document du cadre principal (sender.documentId).</summary>
    public string? MainDocumentId => _frames.Values.FirstOrDefault(f => f.ParentDevId == null)?.LoaderId;

    /// <summary>Cadre d'un contexte JavaScript (monde isolé d'un script de contenu), ou null s'il est inconnu.</summary>
    public FrameInfo? ContextFrame(int contextId) =>
        _contextFrames.TryGetValue(contextId, out var dev) && _frames.TryGetValue(dev, out var f) ? Info(f) : null;

    readonly ConcurrentDictionary<string, int> _devSynthetic = new();

    /// <summary>
    /// Sous-cadre connu du moteur DevTools mais pas (encore) rapproché d'un cadre du moteur : identifiant à part, stable pour
    /// ce cadre (jamais 0, qui désigne la page). Le rapprochement est retenté à chaque demande.
    /// </summary>
    public int UnmatchedFrameId(int contextId) =>
        _contextFrames.TryGetValue(contextId, out var dev) ? _devSynthetic.GetOrAdd(dev, _ => FrameIds.Synthetic(ExtId)) : FrameIds.Synthetic(ExtId);

    /// <summary>Cadre DevTools → (frameId, parentFrameId, documentId), numérotation de FrameIds (identifiant stable à part s'il n'est pas rapproché).</summary>
    public (int FrameId, int ParentId, string? DocumentId) DevToolsFrame(string devId)
    {
        if (!_frames.TryGetValue(devId, out var f)) return (_devSynthetic.GetOrAdd(devId, _ => FrameIds.Synthetic(ExtId)), 0, null);
        int Num(string d) { var n = FrameIdOfDev(d); return n >= 0 ? n : _devSynthetic.GetOrAdd(d, _ => FrameIds.Synthetic(ExtId)); }
        return (f.ParentDevId == null ? 0 : Num(devId), f.ParentDevId == null ? -1 : Num(f.ParentDevId), f.LoaderId);
    }

    /// <summary>Contexte JavaScript du monde de la page pour un cadre DevTools (scripting.executeScript world MAIN), ou null.</summary>
    public int? MainWorldContext(string devId) =>
        _mainContexts.TryGetValue(devId, out var c) ? c : null;

    readonly ConcurrentDictionary<int, byte> _nightContexts = new();    // contextes du mode sombre forcé (NightMode)
    readonly ConcurrentDictionary<string, int> _mainContexts = new();   // cadre DevTools → contexte du monde de la page

    FrameInfo Info(DevFrame f) => new(FrameIdOfDev(f.DevId), f.ParentDevId == null ? -1 : FrameIdOfDev(f.ParentDevId), f.Url, f.LoaderId);

    /// <summary>documentId du cadre portant ce frameId (null s'il est inconnu).</summary>
    public string? DocumentIdOf(int frameId)
    {
        foreach (var f in _frames.Values)
            if (FrameIdOfDev(f.DevId) == frameId) return f.LoaderId;
        return null;
    }

    /// <summary>frameId (FrameIds) d'un cadre DevTools : 0 pour la page ; sinon le cadre du moteur correspondant, ou -1.</summary>
    int FrameIdOfDev(string devId, int depth = 0)
    {
        if (!_frames.TryGetValue(devId, out var f) || depth > 32) return -1;
        if (f.ParentDevId == null) return 0;
        if (_devFrameIds.TryGetValue(devId, out var known)) return known;
        int parent = FrameIdOfDev(f.ParentDevId, depth + 1);
        if (parent < 0) return -1;
        try
        {
            if (Browser is not { IsBrowserInitialized: true } wb || wb.GetBrowser() is not { } br) return -1;
            var taken = _devFrameIds.Where(kv => kv.Key != devId && _frames.ContainsKey(kv.Key)).Select(kv => kv.Value).ToHashSet();
            foreach (var cf in br.GetAllFrames())
                using (cf)
                {
                    if (!cf.IsValid || cf.IsMain || !SameDocUrl(cf.Url ?? "", f.Url)) continue;
                    var name = cf.Name ?? "";
                    if (f.Name != "" && name != "" && name != f.Name) continue;
                    if (FrameIds.ParentOf(ExtId, cf) != parent) continue;
                    int id = FrameIds.Of(ExtId, cf);
                    if (id < 0 || taken.Contains(id)) continue;
                    _devFrameIds[devId] = id;
                    return id;
                }
        }
        catch { }
        return -1;
    }

    static bool SameDocUrl(string a, string b)
    {
        static string Strip(string s) { int h = s.IndexOf('#'); return h < 0 ? s : s[..h]; }
        return Strip(a) == Strip(b);
    }

    /// <summary>Suivi des cadres sur ce client du moteur (une fois par client).</summary>
    void HookFrames(DevToolsClient client)
    {
        if (ReferenceEquals(_framesClient, client)) return;
        _framesClient = client;
        _frames.Clear();
        _contextFrames.Clear();
        _devFrameIds.Clear();
        _devSynthetic.Clear();
        try
        {
            client.Page.FrameNavigated += (_, e) =>
            {
                var f = e.Frame;
                if (f == null || string.IsNullOrEmpty(f.Id)) return;
                bool main = string.IsNullOrEmpty(f.ParentId);
                _frames[f.Id] = new DevFrame(f.Id, main ? null : f.ParentId, (f.Url ?? "") + (f.UrlFragment ?? ""), f.Name ?? "", f.LoaderId);
                // Nouveau document : le cadre du moteur peut avoir changé (autre processus), il sera recherché à nouveau
                _devFrameIds.TryRemove(f.Id, out var _d1);
                if (main)
                {
                    if (_autoDark) Engine.OnUi(() => _ = SetAutoDarkAsync(false));
                    // Nouvelle page : les sous-cadres de l'ancienne disparaissent
                    foreach (var (k, v) in _frames) if (v.ParentDevId != null && k != f.Id) _frames.TryRemove(k, out var _d2);
                    _devFrameIds.Clear();
                    _devSynthetic.Clear();
                }
            };
            client.Page.FrameDetached += (_, e) =>
            {
                if (e.FrameId == null || !_frames.TryGetValue(e.FrameId, out var f) || f.ParentDevId == null) return;
                _frames.TryRemove(e.FrameId, out var _d3);
                _devFrameIds.TryRemove(e.FrameId, out var _d4);
                _devSynthetic.TryRemove(e.FrameId, out var _d5);
            };
            client.Runtime.ExecutionContextCreated += (_, e) =>
            {
                var c = e.Context;
                if (c == null) return;
                if (c.Name == NightMode.World) _nightContexts[c.Id] = 1;
                string? frameId = null;
                if (c.AuxData is JsonElement aux && aux.ValueKind == JsonValueKind.Object && aux.TryGetProperty("frameId", out var fid) && fid.ValueKind == JsonValueKind.String)
                    frameId = fid.GetString();
                else if (c.AuxData is IDictionary<string, object> dict && dict.TryGetValue("frameId", out var o)) frameId = o?.ToString();
                if (!string.IsNullOrEmpty(frameId))
                {
                    _contextFrames[c.Id] = frameId;
                    bool isDefault = c.AuxData is JsonElement a2 && a2.ValueKind == JsonValueKind.Object && a2.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True
                                     || c.AuxData is IDictionary<string, object> d2 && d2.TryGetValue("isDefault", out var dv) && dv is true;
                    if (isDefault) _mainContexts[frameId] = c.Id;
                }
            };
            client.Runtime.ExecutionContextDestroyed += (_, e) =>
            {
                _contextFrames.TryRemove(e.ExecutionContextId, out var _gone);
                _nightContexts.TryRemove(e.ExecutionContextId, out var _night);
                foreach (var (k, v) in _mainContexts) if (v == e.ExecutionContextId) _mainContexts.TryRemove(k, out var _d6);
            };
            client.Runtime.ExecutionContextsCleared += (_, _) => { _contextFrames.Clear(); _mainContexts.Clear(); _nightContexts.Clear(); };
            // Navigation dans le document (history.pushState, #fragment) : nouvelle adresse du cadre
            client.Page.NavigatedWithinDocument += (_, e) =>
            {
                if (e.FrameId != null && _frames.TryGetValue(e.FrameId, out var f)) _frames[e.FrameId] = f with { Url = e.Url ?? f.Url };
            };
        }
        catch (Exception ex) { ChromeExtensions.Log("Suivi des cadres : " + ex.Message); }
    }

    // ───────── Filet de sécurité des scripts du monde de la page ─────────

    /// <summary>
    /// Les scripts du monde de la page sont enregistrés auprès du moteur (Page.addScriptToEvaluateOnNewDocument) avant la
    /// première page. Si un document y échappe quand même (navigation partie avant l'enregistrement, cadre d'un autre
    /// processus…), ils sont relancés dès que son contexte JavaScript existe, par le canal de CefSharp. Chacun porte sa
    /// garde : rien ne tourne deux fois. Le pont externally_connectable note alors « tardif=true » dans le journal.
    /// </summary>
    sealed class PageScriptsHandler : IRenderProcessMessageHandler
    {
        // Un seul contrôle à la fois par cadre (plusieurs contextes créés de suite pour un même document)
        static readonly ConcurrentDictionary<string, byte> Busy = new();
        readonly bool _private;
        public PageScriptsHandler(bool isPrivate) => _private = isPrivate;

        public void OnContextCreated(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame)
        {
            try
            {
                // Onglet privé : aucune extension, même par ce rattrapage
                if (_private || frame == null || !frame.IsValid) return;
                // Le cadre reçu est détruit au retour de cette méthode (voir PlumeBrowser) : le même, gardable
                frame = browser.GetFrameByIdentifier(frame.Identifier);
                if (frame == null || !frame.IsValid) return;
                var scripts = ChromeExtensions.FallbackScripts(frame.Url ?? "", frame.IsMain);
                if (scripts.Count == 0) return;
                var key = frame.Identifier;
                if (!Busy.TryAdd(key, 0)) return;
                _ = CheckAsync(frame, key, scripts);
            }
            catch (Exception ex) { ChromeExtensions.Log("Scripts de page (rattrapage) : " + ex.Message); }
        }

        /// <summary>Lit d'abord les gardes (quelques octets) ; n'envoie que les scripts qui n'ont pas tourné.</summary>
        static async Task CheckAsync(IFrame frame, string key, List<(string Guard, string Code)> scripts)
        {
            try
            {
                var probe = "[" + string.Join(",", scripts.Select(x => "!!window[" + JsonSerializer.Serialize(x.Guard) + "]")) + "]";
                var r = await frame.EvaluateScriptAsync(probe, timeout: TimeSpan.FromSeconds(5));
                if (!r.Success || r.Result is not IList<object> seen || !frame.IsValid) return;
                var missing = scripts.Where((x, i) => i < seen.Count && seen[i] is false).ToList();
                if (missing.Count == 0) return;
                ChromeExtensions.Log($"Scripts de page rattrapés ({missing.Count}) dans {(frame.IsMain ? "la page" : "un cadre")} {(frame.Url ?? "").Split('?')[0]}");
                frame.ExecuteJavaScriptAsync("window.__plumeLate=1;");
                foreach (var (_, code) in missing) frame.ExecuteJavaScriptAsync(code);
            }
            catch { }
            finally { Busy.TryRemove(key, out var _done); }
        }

        public void OnContextReleased(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame) { }
        public void OnFocusedNodeChanged(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IDomNode node) { }
        public void OnUncaughtException(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, JavascriptException exception) { }
    }
}
