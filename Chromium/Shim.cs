// Le bloqueur et les protections de Plume sont écrits pour WebView2 : ces quelques types les remplacent
// dans la version Chromium (CEF), qui n'a pas besoin de WebView2.
namespace Microsoft.Web.WebView2.Core
{
    public enum CoreWebView2WebResourceContext
    {
        All, Document, Stylesheet, Image, Media, Font, Script, XmlHttpRequest, Fetch, TextTrack,
        EventSource, Websocket, Manifest, SignedExchange, Ping, CspViolationReport, Other,
    }

    public sealed class CoreWebView2HttpRequestHeaders
    {
        public void SetHeader(string name, string value) { }
    }

    public sealed class CoreWebView2WebResourceRequest
    {
        public CoreWebView2HttpRequestHeaders Headers { get; } = new();
    }
}
