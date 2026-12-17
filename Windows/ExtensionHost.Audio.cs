using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CefSharp;
using CefSharp.Structs;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// chrome.tabCapture avec le vrai son de l'onglet (Shazam…) : le moteur (CEF, IAudioHandler) livre le son mixé de
/// toute la page — lecteurs, Web Audio, cadres. Comme Chrome pendant une capture, le moteur coupe alors la sortie de
/// l'onglet ; Plume joue lui-même ce son (waveOut) tant que l'extension ne le rejoue pas, si bien que l'utilisateur
/// l'entend toujours, pendant et après la capture.
///
/// Le moteur ne démarre une capture qu'au moment où l'onglet devient audible. Si l'onglet joue déjà, Plume coupe
/// brièvement (≈0,6 s) ses lecteurs et contextes audio pour provoquer ce passage. Sans résultat, le relais par la page
/// (CaptureStartScript, lecteurs &lt;audio&gt;/&lt;video&gt; seulement) prend le relais.
/// </summary>
public static partial class ExtensionHost
{
    const int CapRate = 48000;

    /// <summary>Son d'un onglet, reçu du moteur. Appelé sur le fil audio du moteur.</summary>
    sealed class TabAudio : IAudioHandler
    {
        public readonly BrowserTab Tab;
        public TabAudio(BrowserTab tab) => Tab = tab;
        /// <summary>Une extension capture (ou attend de capturer) cet onglet.</summary>
        public volatile bool Wanted;
        public volatile bool Streaming;
        /// <summary>L'extension rejoue elle-même le son : Plume se tait.</summary>
        public volatile bool Replayed;
        public int Channels = 2;
        readonly object _gate = new();
        readonly List<short[]> _queue = new();
        int _queued;
        WavePlayer? _out;

        /// <summary>Dernier relevé par l'extension (Environment.TickCount64).</summary>
        public long LastRead = Environment.TickCount64;

        public short[][] Drain()
        {
            LastRead = Environment.TickCount64;
            lock (_gate) { var r = _queue.ToArray(); _queue.Clear(); _queued = 0; return r; }
        }

        public void ClearQueue() { lock (_gate) { _queue.Clear(); _queued = 0; } }

        bool IAudioHandler.GetAudioParameters(IWebBrowser chromiumWebBrowser, IBrowser browser, ref AudioParameters parameters)
        {
            if (!Wanted) return false;
            parameters.ChannelLayout = CefSharp.Enums.ChannelLayout.LayoutStereo;
            parameters.SampleRate = CapRate;
            parameters.FramesPerBuffer = 1024;
            return true;
        }

        void IAudioHandler.OnAudioStreamStarted(IWebBrowser chromiumWebBrowser, IBrowser browser, AudioParameters parameters, int channels)
        {
            Channels = Math.Max(1, channels);
            lock (_gate)
            {
                _out?.Dispose();
                try { _out = new WavePlayer(parameters.SampleRate > 0 ? parameters.SampleRate : CapRate); }
                catch (Exception ex) { _out = null; ChromeExtensions.Log("tabCapture : sortie audio indisponible : " + ex.Message); }
            }
            Streaming = true;
        }

        void IAudioHandler.OnAudioStreamPacket(IWebBrowser chromiumWebBrowser, IBrowser browser, IntPtr data, int noOfFrames, long pts)
        {
            if (data == IntPtr.Zero || noOfFrames <= 0) return;
            try
            {
                // data : float** (un tableau par canal)
                var left = new float[noOfFrames];
                var right = left;
                Marshal.Copy(Marshal.ReadIntPtr(data, 0), left, 0, noOfFrames);
                if (Channels > 1) { right = new float[noOfFrames]; Marshal.Copy(Marshal.ReadIntPtr(data, IntPtr.Size), right, 0, noOfFrames); }
                var pcm = new short[noOfFrames * 2];
                for (int i = 0; i < noOfFrames; i++)
                {
                    pcm[2 * i] = (short)(Math.Clamp(left[i], -1f, 1f) * 32767);
                    pcm[2 * i + 1] = (short)(Math.Clamp(right[i], -1f, 1f) * 32767);
                }
                lock (_gate)
                {
                    if (Wanted)
                    {
                        _queue.Add(pcm);
                        _queued += pcm.Length;
                        // Personne ne relève (page de l'extension fermée) : 5 s au plus
                        while (_queued > CapRate * 2 * 5 && _queue.Count > 0) { _queued -= _queue[0].Length; _queue.RemoveAt(0); }
                    }
                    // Le son reste audible : joué par Plume, sauf si l'extension le rejoue ou si l'onglet est coupé
                    // (une page d'extension qui ne relève plus depuis 2 s, fermée sans arrêter la capture, ne rejoue plus rien)
                    bool extPlays = Wanted && Replayed && Environment.TickCount64 - LastRead < 2000;
                    if (_out != null && !extPlays && !Tab.IsMuted) _out.Write(pcm);
                }
            }
            catch { }
        }

