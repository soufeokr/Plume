using System.IO;
using System.Reflection;
using System.Text.Json;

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

    /// <summary>Le script à installer au début de chaque page (vide s'il est introuvable).</summary>
    public static string Script() => Template.Length == 0 ? "" : BuildScript();
}
