using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>Morceau de JSON déjà écrit (UTF-8), recopié tel quel dans une réponse.</summary>
[JsonConverter(typeof(RawJsonConverter))]
public sealed record RawJson(ReadOnlyMemory<byte> Utf8);

public sealed class RawJsonConverter : JsonConverter<RawJson>
{
    public override RawJson Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
    public override void Write(Utf8JsonWriter writer, RawJson value, JsonSerializerOptions options) => writer.WriteRawValue(value.Utf8.Span, skipInputValidation: true);
}

public static partial class ExtensionHost
{
    /// <summary>
    /// chrome.storage : un fichier JSON par extension. Chaque valeur est gardée telle quelle (JSON en UTF-8), jamais comme un
    /// arbre d'objets : uBlock Origin y range près de 30 Mo de listes compilées. Le fichier est lu et écrit hors du fil de
    /// l'interface ; avant, chaque enregistrement réécrivait ces 30 Mo en figeant Plume une fraction de seconde.
    /// </summary>
    static class Storage
    {
        sealed class Root
        {
            public Dictionary<string, byte[]> Local = new(), Sync = new();
            /// <summary>Le fichier existe mais n'a pas pu être lu : il n'est pas écrasé sans copie de secours.</summary>
            public volatile bool Damaged;
        }

        static readonly ConcurrentDictionary<string, Lazy<Root>> Roots = new();
        static readonly Dictionary<string, Dictionary<string, byte[]>> Session = new();
        static string FileOf(string ext) => Path.Combine(Settings.Folder, "extdata", ext + ".json");

        static Root RootOf(string ext) => Roots.GetOrAdd(ext, e => new Lazy<Root>(() => Load(FileOf(e)))).Value;

        /// <summary>Lit d'avance, hors du fil de l'interface, les données des extensions qui vont démarrer.</summary>
        public static void Preload(IEnumerable<string> ids)
        {
            foreach (var id in ids.ToList()) _ = Task.Run(() => { try { RootOf(id); } catch { } });
        }

        static Root Load(string file)
        {
            var root = new Root();
            if (!File.Exists(file)) return root;
            try
            {
                using var stream = Open(file);
                using var doc = JsonDocument.Parse(stream);
                void Read(string name, Dictionary<string, byte[]> into)
                {
                    if (!doc.RootElement.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Object) return;
                    foreach (var p in a.EnumerateObject()) into[p.Name] = Raw(p.Value);
                }
                Read("local", root.Local);
                Read("sync", root.Sync);
            }
            catch (Exception ex)
            {
                root.Damaged = true;
                ChromeExtensions.Log($"Données d'extension illisibles ({Path.GetFileName(file)}) : {ex.Message}");
            }
            return root;
        }

