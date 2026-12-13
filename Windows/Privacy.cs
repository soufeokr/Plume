using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>Protections de la vie privée ajoutées par Plume (en plus du bloqueur et de la prévention du pistage).</summary>
public static class Privacy
{
    /// <summary>« Ne pas vendre ni partager mes données » (Global Privacy Control) et « Ne pas me suivre ».</summary>
    public static void AddHeaders(CoreWebView2WebResourceRequest request)
    {
        try
        {
            request.Headers.SetHeader("Sec-GPC", "1");
            request.Headers.SetHeader("DNT", "1");
        }
        catch { /* requête déjà partie */ }
    }

    /// <summary>Script de page : les sites qui lisent navigator.globalPrivacyControl voient aussi le refus.</summary>
    public const string GpcScript =
        "try{Object.defineProperty(Navigator.prototype,'globalPrivacyControl',{get:()=>true,configurable:true});}catch(e){}";

    // Paramètres ajoutés aux liens pour suivre d'où vient un clic (publicités, réseaux sociaux, e-mails)
    static readonly HashSet<string> Exact = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "twclid", "ttclid", "li_fat_id",
        "igshid", "igsh", "mc_cid", "mc_eid", "_hsenc", "_hsmi", "__hssc", "__hstc", "__hsfp", "hsCtaTracking",
        "mkt_tok", "oly_anon_id", "oly_enc_id", "vero_id", "_openstat", "rb_clickid", "s_cid", "srsltid", "si",
        "ref_src", "ref_url", "spm", "scm", "epik", "pk_campaign", "pk_kwd", "piwik_campaign", "piwik_kwd",
    };

    static bool IsTracking(string name) =>
        Exact.Contains(name) || name.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("stm_", StringComparison.OrdinalIgnoreCase);

    /// <summary>L'adresse sans ses paramètres de pistage, ou null s'il n'y en a pas.</summary>
    public static string? StripTracking(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Query.Length < 2) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        // « si » ne sert au pistage que sur YouTube et Spotify (ailleurs ce peut être un vrai paramètre)
        bool siTracking = uri.Host.EndsWith("youtube.com") || uri.Host == "youtu.be" || uri.Host.EndsWith("spotify.com");

        var parts = uri.Query[1..].Split('&');
        var kept = new List<string>();
        bool removed = false;
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            var name = Uri.UnescapeDataString(part.Split('=')[0]);
            if (IsTracking(name) && (name != "si" || siTracking)) { removed = true; continue; }
            kept.Add(part);
        }
        if (!removed) return null;
        var builder = new UriBuilder(uri) { Query = string.Join("&", kept) };
        return builder.Uri.AbsoluteUri;
    }
}
