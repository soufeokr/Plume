using System.Text.Json;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Filtres d'apparence du bloqueur : une fois la page chargée, Plume relève les classes et les
/// identifiants présents, puis ajoute une feuille de style qui masque les emplacements de pub
/// correspondants (« ##.pub-banner »…). Seuls les filtres utiles à la page sont envoyés, comme
/// le fait uBlock Origin, pour ne pas alourdir chaque page avec des milliers de règles.
/// Deux passages de plus (après 2 et 6 secondes) rattrapent les pubs ajoutées après coup.
/// </summary>
public partial class BrowserTab
{
    // Navigation en cours : les passages d'une page quittée sont abandonnés
    int _navigation;

    // Identifiant de la feuille de style, différent à chaque lancement (plus dur à repérer pour un site)
    static readonly string StyleId = "s" + Guid.NewGuid().ToString("N")[..10];

    const string CollectScript = """
        (() => {
          const c = new Set(), i = new Set();
          for (const el of document.querySelectorAll('[class],[id]')) {
            if (el.id) i.add(el.id);
            if (el.classList) for (const x of el.classList) c.add(x);
            if (c.size + i.size > 30000) break;
          }
          return { c: [...c], i: [...i] };
        })()
        """;

    async Task ApplyCosmeticAsync(ChromiumWebBrowser page)
    {
        int navigation = _navigation;
        string last = "";
        for (int pass = 0; pass < 3; pass++)
        {
            if (pass > 0) await Task.Delay(pass == 1 ? 2000 : 6000);
            if (navigation != _navigation || Browser != page) return;
            if (!App.Settings.AdBlock || (!IsPrivate && AdBlocker.Delegated)) return;

            var source = RawUrl;
            var host = TryHost(source);
            if (host == null || IsInternalUrl(source) || AdBlocker.IsWhitelisted(host)) return;
            if (!source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;

            try
            {
                var classes = new List<string>();
                var ids = new List<string>();
                var raw = await Engine.EvalJsonAsync(page, CollectScript);
                if (raw == "") return;
                using (var doc = JsonDocument.Parse(raw))
                {
                    // Réponse de la page : on n'en garde que des noms courts
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                    if (doc.RootElement.TryGetProperty("c", out var c) && c.ValueKind == JsonValueKind.Array)
                        foreach (var x in c.EnumerateArray()) if (x.GetString() is { Length: > 0 and < 100 } s) classes.Add(s);
                    if (doc.RootElement.TryGetProperty("i", out var i) && i.ValueKind == JsonValueKind.Array)
                        foreach (var x in i.EnumerateArray()) if (x.GetString() is { Length: > 0 and < 100 } s) ids.Add(s);
                }
                if (navigation != _navigation) return;

                var css = AdBlocker.CosmeticCss(host, classes, ids);
                if (css == last) continue;
                last = css;
                var script = $$"""
                    (() => {
                      let s = document.getElementById({{JsonSerializer.Serialize(StyleId)}});
                      if (!s) {
                        s = document.createElement('style');
                        s.id = {{JsonSerializer.Serialize(StyleId)}};
                        (document.head || document.documentElement).appendChild(s);
                      }
                      s.textContent = {{JsonSerializer.Serialize(css)}};
                    })()
                    """;
                Engine.Run(page, script);
            }
            catch { return; } // page fermée ou quittée entre-temps
        }
    }
}