        /// <summary>Fichier occupé un instant (antivirus, sauvegarde) : on insiste, plutôt que de démarrer sans les données de l'extension.</summary>
        static FileStream Open(string file)
        {
            for (int i = 0; ; i++)
            {
                try { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
                catch (Exception ex) when (i < 15 && ex is IOException and not FileNotFoundException or UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }

        // ───────── Grosses valeurs compressées ─────────
        // uBlock Origin relit ses listes compilées au démarrage, puis presque jamais : inutile d'en garder 30 Mo en clair.
        // Valeur compressée : un octet 0 (jamais au début d'un JSON), la taille d'origine sur 4 octets, puis les données.

        const int PackFrom = 64 * 1024;

        static bool Packed(byte[] v) => v.Length > 5 && v[0] == 0;
        static int Size(byte[] v) => Packed(v) ? BitConverter.ToInt32(v, 1) : v.Length;

        static byte[] Plain(byte[] v)
        {
            if (!Packed(v)) return v;
            var plain = new byte[Size(v)];
            using var z = new System.IO.Compression.DeflateStream(new MemoryStream(v, 5, v.Length - 5), System.IO.Compression.CompressionMode.Decompress);
            z.ReadExactly(plain);
            return plain;
        }

        static byte[]? Pack(byte[] v)
        {
            using var into = new MemoryStream(v.Length / 3);
            into.WriteByte(0);
            into.Write(BitConverter.GetBytes(v.Length));
            using (var z = new System.IO.Compression.DeflateStream(into, System.IO.Compression.CompressionLevel.Fastest, true)) z.Write(v);
            return into.Length < v.Length * 0.8 ? into.ToArray() : null;
        }

        /// <summary>Valeurs déjà essayées, qui ne se compressent pas.</summary>
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], object> Dense = new();

        /// <summary>Compresse les grosses valeurs, hors du fil de l'interface ; une valeur changée entre-temps est laissée.</summary>
        public static async Task PackAsync()
        {
            foreach (var root in Roots.Values.Where(r => r.IsValueCreated).Select(r => r.Value).ToList())
                foreach (var area in new[] { root.Local, root.Sync })
                    foreach (var (key, value) in area.Where(p => p.Value.Length >= PackFrom && !Packed(p.Value) && !Dense.TryGetValue(p.Value, out _)).ToList())
                    {
                        var small = await Task.Run(() => Pack(value));
                        if (small == null) { Dense.TryAdd(value, key); continue; }
                        if (area.TryGetValue(key, out var now) && ReferenceEquals(now, value)) area[key] = small;
                    }
        }

        static byte[] Raw(JsonElement e) => Encoding.UTF8.GetBytes(e.GetRawText());

        static Dictionary<string, byte[]> Area(string ext, string area)
        {
            if (area == "session")
            {
                if (!Session.TryGetValue(ext, out var s)) Session[ext] = s = new();
                return s;
            }
            var root = RootOf(ext);
            return area == "sync" ? root.Sync : root.Local;
        }

        // ───────── Écriture sur le disque ─────────

        /// <summary>Extensions à enregistrer, et depuis quand.</summary>
        static readonly Dictionary<string, DateTime> Dirty = new();
        static readonly Dictionary<string, (DateTime At, long Size)> LastSave = new();
        static long _version;
        static System.Windows.Threading.DispatcherTimer? _saveTimer;
        /// <summary>Travail sur les fichiers : peut durer (gros fichier, antivirus), donc jamais attendu par le fil de l'interface en marche normale.</summary>
        static readonly object WriteLock = new();

        /// <summary>Écriture regroupée : au plus une fois par seconde et par extension ; toutes les 15 s si le fichier est gros (plus de 2 Mo).</summary>
        static void Save(string ext)
        {
            Dirty.TryAdd(ext, DateTime.UtcNow);
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _saveTimer.Tick += (_, _) => Flush();
                if (Application.Current != null) Application.Current.Exit += (_, _) => FlushAll();
            }
            if (!_saveTimer.IsEnabled) _saveTimer.Start();
        }

        /// <summary>Écritures lancées et pas encore sur le disque (version demandée). Verrou à elle seule, toujours très court.</summary>
        static readonly Dictionary<string, long> Pending = new();

        /// <summary>Écrit les fichiers en attente, hors du fil de l'interface.</summary>
        static void Flush()
        {
            var now = DateTime.UtcNow;
            foreach (var ext in Dirty.Keys.ToList())
            {
                if (LastSave.TryGetValue(ext, out var last) && last.Size > 2_000_000 && now - last.At < TimeSpan.FromSeconds(15)) continue;
                Dirty.Remove(ext);
                var write = Prepare(ext);
                _ = Task.Run(() =>
                {
                    // Raté (fichier verrouillé par un antivirus…) : redemandé, au lieu d'être oublié
                    if (!write()) Engine.OnUi(() => { if (Roots.ContainsKey(ext)) Save(ext); });
                });
            }
            if (Dirty.Count == 0) _saveTimer?.Stop();
        }

        /// <summary>
        /// Fermeture de Plume : tout ce qui n'est pas sur le disque y va maintenant, y compris une écriture déjà lancée mais pas
        /// finie (le processus s'arrêterait avant elle).
        /// </summary>
        public static void FlushAll()
        {
            List<string> unfinished;
            lock (Pending) unfinished = Pending.Keys.ToList();
            foreach (var ext in Dirty.Keys.Concat(unfinished).Distinct().ToList())
            {
                if (!Roots.ContainsKey(ext)) continue;
                var write = Prepare(ext);
                for (int i = 0; i < 4 && !write(); i++) Thread.Sleep(150);
            }
            Dirty.Clear();
        }

        /// <summary>Copie l'état actuel (fil de l'interface) ; la fonction rendue l'écrit (tout fil) et dit si c'est fait.</summary>
        static Func<bool> Prepare(string ext)
        {
            var root = RootOf(ext);
            // Copies légères : les valeurs ne changent jamais, elles sont remplacées
            var local = new Dictionary<string, byte[]>(root.Local);
            var synced = new Dictionary<string, byte[]>(root.Sync);
            LastSave[ext] = (DateTime.UtcNow, local.Values.Sum(v => (long)Size(v)) + synced.Values.Sum(v => (long)Size(v)));
            var file = FileOf(ext);
            long version = ++_version;
            lock (Pending) Pending[ext] = version;
            return () =>
            {
                lock (WriteLock)
                {
                    // Une écriture plus récente est passée, ou l'extension a été retirée entre-temps
                    lock (Pending) if (!Pending.TryGetValue(ext, out var wanted) || wanted > version) return true;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        // Fichier d'origine illisible : jamais remplacé sans en avoir gardé une copie
                        if (root.Damaged && File.Exists(file))
                        {
                            File.Copy(file, file + ".illisible-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
                        }
                        root.Damaged = false;
                        var tmp = file + ".tmp";
                        using (var stream = File.Create(tmp))
                        using (var w = new Utf8JsonWriter(stream))
                        {
                            w.WriteStartObject();
                            foreach (var (name, values) in new[] { ("local", local), ("sync", synced) })
                            {
                                w.WriteStartObject(name);
                                foreach (var (k, v) in values)
                                {
                                    w.WritePropertyName(k);
                                    w.WriteRawValue(Plain(v), skipInputValidation: true);
                                    if (w.BytesPending > 1 << 20) w.Flush();
                                }
                                w.WriteEndObject();
                            }
                            w.WriteEndObject();
                        }
                        File.Move(tmp, file, true);
                        // Une demande plus récente, arrivée pendant l'écriture, reste à faire
                        lock (Pending) if (Pending.TryGetValue(ext, out var last) && last == version) Pending.Remove(ext);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        ChromeExtensions.Log($"Données de {ext} non enregistrées, nouvel essai : {ex.Message}");
                        return false;
                    }
                }
            };
        }

        // ───────── Écouteurs de chrome.storage.onChanged ─────────

        /// <summary>Parties de l'extension qui écoutent storage.onChanged (inscrites par l'API au premier écouteur).</summary>
        static readonly Dictionary<(ChromiumWebBrowser Browser, int Context, string Frame), Endpoint> Watchers = new();

        public static void Watch(Endpoint me, IFrame? frame)
        {
            string fid = "";
            try { if (frame is { IsValid: true }) fid = frame.Identifier ?? ""; } catch { }
            if (Watchers.Count > 2000) Prune();
            Watchers[(me.Browser, me.Context, fid + "|" + me.Ext)] = me;
        }

        static void Prune()
        {
            foreach (var (k, ep) in Watchers.ToList())
            {
                bool dead = ep.Browser.IsDisposed || (ep.Frame != null && !ep.Frame.IsValid) ||
                            (ep.Context != 0 && ep.Tab != null && !(IsoContexts.TryGetValue((ep.Tab.ExtId, ep.Ext), out var set) && set.Contains(ep.Context)));
                if (dead) Watchers.Remove(k);
            }
        }

        // ───────── Opérations ─────────

        static IEnumerable<string> Names(JsonElement keys) => keys.ValueKind switch
        {
            JsonValueKind.String => new[] { keys.GetString()! },
            JsonValueKind.Array => keys.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!),
            _ => Array.Empty<string>(),
        };

