using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace Plume;

/// <summary>Une page visitée.</summary>
public class HistoryEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime Time { get; set; }
}

/// <summary>
/// Historique de navigation de Plume (%AppData%\Plume\history.json), pour le panneau Historique (Ctrl+H) et
/// Fake My History. Jamais d'onglet privé ; effacé avec les données de navigation.
/// </summary>
public static class HistoryStore
{
    const int Max = 5000;
    static string FilePath => Path.Combine(Settings.Folder, "history.json");
    static List<HistoryEntry>? _items;
    static bool _dirty;
    static DispatcherTimer? _saveTimer;
    public static event Action? Changed;

    public static List<HistoryEntry> Items
    {
        get
        {
            if (_items != null) return _items;
            try { _items = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(FilePath)) : null; } catch { }
            return _items ??= new();
        }
    }

    public static void Add(string url, string title)
    {
        if (!App.Settings.KeepHistory || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        var items = Items;
        // Même page rechargée juste après : on ne double pas l'entrée
        if (items.Count > 0 && items[^1].Url == url && (DateTime.Now - items[^1].Time).TotalMinutes < 5)
        {
            items[^1].Time = DateTime.Now;
            if (title != "") items[^1].Title = title;
        }
        else items.Add(new HistoryEntry { Url = url, Title = title, Time = DateTime.Now });
        if (items.Count > Max) items.RemoveRange(0, items.Count - Max);
        Touch();
    }

    /// <summary>Le titre arrive souvent après le début du chargement.</summary>
    public static void UpdateTitle(string url, string title)
    {
        if (_items == null || _items.Count == 0 || title == "" || title == "Sans titre") return;
        for (int i = _items.Count - 1; i >= Math.Max(0, _items.Count - 8); i--)
            if (_items[i].Url == url)
            {
                if (_items[i].Title == title) return;
                _items[i].Title = title;
                Touch();
                return;
            }
    }

    public static void Remove(HistoryEntry entry)
    {
        Items.Remove(entry);
        Touch();
    }

    /// <summary>Efface tout (since = null) ou seulement ce qui est plus récent que la date donnée.</summary>
    public static void Clear(DateTime? since = null)
    {
        if (since == null) Items.Clear();
        else Items.RemoveAll(e => e.Time >= since.Value);
        Touch();
        Save();
    }

    static void Touch()
    {
        _dirty = true;
        Changed?.Invoke();
        if (_saveTimer == null && System.Windows.Application.Current != null)
            _saveTimer = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => Save(),
                System.Windows.Application.Current.Dispatcher);
    }

    public static void Save()
    {
        if (!_dirty || _items == null) return;
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_items));
            _dirty = false;
        }
        catch { }
    }

    // ───────── Fake My History ─────────

    static readonly (string Title, string Url)[] Wholesome =
    {
        ("Comment faire pousser du basilic sur son balcon", "https://fr.wikipedia.org/wiki/Basilic_(plante)"),
        ("Loutre de mer — Wikipédia", "https://fr.wikipedia.org/wiki/Loutre_de_mer"),
        ("Soupe de légumes maison : recette facile", "https://fr.wikibooks.org/wiki/Livre_de_cuisine/Soupe_de_l%C3%A9gumes"),
        ("Apprendre l'espagnol en 10 minutes par jour", "https://www.duolingo.com/"),
        ("Khan Academy : les fractions", "https://fr.khanacademy.org/math"),
        ("Visite virtuelle du musée du Louvre", "https://www.louvre.fr/"),
        ("Méditation guidée de 5 minutes", "https://fr.wikipedia.org/wiki/M%C3%A9ditation"),
        ("Plier une grue en origami", "https://fr.wikipedia.org/wiki/Orizuru"),
        ("Devenir bénévole près de chez moi", "https://www.jeveuxaider.gouv.fr/"),
        ("Comment écrire une lettre de remerciement", "https://fr.wikihow.com/"),
        ("Chaton — Wikipédia", "https://fr.wikipedia.org/wiki/Chaton"),
        ("Les bienfaits de la marche quotidienne", "https://fr.wikipedia.org/wiki/Marche_(activit%C3%A9)"),
        ("Tricot pour débutants : le point mousse", "https://fr.wikipedia.org/wiki/Tricot"),
        ("Observer les étoiles sans télescope", "https://fr.wikipedia.org/wiki/Astronomie_amateur"),
        ("Recette du pain maison", "https://fr.wikibooks.org/wiki/Livre_de_cuisine/Pain"),
        ("Réviser ses tables de multiplication", "https://fr.khanacademy.org/"),
        ("Planter un arbre : la bonne saison", "https://fr.wikipedia.org/wiki/Plantation_(agriculture)"),
        ("Documentaire : la migration des oiseaux", "https://fr.wikipedia.org/wiki/Migration_des_oiseaux"),
        ("Recycler ses bocaux en verre", "https://fr.wikipedia.org/wiki/Recyclage_du_verre"),
        ("Apprendre à jouer du ukulélé", "https://fr.wikipedia.org/wiki/Ukul%C3%A9l%C3%A9"),
    };

    /// <summary>« Redeem my soul » : l'historique est remplacé par un historique sage et inventé, sur les 14 derniers jours.</summary>
    public static void Fake()
    {
        var rnd = new Random();
        var items = new List<HistoryEntry>();
        var start = DateTime.Now.AddDays(-14);
        int count = 45 + rnd.Next(25);
        for (int i = 0; i < count; i++)
        {
            var (title, url) = Wholesome[rnd.Next(Wholesome.Length)];
            items.Add(new HistoryEntry { Title = title, Url = url, Time = start.AddMinutes(rnd.Next(14 * 24 * 60)) });
        }
        _items = items.OrderBy(e => e.Time).ToList();
        _dirty = true;
        Save();
        Changed?.Invoke();
    }
}
