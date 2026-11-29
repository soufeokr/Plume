using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Plume;

/// <summary>
/// Donne à Plume une identité d'application Windows grâce au petit paquet Plume-identity.msix
/// (voir Package/AppxManifest.xml). Avec cette identité, le Gestionnaire des tâches range les
/// processus WebView2 sous « Plume » au lieu d'un groupe séparé « Gestionnaire WebView2 ».
///
/// Windows n'accepte qu'un paquet signé par un certificat approuvé. Au premier lancement, Plume :
///   1. crée un certificat propre à ce PC et signe une copie du paquet avec ;
///   2. détruit la clé privée : ce certificat ne pourra jamais rien signer d'autre ;
///   3. fait approuver le certificat par Windows (une seule demande d'autorisation administrateur) ;
///   4. enregistre le paquet, qui pointe vers le dossier de Plume.exe (rien n'est copié).
/// L'identité s'applique à partir du lancement suivant. Si Plume change de dossier, le paquet
/// déjà signé est simplement réenregistré, sans nouvelle demande ; si le contenu du paquet change
/// (mise à jour du logo, par exemple), il est signé à nouveau. Dans les deux cas, l'ancien
/// enregistrement n'est remplacé qu'à la fermeture de Plume, car le retirer fermerait Plume.
///
/// Pour tout retirer : Get-AppxPackage Plume.Navigateur | Remove-AppxPackage, puis supprimer
/// le certificat « Plume – identité Windows » des Personnes autorisées (certlm.msc).
/// </summary>
public static class PackageIdentity
{
    const string PackageName = "Plume.Navigateur";
    // Doit être identique à l'éditeur du paquet (AppxManifest.xml) et de Plume.exe (app.manifest)
    const string Publisher = "CN=Plume";
    const string CertificateName = "Plume – identité Windows";
    public const string TrustArgument = "--plume-approuver-certificat";
    const int APPMODEL_ERROR_NO_PACKAGE = 15700;
    const int ERROR_CANCELLED = 1223;