        void IAudioHandler.OnAudioStreamStopped(IWebBrowser chromiumWebBrowser, IBrowser browser) => End();

        void IAudioHandler.OnAudioStreamError(IWebBrowser chromiumWebBrowser, IBrowser browser, string errorMessage)
        {
            ChromeExtensions.Log("tabCapture : erreur du moteur : " + errorMessage);
            End();
        }

        void End()
        {
            Streaming = false;
            lock (_gate) { _out?.Dispose(); _out = null; }
        }

        public void Dispose() => End();
    }

    static readonly Dictionary<BrowserTab, TabAudio> TabAudios = new();
    /// <summary>Captures servies par le moteur : clé → (extension, onglet).</summary>
    static readonly Dictionary<string, (string Ext, BrowserTab Tab)> CefCaptures = new();
    /// <summary>Page de l'extension qui a lancé chaque capture : sa fermeture arrête la capture.</summary>
    static readonly Dictionary<string, ChromiumWebBrowser> CaptureOwners = new();

    static void StopCapturesOf(ChromiumWebBrowser page)
    {
        foreach (var (key, owner) in CaptureOwners.ToList())
            if (owner == page && CefCaptures.TryGetValue(key, out var c)) CaptureStopCef(c.Ext, key);
    }

    static IEnumerable<int> CefCaptureTabs(string extId) => CefCaptures.Values.Where(c => c.Ext == extId).Select(c => c.Tab.ExtId);

