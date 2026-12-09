using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Plume;

/// <summary>
/// Connexion OAuth « application de bureau » : le navigateur par défaut de l'utilisateur affiche la page
/// de connexion du service (là où il est déjà connecté), puis renvoie le code vers un petit serveur local
/// (127.0.0.1) qui n'écoute que le temps de la connexion. PKCE : aucun secret n'est nécessaire côté Spotify.
/// </summary>
static class OAuthTools
{
    public static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    public static string RandomState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Query(IDictionary<string, string> parameters) =>
        string.Join("&", parameters.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));

    /// <summary>Écoute sur 127.0.0.1 (port 0 = un port libre au choix).</summary>
    public static TcpListener Listen(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch (SocketException)
        {
            throw new MusicException($"Le port {port} est déjà utilisé par un autre programme : ferme-le puis réessaie.");
        }
        return listener;
    }

    public static int PortOf(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    public static void OpenBrowser(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>Attend la redirection du service (code ou erreur). Abandon après 3 minutes.</summary>
    public static async Task<Dictionary<string, string>> WaitForCallbackAsync(
        TcpListener listener, string expectedState, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                var stream = client.GetStream();
                var buffer = new byte[8192];
                int n = await stream.ReadAsync(buffer, timeout.Token);
                var head = Encoding.ASCII.GetString(buffer, 0, n);

                // « GET /callback?code=…&state=… HTTP/1.1 »
                var parts = head.Split('\n')[0].Split(' ');
                var target = parts.Length > 1 ? parts[1] : "";
                int q = target.IndexOf('?');
                var args = q >= 0 ? ParseQuery(target[(q + 1)..]) : new Dictionary<string, string>();

                bool success = args.ContainsKey("code");
                bool relevant = success || args.ContainsKey("error");
                await ReplyAsync(stream, relevant, success, timeout.Token);
                if (!relevant) continue; // ex. favicon.ico demandé par le navigateur

                if (!args.TryGetValue("state", out var state) || state != expectedState)
                    throw new MusicException("Réponse de connexion invalide : recommence.");
                return args;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new MusicException("La connexion a pris trop de temps : réessaie.");
        }
    }

    static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>();
        var end = query.IndexOf(' ');
        if (end >= 0) query = query[..end];
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            var value = eq >= 0 ? pair[(eq + 1)..] : "";
            result[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }

    static async Task ReplyAsync(NetworkStream stream, bool relevant, bool success, CancellationToken ct)
    {
        var html = !relevant ? "" :
            "<!doctype html><meta charset=utf-8><title>Plume Music</title>" +
            "<body style=\"font-family:Segoe UI,sans-serif;background:#111;color:#eee;text-align:center;padding-top:20vh\">" +
            (success ? "<h2>Plume Music est connecté.</h2><p>Tu peux fermer cet onglet.</p>"
                     : "<h2>Connexion refusée.</h2><p>Tu peux fermer cet onglet et réessayer dans Plume.</p>") +
            "</body>";
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {(relevant ? "200 OK" : "404 Not Found")}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, ct);
        await stream.WriteAsync(body, ct);
    }
}
