using System.Diagnostics;
using System.IO;
using System.Text;

namespace Plume;

/// <summary>
/// L'ancienne version de Plume (moteur Edge WebView2) se déclarait auprès de Windows avec un paquet d'identité
/// (« Plume.Navigateur ») pour regrouper ses processus. Plume n'en a plus besoin : le paquet est retiré une fois,
/// sinon l'entrée « Plume » du menu Démarrer lancerait une version qui n'existe plus. Aucun droit administrateur.
/// </summary>
static class LegacyIdentity
{
    public static void RemoveOnce()
    {
        var s = App.Settings;
        if (s.IdentityRemoved || (s.IdentityFolder == "" && s.IdentityHash == "")) return;
        try
        {
            var script = "$ProgressPreference = 'SilentlyContinue'\nGet-AppxPackage -Name Plume.Navigateur | Remove-AppxPackage\n";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            {
                UseShellExecute = false, CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            process?.WaitForExit(60_000);
            s.IdentityRemoved = true;
            s.IdentityFolder = "";
            s.IdentityHash = "";
            s.Save();
        }
        catch { /* on réessaiera au prochain lancement */ }
    }
}