    static async Task CaptureStartCefAsync(string extId, JsonElement tabArg, Action<object?> ok, Action<string> err, ChromiumWebBrowser? owner = null)
    {
        var tab = tabArg.ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(tabArg.GetInt32()) : _main?.ExtActiveTab();
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized || tab.Url.Contains("://" + BrowserTab.StartHost + "/", StringComparison.OrdinalIgnoreCase))
        {
            err("Error starting tab capture");
            return;
        }
        // Chrome : une seule capture par onglet. Celle que la même extension n'a pas arrêtée (fenêtre fermée) est remplacée.
        foreach (var k in CefCaptures.Where(c => c.Value.Tab == tab && c.Value.Ext == extId).Select(c => c.Key).ToList()) CefCaptures.Remove(k);
        foreach (var k in Captures.Where(c => c.Value.Tab == tab && c.Value.Ext == extId).Select(c => c.Key).ToList()) CaptureStop(extId, k);
        if (CefCaptures.Values.Any(c => c.Tab == tab) || Captures.Values.Any(c => c.Tab == tab))
        {
            err("Cannot capture a tab with an active stream.");
            return;
        }
        try
        {
            if (!TabAudios.TryGetValue(tab, out var audio)) TabAudios[tab] = audio = new TabAudio(tab);
            if (tab.Browser.AudioHandler != audio) tab.Browser.AudioHandler = audio;
            audio.ClearQueue();
            audio.Replayed = false;
            audio.LastRead = Environment.TickCount64;
            audio.Wanted = true;
            if (!audio.Streaming)
            {
                // L'onglet joue déjà : le moteur n'ouvrira la capture qu'au prochain passage « silencieux → audible »
                int kicked = await KickAudioAsync(tab, 600, pause: false);
                if (kicked > 0 && !await WaitStreamAsync(audio, 1500))
                {
                    kicked = await KickAudioAsync(tab, 1500, pause: true);
                    if (kicked > 0 && !await WaitStreamAsync(audio, 2000))
                    {
                        // Capture du moteur indisponible : relais par la page
                        audio.Wanted = false;
                        ChromeExtensions.Log($"tabCapture : son du moteur indisponible pour l'onglet {tab.ExtId}, relais par la page");
                        await CaptureStartAsync(extId, tabArg, ok, err);
                        return;
                    }
                }
            }
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            CefCaptures[key] = (extId, tab);
            if (owner != null) CaptureOwners[key] = owner;
            ChromeExtensions.Log($"tabCapture : capture du son de l'onglet {tab.ExtId} par {extId} ({(audio.Streaming ? "en cours" : "en attente du son")})");
            // Chrome : la page qui capture a été ouverte par l'utilisateur (clic sur l'extension) et peut jouer du son.
            // Sans activation, l'AudioContext que l'extension crée avec le flux (Shazam) resterait suspendu : rien n'est entendu.
            if (owner != null) await ActivateAsync(owner);
            ok(new { key, rate = CapRate, tabId = tab.ExtId });
        }
        catch (Exception ex) { err(ex.Message); }
    }

    static async Task<bool> WaitStreamAsync(TabAudio audio, int ms)
    {
        for (int i = 0; i < ms / 50; i++) { if (audio.Streaming) return true; await Task.Delay(50); }
        return audio.Streaming;
    }

    /// <summary>
    /// Coupe un court instant le son de la page (lecteurs : muted ou pause ; contextes Web Audio : suspend), puis le
    /// rétablit. Les objets sont trouvés dans la mémoire de la page (Runtime.queryObjects), même hors du document.
    /// Renvoie le nombre de sources coupées.
    /// </summary>
    static async Task<int> KickAudioAsync(BrowserTab tab, int holdMs, bool pause)
    {
        const string group = "plume-audio-kick";
        try
        {
            async Task<string?> Ids(string proto)
            {
                using var p = await tab.DevToolsAsync("Runtime.evaluate", new() { ["expression"] = proto, ["objectGroup"] = group });
                if (p == null || !p.RootElement.TryGetProperty("result", out var r) || !r.TryGetProperty("objectId", out var pid)) return null;
                using var q = await tab.DevToolsAsync("Runtime.queryObjects", new() { ["prototypeObjectId"] = pid.GetString()!, ["objectGroup"] = group });
                return q != null && q.RootElement.TryGetProperty("objects", out var o) && o.TryGetProperty("objectId", out var oid) ? oid.GetString() : null;
            }
            var media = await Ids("HTMLMediaElement.prototype");
            var contexts = await Ids("typeof BaseAudioContext==='function'?BaseAudioContext.prototype:AudioContext.prototype");
            if (media == null) return 0;
            var fn = """
async function (ctxs, hold, pause) {
 var back = [];
 Array.from(this).forEach(function (m) { try { if (!m.paused && !m.muted && m.volume > 0) {
  if (pause) { m.pause(); back.push(function () { var p = m.play(); if (p && p.catch) p.catch(function () {}); }); }
  else { m.muted = true; back.push(function () { m.muted = false; }); } } } catch (e) {} });
 Array.from(ctxs || []).forEach(function (c) { try { if (c.state === 'running' && typeof c.suspend === 'function' && !(typeof OfflineAudioContext === 'function' && c instanceof OfflineAudioContext)) { c.suspend(); back.push(function () { c.resume(); }); } } catch (e) {} });
 if (!back.length) return 0;
 await new Promise(function (r) { setTimeout(r, hold); });
 back.forEach(function (f) { try { f(); } catch (e) {} });
 return back.length;
}
""";
            var argList = new List<object> { contexts != null ? new Dictionary<string, object> { ["objectId"] = contexts } : new Dictionary<string, object> { ["value"] = Array.Empty<object>() },
                new Dictionary<string, object> { ["value"] = holdMs }, new Dictionary<string, object> { ["value"] = pause } };
            using var res = await tab.DevToolsAsync("Runtime.callFunctionOn", new()
            {
                ["objectId"] = media, ["functionDeclaration"] = fn, ["arguments"] = argList, ["awaitPromise"] = true, ["returnByValue"] = true, ["userGesture"] = true,
            });
            return res != null && res.RootElement.TryGetProperty("result", out var rr) && rr.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        }
        catch { return 0; }
        finally { try { (await tab.DevToolsAsync("Runtime.releaseObjectGroup", new() { ["objectGroup"] = group }))?.Dispose(); } catch { } }
    }

    static bool CaptureReadCef(string extId, string key, Action<object?> ok, Action<string> err)
    {
        if (!CefCaptures.TryGetValue(key, out var c)) return false;
        if (c.Ext != extId) { err("Capture stopped"); return true; }
        if (c.Tab.Browser == null || !TabAudios.TryGetValue(c.Tab, out var audio)) { CefCaptures.Remove(key); err("Capture stopped"); return true; }
        var parts = audio.Drain();
        int n = parts.Sum(p => p.Length);
        if (n == 0) { ok(""); return true; }
        var bytes = new byte[n * 2];
        int at = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, bytes, at, p.Length * 2); at += p.Length * 2; }
        ok(Convert.ToBase64String(bytes));
        return true;
    }

    static bool CaptureStopCef(string extId, string key)
    {
        if (!CefCaptures.TryGetValue(key, out var c)) return false;
        if (c.Ext != extId) return true;
        CefCaptures.Remove(key);
        CaptureOwners.Remove(key);
        // Le moteur garde sa capture jusqu'au prochain silence : Plume continue de jouer le son (Wanted = false)
        if (TabAudios.TryGetValue(c.Tab, out var audio) && !CefCaptures.Values.Any(x => x.Tab == c.Tab))
        {
            audio.Wanted = false;
            audio.Replayed = false;
            audio.ClearQueue();
        }
        ChromeExtensions.Log($"tabCapture : fin de la capture de l'onglet {c.Tab.ExtId}");
        return true;
    }

    static void CaptureReplay(string extId, string key, bool on)
    {
        if (CefCaptures.TryGetValue(key, out var c) && c.Ext == extId && TabAudios.TryGetValue(c.Tab, out var audio)) audio.Replayed = on;
    }

    static void CaptureTabGone(BrowserTab tab)
    {
        foreach (var k in CefCaptures.Where(c => c.Value.Tab == tab).Select(c => c.Key).ToList()) CefCaptures.Remove(k);
        if (TabAudios.Remove(tab, out var audio)) { audio.Wanted = false; audio.Dispose(); }
    }

    /// <summary>Sortie audio minimale (waveOut de Windows) : PCM 16 bits stéréo.</summary>
    sealed class WavePlayer : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct WaveFormat
        {
            public ushort FormatTag, Channels;
            public uint SamplesPerSec, AvgBytesPerSec;
            public ushort BlockAlign, BitsPerSample, Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WaveHeader
        {
            public IntPtr Data;
            public uint BufferLength, BytesRecorded;
            public IntPtr User;
            public uint Flags, Loops;
            public IntPtr Next, Reserved;
        }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr handle);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr handle);
        [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr handle);
        [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr handle);

        const uint WaveMapper = 0xFFFFFFFF, Done = 1;
        static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();
        readonly object _gate = new();
        readonly List<(IntPtr Header, IntPtr Data)> _pending = new();
        IntPtr _handle;
        bool _started;
        int _prebuffer;

        public WavePlayer(int rate)
        {
            var f = new WaveFormat { FormatTag = 1, Channels = 2, SamplesPerSec = (uint)rate, BitsPerSample = 16, BlockAlign = 4, AvgBytesPerSec = (uint)rate * 4 };
            int r = waveOutOpen(out _handle, WaveMapper, ref f, IntPtr.Zero, IntPtr.Zero, 0);
            if (r != 0) throw new InvalidOperationException("waveOutOpen " + r);
            waveOutPause(_handle);
        }

        void Sweep(bool all)
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var (h, d) = _pending[i];
                var hdr = Marshal.PtrToStructure<WaveHeader>(h);
                if (!all && (hdr.Flags & Done) == 0) continue;
                waveOutUnprepareHeader(_handle, h, HeaderSize);
                Marshal.FreeHGlobal(d);
                Marshal.FreeHGlobal(h);
                _pending.RemoveAt(i);
            }
        }

        public void Write(short[] pcm)
        {
            lock (_gate)
            {
                if (_handle == IntPtr.Zero) return;
                Sweep(false);
                // Trop de retard (plus de ~0,5 s en file) : on laisse tomber ce morceau plutôt que d'accumuler du décalage
                if (_pending.Count > 24) return;
                int bytes = pcm.Length * 2;
                var data = Marshal.AllocHGlobal(bytes);
                Marshal.Copy(pcm, 0, data, pcm.Length);
                var header = Marshal.AllocHGlobal((int)HeaderSize);
                Marshal.StructureToPtr(new WaveHeader { Data = data, BufferLength = (uint)bytes }, header, false);
                if (waveOutPrepareHeader(_handle, header, HeaderSize) != 0) { Marshal.FreeHGlobal(data); Marshal.FreeHGlobal(header); return; }
                if (waveOutWrite(_handle, header, HeaderSize) != 0) { waveOutUnprepareHeader(_handle, header, HeaderSize); Marshal.FreeHGlobal(data); Marshal.FreeHGlobal(header); return; }
                _pending.Add((header, data));
                // Un peu d'avance avant de démarrer (≈60 ms) : pas de craquements au début
                if (!_started && ++_prebuffer >= 3) { _started = true; waveOutRestart(_handle); }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_handle == IntPtr.Zero) return;
                waveOutReset(_handle);
                Sweep(true);
                waveOutClose(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }
}
