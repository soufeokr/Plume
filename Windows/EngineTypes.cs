// Le bloqueur de Plume classe les ressources avec ces catégories (héritées de l'époque WebView2) :
// le moteur Chromium (Engine.cs) traduit ses propres types de ressource vers elles.
namespace Microsoft.Web.WebView2.Core
{
    public enum CoreWebView2WebResourceContext
    {
        All, Document, Stylesheet, Image, Media, Font, Script, XmlHttpRequest, Fetch, TextTrack,
        EventSource, Websocket, Manifest, SignedExchange, Ping, CspViolationReport, Other,
    }
}
