using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Bloqueur de pubs YouTube. Le blocage par domaine ne suffit pas : YouTube sert ses pubs
/// depuis ses propres serveurs. On injecte donc un script (youtube-adblock.js) au début de chaque page.
/// </summary>
public static class YouTubeAdBlock
{
    static readonly string Template = LoadTemplate();

    static string LoadTemplate()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Plume.youtube-adblock.js");
        if (s == null) return "";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Le script, avec les réglages actuels du bloqueur.</summary>
    static string BuildScript()
    {
        var config = JsonSerializer.Serialize(new
        {
            enabled = App.Settings.AdBlock,
            whitelist = App.Settings.AdBlockWhitelist,
        });
        return Template.Replace("/*PLUME_CONFIG*/{}", config);
    }

    /// <summary>
    /// Installe le script dans une vue web, en remplaçant la version précédente si elle existe.
    /// S'applique aux pages chargées ensuite. Renvoie l'identifiant à garder pour la prochaine mise à jour.
    /// </summary>
    public static async Task<string?> RegisterAsync(CoreWebView2 core, string? previousId)
    {
        if (Template.Length == 0) return null;
        try
        {
            if (previousId != null) core.RemoveScriptToExecuteOnDocumentCreated(previousId);
            return await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildScript());
        }
        catch
        {
            return null;
        }
    }
}