    static string IdentityFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Plume", "identite");
    static string LogPath => Path.Combine(Settings.Folder, "identite.txt");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref int length, StringBuilder? fullName);

    /// <summary>Plume tourne-t-il avec son identité d'application ?</summary>
    public static bool HasIdentity
    {
        get
        {
            try
            {
                int length = 0;
                return GetCurrentPackageFullName(ref length, null) != APPMODEL_ERROR_NO_PACKAGE;
            }
            catch { return false; } // Windows trop ancien
        }
    }

    /// <summary>
    /// Lancé au démarrage. Ne fait rien si le paquet est absent (compilation sans SDK Windows), si
    /// l'autorisation a été refusée, ou si ce dossier et ce contenu de paquet ont déjà été traités
    /// (une seule tentative : en cas d'échec, on ne recommence pas à chaque lancement).
    /// </summary>
    public static void EnsureRegistered()
    {
        if (App.Settings.IdentityDeclined) return;

        var folder = AppContext.BaseDirectory.TrimEnd('\\');
        var template = Path.Combine(folder, "Plume-identity.msix");
        if (!File.Exists(template)) return;
        string templateHash;
        try { templateHash = ContentHash(template); } catch { return; }
        if (string.Equals(App.Settings.IdentityFolder, folder, StringComparison.OrdinalIgnoreCase)
            && App.Settings.IdentityHash == templateHash) return;
        App.Settings.IdentityFolder = folder;
        App.Settings.IdentityHash = templateHash;
        App.Settings.Save();

        // Paquet déjà enregistré (ancien dossier ou ancienne version) : le retirer fermerait Plume,
        // le remplacement attend donc que Plume soit fermé
        bool replace = HasIdentity;

        Task.Run(() =>
        {
            var log = new StringBuilder($"{DateTime.Now:g} – dossier : {folder}\n");
            try
            {
                var signed = Path.Combine(IdentityFolder, "Plume-identity.msix");
                var hashFile = Path.Combine(IdentityFolder, "modele.sha256");
                bool upToDate = File.Exists(signed) && File.Exists(hashFile) && File.ReadAllText(hashFile) == templateHash;

                if (!upToDate)
                {
                    Directory.CreateDirectory(IdentityFolder);
                    var cerPath = Path.Combine(IdentityFolder, "plume.cer");
                    SignWithNewCertificate(template, signed, cerPath);
                    log.AppendLine("Paquet signé avec un nouveau certificat (clé privée détruite).");

                    if (!AskWindowsToTrust(cerPath, viaPowerShell: replace, log))
                    {
                        File.Delete(signed); // à refaire la prochaine fois si l'autorisation est accordée
                        return;
                    }
                    File.WriteAllText(hashFile, templateHash);
                }

                if (replace) ScheduleRegistration(signed, folder, log);
                else Register(signed, folder, log);
            }
            catch (Exception ex)
            {
                log.AppendLine(ex.ToString());
            }
            finally
            {
                try { File.WriteAllText(LogPath, log.ToString()); } catch { }
            }
        });
    }

    /// <summary>
    /// Empreinte du manifeste et des images du paquet. Le fichier lui-même change à chaque compilation
    /// (dates, compression selon la version de MakeAppx) : seul ce contenu compte. Tant qu'il ne
    /// change pas, le paquet déjà signé reste valable et aucune autorisation n'est redemandée.
    /// </summary>
    static string ContentHash(string msix)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(msix);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in zip.Entries
                     .Where(e => e.FullName == "AppxManifest.xml" || e.FullName.StartsWith("Assets/"))
                     .OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(entry.FullName));
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            sha.AppendData(buffer.ToArray());
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    /// <summary>Crée un certificat jetable, signe une copie du paquet, puis oublie la clé privée.</summary>
    static void SignWithNewCertificate(string template, string signed, string cerPath)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(Publisher, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, false)); // signature de code
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var created = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(30));

        // L'API de signature de Windows a besoin d'une clé rattachée au certificat : on passe par un
        // PFX importé sans PersistKeySet, dont la clé est effacée quand le certificat est libéré
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        using (var withKey = new X509Certificate2(created.Export(X509ContentType.Pfx, password), password,
                                                   X509KeyStorageFlags.UserKeySet))
        {
            File.Copy(template, signed, overwrite: true);
            AppxSigner.Sign(signed, withKey);
        }
        File.WriteAllBytes(cerPath, created.Export(X509ContentType.Cert)); // partie publique seulement
    }

    /// <summary>
    /// Ajoute le certificat aux Personnes autorisées de l'ordinateur (une demande d'autorisation
    /// administrateur). D'habitude, Plume se relance lui-même en administrateur (la demande affiche
    /// « Plume »). Mais une fois le paquet enregistré, Windows refuse de lancer Plume.exe en
    /// administrateur (erreur 0x80073CF9) : on passe alors par Windows PowerShell, qui fait
    /// exactement les mêmes vérifications que TrustCertificate.
    /// </summary>
    static bool AskWindowsToTrust(string cerPath, bool viaPowerShell, StringBuilder log)
    {
        var psi = viaPowerShell
            ? new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(TrustScript(cerPath))))
            : new ProcessStartInfo(Environment.ProcessPath!, $"{TrustArgument} \"{cerPath}\"");
        psi.UseShellExecute = true;
        psi.Verb = "runas";
        psi.WindowStyle = ProcessWindowStyle.Hidden;
        try
        {
            using var helper = Process.Start(psi)!;
            helper.WaitForExit();
            if (helper.ExitCode == 0) { log.AppendLine("Certificat approuvé par Windows."); return true; }
            log.AppendLine($"Approbation du certificat impossible (code {helper.ExitCode}).");
            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            // Autorisation refusée : on ne redemandera pas (réglage IdentityDeclined)
            log.AppendLine("Autorisation administrateur refusée.");
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                App.Settings.IdentityDeclined = true;
                App.Settings.Save();
            });
            return false;
        }
        catch (Win32Exception ex)
        {
            log.AppendLine($"Demande d'autorisation impossible : {ex.Message} (code {ex.NativeErrorCode}).");
            return false;
        }
    }

    /// <summary>Équivalent PowerShell de TrustCertificate (mêmes garde-fous).</summary>
    static string TrustScript(string cerPath) =>
        "try {\n" +
        "$ErrorActionPreference = 'Stop'\n" +
        "$x = 'System.Security.Cryptography.X509Certificates'\n" +
        $"$c = New-Object \"$x.X509Certificate2\" -ArgumentList (,[IO.File]::ReadAllBytes({Quote(cerPath)}))\n" +
        "$codeSigning = @($c.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] } |\n" +
        "    ForEach-Object { $_.EnhancedKeyUsages } | Where-Object { $_.Value -eq '1.3.6.1.5.5.7.3.3' }).Count -gt 0\n" +
        $"if ($c.Subject -ne {Quote(Publisher)} -or $c.HasPrivateKey -or -not $codeSigning) {{ exit 2 }}\n" +
        $"$c.FriendlyName = {Quote(CertificateName)}\n" +
        "$s = New-Object \"$x.X509Store\" -ArgumentList ([System.Security.Cryptography.X509Certificates.StoreName]::TrustedPeople), ([System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)\n" +
        "$s.Open('ReadWrite')\n" +
        $"foreach ($o in @($s.Certificates | Where-Object {{ $_.Subject -eq {Quote(Publisher)} -and $_.FriendlyName -eq {Quote(CertificateName)} }})) {{ $s.Remove($o) }}\n" +
        "$s.Add($c)\n$s.Close()\nexit 0\n" +
        "} catch { exit 1 }\n";

    /// <summary>
    /// Partie exécutée en administrateur (Plume.exe relancé avec TrustArgument) :
    /// approuve le certificat « CN=Plume » créé par Plume, et remplace ceux des fois précédentes.
    /// </summary>
    public static int TrustCertificate(string cerPath)
    {
        try
        {
            var cert = new X509Certificate2(File.ReadAllBytes(cerPath));
            // Garde-fous : uniquement un certificat Plume, sans clé privée, pour la signature de code
            bool codeSigning = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                .Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.3"));
            if (cert.Subject != Publisher || cert.HasPrivateKey || !codeSigning) return 2;

            cert.FriendlyName = CertificateName;
            using var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            foreach (var old in store.Certificates.Where(c => c.Subject == Publisher && c.FriendlyName == CertificateName).ToList())
                store.Remove(old);
            store.Add(cert);
            return 0;
        }
        catch { return 1; }
    }

    static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    static string PowerShellCommand(string script) =>
        "powershell.exe -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand " +
        Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    /// <summary>Retire l'enregistrement précédent, puis enregistre le paquet pour ce dossier.</summary>
    static string RegistrationCommands(string signed, string folder) =>
        $"Get-AppxPackage -Name {PackageName} | Remove-AppxPackage\n" +
        $"Add-AppxPackage -Path {Quote(signed)} -ExternalLocation {Quote(folder)}\n";

    /// <summary>
    /// Remplacement d'un paquet déjà enregistré, une fois Plume fermé. Le script est lancé par WMI
    /// pour ne pas être un processus enfant de Plume : il n'hérite pas de l'identité du paquet et
    /// n'est donc pas fermé quand celui-ci est retiré.
    /// </summary>
    static void ScheduleRegistration(string signed, string folder, StringBuilder log)
    {
        log.AppendLine(RunPowerShell(LauncherScript(DeferredRegistrationScript(signed, folder)), out var errors)
            ? "Paquet à remplacer : ce sera fait à la fermeture de Plume, identité à jour au lancement suivant."
            : "Échec de la programmation du réenregistrement :\n" + errors);
    }

    /// <summary>Attend la fermeture de Plume, remplace le paquet et note le résultat dans identite.txt.</summary>
    static string DeferredRegistrationScript(string signed, string folder) =>
        "$ProgressPreference = 'SilentlyContinue'\n" +
        "Wait-Process -Name Plume -ErrorAction SilentlyContinue\n" +
        "try {\n$ErrorActionPreference = 'Stop'\n" +
        RegistrationCommands(signed, folder) +
        "$m = 'Paquet réenregistré : identité active au prochain lancement de Plume.'\n" +
        "} catch { $m = 'Échec du réenregistrement : ' + $_ }\n" +
        $"Add-Content -LiteralPath {Quote(LogPath)} -Encoding UTF8 -Value ((Get-Date -Format g) + ' – ' + $m)\n";

    /// <summary>Lance un script par WMI, sans fenêtre, hors de l'arborescence de processus de Plume.</summary>
    static string LauncherScript(string script) =>
        "$ErrorActionPreference = 'Stop'\n" +
        "$si = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }\n" +
        $"$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{{ CommandLine = {Quote(PowerShellCommand(script))}; ProcessStartupInformation = $si }}\n" +
        "if ($r.ReturnValue -ne 0) { throw ('Win32_Process.Create : ' + $r.ReturnValue) }\n";

    /// <summary>Première fois : enregistre tout de suite le paquet signé (Plume n'a pas encore d'identité).</summary>
    static void Register(string signed, string folder, StringBuilder log)
    {
        var script =
            "$ErrorActionPreference = 'Stop'\n" +
            // Sinon PowerShell écrit sa barre de progression sur la sortie d'erreur
            "$ProgressPreference = 'SilentlyContinue'\n" +
            RegistrationCommands(signed, folder);
        log.AppendLine(RunPowerShell(script, out var errors)
            ? "Paquet enregistré : identité active au prochain lancement de Plume."
            : "Échec de l'enregistrement :\n" + errors);
    }

    static bool RunPowerShell(string script, out string errors)
    {
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        errors = process.StandardError.ReadToEnd();
        process.WaitForExit(120_000);
        _ = output.Result;
        return process.ExitCode == 0;
    }
}
