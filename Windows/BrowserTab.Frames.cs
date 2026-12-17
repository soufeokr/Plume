using System.Collections.Concurrent;
using System.Text.Json;
using CefSharp;
using CefSharp.DevTools;

namespace Plume;

/// <summary>
/// Cadres de la page, vus comme Chrome les présente aux extensions : frameId (0 = cadre principal), adresse, documentId.
/// Suivis par le moteur (Page.frameNavigated, Runtime.executionContextCreated) : un script de contenu qui parle depuis
/// un cadre est reconnu par son contexte (sender.frameId, sender.url, sender.documentId ; tabs.sendMessage vers un cadre).
/// Plus le filet de sécurité des scripts du monde de la page (voir PageScriptsHandler).
/// </summary>
public partial class BrowserTab
{
    /// <summary>Un cadre : frameId de Chrome, adresse du document, documentId (identifiant du document chargé).</summary>
    public sealed record FrameInfo(int Id, int ParentId, string Url, string? DocumentId);

    readonly ConcurrentDictionary<string, FrameInfo> _frames = new();     // identifiant du moteur → cadre
    readonly ConcurrentDictionary<int, string> _contextFrames = new();    // contexte JavaScript → identifiant du moteur
    readonly ConcurrentDictionary<string, int> _cefFrameIds = new();      // cadre CEF (pont CefSharp) → frameId
    int _nextFrameId;
    DevToolsClient? _framesClient;

    /// <summary>Identifiant du document du cadre principal (sender.documentId).</summary>
    public string? MainDocumentId => _frames.Values.FirstOrDefault(f => f.Id == 0)?.DocumentId;

    /// <summary>Cadre d'un contexte JavaScript (monde isolé d'un script de contenu), ou null s'il est inconnu.</summary>
    public FrameInfo? ContextFrame(int contextId) =>
        _contextFrames.TryGetValue(contextId, out var dev) && _frames.TryGetValue(dev, out var f) ? f : null;

    /// <summary>frameId d'un sous-cadre vu par le pont CefSharp : celui du cadre du moteur à cette adresse, sinon un nouveau.</summary>
    public int FrameIdForUrl(string url, string cefIdentifier)
    {
        if (_cefFrameIds.TryGetValue(cefIdentifier, out var known)) return known;
        var match = _frames.Values.Where(f => f.Id != 0 && f.Url == url).Select(f => f.Id).DefaultIfEmpty(-1).First();
        var id = match >= 0 ? match : Interlocked.Increment(ref _nextFrameId);
        _cefFrameIds[cefIdentifier] = id;
        return id;
    }

    /// <summary>webNavigation.getAllFrames : les cadres connus (au moins le cadre principal).</summary>
    public List<object> WebNavFrames()
    {
        var list = _frames.Values.OrderBy(f => f.Id).Select(f => WebNavFrame(f)).ToList();
        if (!_frames.Values.Any(f => f.Id == 0)) list.Insert(0, WebNavFrame(new FrameInfo(0, -1, Url, null)));
        return list;
    }

    /// <summary>webNavigation.getFrame : un cadre par frameId ou documentId, ou null.</summary>
    public object? WebNavFrame(int? frameId, string? documentId)
    {
        var f = _frames.Values.FirstOrDefault(x => (frameId == null || x.Id == frameId) && (documentId == null || x.DocumentId == documentId));
        if (f == null && (frameId ?? 0) == 0 && documentId == null) f = new FrameInfo(0, -1, Url, null);
        return f == null ? null : WebNavFrame(f);
    }

    object WebNavFrame(FrameInfo f)
    {
        var parentDoc = f.ParentId >= 0 ? _frames.Values.FirstOrDefault(x => x.Id == f.ParentId)?.DocumentId : null;
        return new
        {
            errorOccurred = false, frameId = f.Id, parentFrameId = f.ParentId, url = f.Url, documentId = f.DocumentId, parentDocumentId = parentDoc,
            documentLifecycle = "active", frameType = f.Id == 0 ? "outermost_frame" : "sub_frame", processId = 0,
        };
    }

    /// <summary>Suivi des cadres sur ce client du moteur (une fois par client).</summary>
    void HookFrames(DevToolsClient client)
    {
        if (ReferenceEquals(_framesClient, client)) return;
        _framesClient = client;
        _frames.Clear();
        _contextFrames.Clear();
        _cefFrameIds.Clear();
        try
        {
            client.Page.FrameNavigated += (_, e) =>
            {
                var f = e.Frame;
                if (f == null || string.IsNullOrEmpty(f.Id)) return;
                bool main = string.IsNullOrEmpty(f.ParentId);
                int id = main ? 0 : _frames.TryGetValue(f.Id, out var old) ? old.Id : Interlocked.Increment(ref _nextFrameId);
                int parent = main ? -1 : _frames.TryGetValue(f.ParentId!, out var pf) ? pf.Id : 0;
                _frames[f.Id] = new FrameInfo(id, parent, (f.Url ?? "") + (f.UrlFragment ?? ""), f.LoaderId);
                if (main)
                {
                    // Nouvelle page : les sous-cadres de l'ancienne disparaissent
                    foreach (var (k, v) in _frames) if (v.Id != 0 && k != f.Id) _frames.TryRemove(k, out var _gone);
                    _cefFrameIds.Clear();
                }
            };
            client.Page.FrameDetached += (_, e) => { if (e.FrameId != null && _frames.TryGetValue(e.FrameId, out var f) && f.Id != 0) _frames.TryRemove(e.FrameId, out var _gone); };
            client.Runtime.ExecutionContextCreated += (_, e) =>
            {
                var c = e.Context;
                if (c == null) return;
                string? frameId = null;
                if (c.AuxData is JsonElement aux && aux.ValueKind == JsonValueKind.Object && aux.TryGetProperty("frameId", out var fid) && fid.ValueKind == JsonValueKind.String)
                    frameId = fid.GetString();
                else if (c.AuxData is IDictionary<string, object> dict && dict.TryGetValue("frameId", out var o)) frameId = o?.ToString();
                if (!string.IsNullOrEmpty(frameId)) _contextFrames[c.Id] = frameId;
            };
            client.Runtime.ExecutionContextDestroyed += (_, e) => _contextFrames.TryRemove(e.ExecutionContextId, out var _gone);
            client.Runtime.ExecutionContextsCleared += (_, _) => _contextFrames.Clear();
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

        public void OnContextCreated(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame)
        {
            try
            {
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