        /// <summary>storage.*.getBytesInUse : taille JSON des valeurs (toutes, ou celles des clés demandées).</summary>
        public static long Bytes(string ext, string area, JsonElement keys)
        {
            var a = Area(ext, area);
            long total = 0;
            foreach (var k in keys.ValueKind is JsonValueKind.String or JsonValueKind.Array ? Names(keys) : a.Keys)
                if (a.TryGetValue(k, out var v)) total += Encoding.UTF8.GetByteCount(k) + Size(v);
            return total;
        }

        static RawJson Object(IEnumerable<(string Key, byte[] Value)> items)
        {
            var buffer = new ArrayBufferWriter<byte>(1024);
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                foreach (var (k, v) in items) { w.WritePropertyName(k); w.WriteRawValue(Plain(v), skipInputValidation: true); }
                w.WriteEndObject();
            }
            return new RawJson(buffer.WrittenMemory);
        }

        /// <summary>Valeurs demandées (une clé, une liste, un objet de valeurs par défaut, ou tout). Seules les références sont prises ici ; voir <see cref="Reply"/>.</summary>
        static List<(string Key, byte[] Value)> Find(string ext, string area, JsonElement keys)
        {
            var a = Area(ext, area);
            var result = new List<(string, byte[])>();
            switch (keys.ValueKind)
            {
                case JsonValueKind.Undefined:
                case JsonValueKind.Null:
                    foreach (var (k, v) in a) result.Add((k, v));
                    break;
                case JsonValueKind.Object:
                    foreach (var p in keys.EnumerateObject()) result.Add((p.Name, a.TryGetValue(p.Name, out var v) ? v : Raw(p.Value)));
                    break;
                default:
                    foreach (var k in Names(keys).Distinct()) if (a.TryGetValue(k, out var v)) result.Add((k, v));
                    break;
            }
            return result;
        }

        /// <summary>Répond à storage.get ; une grosse réponse (listes de filtres) est écrite et envoyée hors du fil de l'interface.</summary>
        public static void Reply(Endpoint me, long cb, string ext, string area, JsonElement keys)
        {
            var found = Find(ext, area, keys);
            object Payload() => new { k = "res", cb, value = (object)Object(found) };
            if (found.Sum(x => (long)Size(x.Value)) > 100_000) me.SendLarge(Payload); else me.Send(Payload());
        }

        public static void Set(string ext, string area, JsonElement items)
        {
            if (items.ValueKind != JsonValueKind.Object) return;
            var a = Area(ext, area);
            // Personne n'écoute : inutile de préparer les anciennes et nouvelles valeurs
            bool track = Watchers.Values.Any(w => w.Ext == ext) || Sleeper(ext, area);
            var changes = new List<(string, byte[]?, byte[]?)>();
            bool any = false;
            foreach (var p in items.EnumerateObject())
            {
                var value = Raw(p.Value);
                a.TryGetValue(p.Name, out var old);
                // Comme Chrome : valeur identique, pas d'évènement. Sinon une extension qui réécrit dans son onChanged
                // (Adobe Acrobat) tourne en boucle : des milliers d'écritures et de messages, jusqu'au plantage de Plume
                if (old != null && Size(old) == value.Length && Plain(old).AsSpan().SequenceEqual(value)) continue;
                a[p.Name] = value;
                any = true;
                if (track) changes.Add((p.Name, old, value));
            }
            Done(ext, area, changes, any);
        }

        public static void Remove(string ext, string area, JsonElement keys)
        {
            var a = Area(ext, area);
            var changes = new List<(string, byte[]?, byte[]?)>();
            foreach (var k in Names(keys).ToList())
                if (a.Remove(k, out var old)) changes.Add((k, old, null));
            Done(ext, area, changes, changes.Count > 0);
        }

        public static void Clear(string ext, string area)
        {
            var a = Area(ext, area);
            var changes = a.Select(p => (p.Key, (byte[]?)p.Value, (byte[]?)null)).ToList();
            a.Clear();
            Done(ext, area, changes, changes.Count > 0);
        }

        /// <summary>L'arrière-plan endormi (ou en cours de réveil) écoute les changements de cette zone.</summary>
        static bool Sleeper(string ext, string area) => Listens(ext, "storage.onChanged") || Listens(ext, "storage." + area + ".onChanged");

        static void Done(string ext, string area, List<(string Key, byte[]? Old, byte[]? New)> changes, bool changed)
        {
            if (changed && area != "session") Save(ext);
            if (changes.Count == 0) return;
            // Seules les parties de l'extension qui écoutent l'apprennent (pages, popup, cadres, mondes isolés des onglets) :
            // les changements peuvent peser plusieurs Mo (listes de filtres de uBlock Origin)
            Prune();
            var targets = Watchers.Values.Where(w => w.Ext == ext).ToList();
            if (Sleeper(ext, area) && (BackgroundFor(ext, "storage.onChanged") ?? BackgroundFor(ext, "storage." + area + ".onChanged")) is { } woken)
            {
                targets.RemoveAll(t => t.Browser == woken);
                targets.Add(new Endpoint(woken, null, ext, "bg", null));
            }
            if (targets.Count == 0) return;
            var json = Object(changes.Select(c => (c.Key, Object(
                new[] { ("newValue", c.New), ("oldValue", c.Old) }.Where(x => x.Item2 != null).Select(x => (x.Item1, x.Item2!))).Utf8.ToArray())));
            foreach (var ep in targets)
            {
                ep.Send(new { k = "event", ext, name = "storage.onChanged", args = new object[] { json, area } });
                ep.Send(new { k = "event", ext, name = "storage." + area + ".onChanged", args = new object[] { json } });
            }
        }

        /// <summary>Banc de test : anciennes données relues, fichier verrouillé, fermeture en pleine écriture, fichier abîmé, retrait. Renvoie les défauts.</summary>
        public static async Task<List<string>> SelfTestAsync()
        {
            var bad = new List<string>();
            const string id = "plume-selftest";
            var file = FileOf(id);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            void Restart() { Roots.TryRemove(id, out _); Session.Remove(id); }
            string Value(string key) => Area(id, "local").TryGetValue(key, out var v) ? Encoding.UTF8.GetString(Plain(v)) : "absent";
            static JsonElement J(string json) { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); }
            // Écrit par une ancienne version de Plume
            File.WriteAllText(file, "{\"local\":{\"a\":{\"x\":[1,2.50,\"é \\u003c\"]},\"b\":\"texte\"},\"sync\":{\"c\":true}}");
            Restart();
            if (Value("a") != "{\"x\":[1,2.50,\"é \\u003c\"]}" || Value("b") != "\"texte\"" || !Area(id, "sync").ContainsKey("c")) bad.Add("ancien fichier mal relu : " + Value("a"));
            // Fichier verrouillé pendant l'enregistrement : réessayé
            Set(id, "local", J("{\"b\":\"nouveau\",\"gros\":\"" + new string('z', 3_000_000) + "\"}"));
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) await Task.Delay(2500);
            await Task.Delay(17_000);
            Restart();
            if (Value("b") != "\"nouveau\"" || Value("a") == "absent") bad.Add("enregistrement perdu quand le fichier était verrouillé");
            // Gros fichier en cours d'écriture ailleurs : l'interface n'attend pas
            var held = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            var slow = Task.Run(() => { lock (WriteLock) { held.Set(); release.Wait(5000); } });
            held.Wait();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Set(id, "local", J("{\"b\":\"entre-temps\"}"));
            LastSave.Remove(id);
            Flush();
            if (clock.ElapsedMilliseconds > 1000) bad.Add($"interface bloquée {clock.ElapsedMilliseconds} ms par une écriture en cours");
            release.Set();
            await slow;
            // Grosses valeurs compressées : relues, réécrites et comparées à l'identique
            var big = "\"" + string.Concat(Enumerable.Range(0, 30_000).Select(i => "é ligne " + i + ";")) + "\"";
            Set(id, "local", J("{\"liste\":" + big + "}"));
            await PackAsync();
            var packed = Area(id, "local")["liste"];
            if (!Packed(packed) || packed.Length * 2 > Size(packed)) bad.Add("grosse valeur non compressée");
            Set(id, "local", J("{\"liste\":" + big + "}"));
            if (!ReferenceEquals(packed, Area(id, "local")["liste"])) bad.Add("valeur identique vue comme un changement");
            FlushAll();
            Restart();
            if (Value("liste") != big) bad.Add("grosse valeur abîmée par la compression");
            // Fermeture juste après une modification, écriture déjà lancée
            Set(id, "local", J("{\"b\":\"dernier\"}"));
            LastSave.Remove(id);
            Flush();
            FlushAll();
            Restart();
            if (Value("b") != "\"dernier\"") bad.Add("modification perdue à la fermeture : " + Value("b"));
            // Fichier abîmé : gardé de côté avant d'être remplacé
            FlushAll();
            File.WriteAllText(file, "{\"local\":{\"b\":");
            Restart();
            Set(id, "local", J("{\"n\":1}"));
            FlushAll();
            var copies = Directory.GetFiles(Path.GetDirectoryName(file)!, id + ".json.illisible-*");
            if (copies.Length != 1 || File.ReadAllText(copies[0]) != "{\"local\":{\"b\":") bad.Add("fichier abîmé remplacé sans copie");
            Restart();
            if (Value("n") != "1") bad.Add("données non enregistrées après un fichier abîmé");
            // Retrait pendant une écriture : rien ne revient
            Set(id, "local", J("{\"secret\":1}"));
            LastSave.Remove(id);
            Flush();
            OnUninstalled(id);
            await Task.Delay(1500);
            if (Directory.GetFiles(Path.GetDirectoryName(file)!, id + ".*").Length > 0) bad.Add("données encore là après le retrait de l'extension");
            return bad;
        }

        /// <summary>Extension retirée : ses données gardées en mémoire partent.</summary>
        public static void Forget(string ext)
        {
            Dirty.Remove(ext);
            Session.Remove(ext);
            Roots.TryRemove(ext, out _);
            // Une écriture en file ne doit pas recréer le fichier après son effacement
            lock (Pending) Pending.Remove(ext);
            lock (WriteLock) { } // écriture déjà commencée : finie avant l'effacement du fichier
        }
    }
}
