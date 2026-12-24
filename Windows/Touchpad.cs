using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using CefSharp;
using CefSharp.DevTools;
using CefSharp.Enums;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Gestes du pavé tactile dans les pages, comme dans Chrome et Brave : pincer agrandit l'image de la page en continu (sans la
/// remettre en page à chaque cran), balayer à deux doigts de côté revient en arrière ou en avant.
/// Windows envoie ces gestes comme des tours de molette très fins ; une vraie molette avance par crans entiers de 120.
/// </summary>
static class Touchpad
{
    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    static double Now => Clock.Elapsed.TotalMilliseconds;

    /// <summary>Banc de test : dernières étapes des gestes.</summary>
    internal static List<string>? Trace;

    // ───────── Reconnaître le pavé ─────────

    static double _lastFine = -1e9;
    static ChromiumWebBrowser? _scrolled;

    /// <summary>
    /// Petits pas du pavé tactile, et non crans entiers d'une molette. Un geste rapide passe parfois pile par 120 : c'est
    /// l'ensemble du geste qui compte.
    /// </summary>
    public static bool Fine(int delta)
    {
        if (delta % 120 == 0) return Now - _lastFine < 200;
        _lastFine = Now;
        return true;
    }

    /// <summary>Windows annonce un pincement comme Ctrl + molette, en petits pas.</summary>
    public static bool IsPinch(int delta) => System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control) && Fine(delta);

    static int _lastTime, _lastDelta;
    static bool _leaving;

    /// <summary>
    /// Un défilement continue sur son élan ; <paramref name="elsewhere"/> : il avait commencé dans une autre page. Les temps sont ceux
    /// de Windows : ouvrir un onglet occupe Plume un moment, et les pas de l'élan attendent. Un élan ne fait que ralentir : un
    /// mouvement plus rapide est un nouveau geste (Windows réunit parfois en un seul les pas en attente).
    /// </summary>
    public static bool Coasting(ChromiumWebBrowser b, int delta, int time, out bool elsewhere)
    {
        elsewhere = _scrolled != b;
        int gap = time - _lastTime;
        if (elsewhere) Trace?.Add($"élan : {delta} après {gap} ms (avant : {_lastDelta})");
        if (_scrolled == null || gap > (elsewhere && !_leaving ? 250 : 80)) { _leaving = false; return false; }
        if (!elsewhere) return true;
        if (Math.Abs(delta) > (Math.Abs(_lastDelta) + 3) * Math.Max(1, gap / 8.0)) { _scrolled = null; _leaving = false; return false; }
        _leaving = true; _lastTime = time; _lastDelta = Math.Sign(delta) * Math.Min(Math.Abs(delta), Math.Abs(_lastDelta));
        return true;
    }

    // ───────── Restes de défilement ─────────

    static double _lastClick = -1e9, _rest;

    /// <summary>
    /// Des doigts qui tapotent, se posent ou se lèvent envoient un reste de défilement de quelques unités. Il refermait aussitôt
    /// le menu déroulant qu'on venait d'ouvrir. Vrai si ce mouvement est à ignorer : menu ouvert ou clic tout juste fait, et
    /// geste encore trop petit pour être voulu.
    /// </summary>
    public static bool IsRest(ChromiumWebBrowser b, int delta)
    {
        if (!Fine(delta)) return false;
        bool open = b.Template?.FindName("PART_popupImage", b) is Image { Visibility: Visibility.Visible, Source: not null } menu && !menu.IsMouseOver;
        if (!open && Now - _lastClick > 350) { _rest = 0; return false; }
        _rest += delta;
        return Math.Abs(_rest) < 40;
    }

    /// <summary>Bouton appuyé dans une page.</summary>
    public static void Clicked() { _lastClick = Now; _rest = 0; }

    // ───────── Pincer ─────────

    static readonly ConditionalWeakTable<ChromiumWebBrowser, DevToolsClient> Clients = new();
    static double _lastPinch = -1e9, _scale;
    static ChromiumWebBrowser? _pinched;
    static Point _pinchAt;
    static int _pinch;
    /// <summary>Qui zoome : pas encore su, la page elle-même (carte), ou le moteur.</summary>
    static bool? _pageZooms;
    static bool _telling;

    static readonly DispatcherTimer PinchEnd = Timer(180, () => { _pinch++; Lift(); });

    /// <summary>Ctrl + molette : vrai si c'est un pincement (pris en charge ici), faux si c'est une molette de souris.</summary>
    public static bool Pinch(ChromiumWebBrowser b, Point at, int delta)
    {
        bool again = Now - _lastPinch < 180 && _pinched == b;
        if (!again && !Fine(delta)) return false;
        _lastPinch = Now;
        PinchEnd.Stop(); PinchEnd.Start();
        if (!again)
        {
            Lift();
            _pinched = b; _pinchAt = at; _scale = 0; _pageZooms = null;
            _ = AskZoomAsync(b, ++_pinch);
        }
        _scale += delta / 500.0;
        if (_pageZooms == false) Spread(b);
        else if (_pageZooms == true) _ = TellPageAsync(b);
        return true;
    }

    /// <summary>
    /// Une carte ou un éditeur zoome lui-même : comme dans Chrome, il reçoit « Ctrl + molette » et garde le geste. Le moteur sait
    /// envoyer cet évènement à la page, mais, hors écran, n'agrandit rien ensuite : c'est ce qu'il faut pour poser la question.
    /// </summary>
    static async Task AskZoomAsync(ChromiumWebBrowser b, int pinch)
    {
        bool uses = false;
        try
        {
            double zoom = Math.Pow(1.2, b.ZoomLevel);
            FormattableString call = $"({AskZoom})({_pinchAt.X / zoom:0.##},{_pinchAt.Y / zoom:0.##},{1 / zoom:0.####})";
            var ask = Evaluate(b, call.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _ = TellPageAsync(b);
            uses = await ask == true;
        }
        catch { }
        Trace?.Add($"la page zoome elle-même : {uses}");
        if (pinch != _pinch || _pinched != b) return;
        _pageZooms = uses;
        if (!uses) Spread(b); else _ = TellPageAsync(b);
    }

    /// <summary>
    /// Vrai si la page garde le pincement. Sinon, elle ne doit rien voir des deux doigts simulés (Chrome ne les montre pas) : un
    /// carrousel les prendrait pour un glissement, et une zone « touch-action: none » empêcherait d'agrandir. Tout est remis à la fin.
    /// </summary>
    const string AskZoom = """
        function(x,y,unit){return new Promise(function(ok){
          var t=setTimeout(function(){answer(false)},90);
          function seen(e){if(e.ctrlKey)setTimeout(function(){answer(e.defaultPrevented)})}
          addEventListener('wheel',seen,{passive:true,capture:true});
          function answer(uses){
            if(!t)return;clearTimeout(t);t=0;removeEventListener('wheel',seen,true);
            if(uses)return ok(true);
            var names=['touchstart','touchmove','touchend','touchcancel','pointerdown','pointermove','pointerup','pointercancel','pointerover','pointerenter','pointerout','pointerleave'],kept=[],v=window.visualViewport,over;
            function hide(e){
              if(e.type[0]==='p'&&e.pointerType!=='touch')return;
              e.stopImmediatePropagation();clearTimeout(over);
              over=setTimeout(end,(e.type==='touchend'||e.type==='touchcancel')&&!e.touches.length?0:700);
            }
            function end(){names.forEach(function(n){removeEventListener(n,hide,true)});kept.forEach(function(k){k[0].style.setProperty('touch-action',k[1],k[2])})}
            names.forEach(function(n){addEventListener(n,hide,{passive:true,capture:true})});
            over=setTimeout(end,1500);
            [0,-130,130,-310,310].forEach(function(d){
              var px=Math.max(1,Math.min(innerWidth-2,x+d*unit)),py=y;
              if(v){px=px/v.scale+v.offsetLeft;py=y/v.scale+v.offsetTop}
              for(var e=document.elementFromPoint(px,py);e;e=e.parentElement||(e.getRootNode()&&e.getRootNode().host))
                if(getComputedStyle(e).touchAction!=='auto'){kept.push([e,e.style.getPropertyValue('touch-action'),e.style.getPropertyPriority('touch-action')]);e.style.setProperty('touch-action','auto','important')}
            });
            if(!kept.length)return ok(false);
            setTimeout(function(){ok(false)},80);requestAnimationFrame(function(){requestAnimationFrame(function(){ok(false)})});
          }
        })}
        """;

    /// <summary>Ctrl+0 : comme dans Chrome, la page pincée retrouve aussi sa taille.</summary>
    public static async void Reset(ChromiumWebBrowser b)
    {
        try { await Engine.DevToolsCall(Client(b), "Emulation.setPageScaleFactor", new Dictionary<string, object> { ["pageScaleFactor"] = 1 }); } catch { }
    }

    /// <summary>Un pas à la fois : ce qui arrive entre-temps s'ajoute au pas suivant, jamais mis en file.</summary>
    static async Task TellPageAsync(ChromiumWebBrowser b)
    {
        if (_telling) return;
        _telling = true;
        try
        {
            double zoom = Math.Pow(1.2, b.ZoomLevel), sent = _scale == 0 ? 0.01 : _scale;
            // Tant que la réponse n'est pas connue, rien n'est retiré : si la page n'en veut pas, le moteur fera tout le geste
            if (_pageZooms == true) _scale = 0;
            var call = Engine.DevToolsCall(Client(b), "Input.synthesizePinchGesture", new Dictionary<string, object>
            {
                ["x"] = _pinchAt.X / zoom, ["y"] = _pinchAt.Y / zoom, ["scaleFactor"] = Math.Exp(Math.Clamp(sent, -1.5, 1.5)), ["relativeSpeed"] = 1_000_000,
            });
            await Task.WhenAny(call, Task.Delay(1000));
        }
        catch { }
        finally { _telling = false; }
        if (_pageZooms == true && _pinched == b && Math.Abs(_scale) > 0.001) _ = TellPageAsync(b);
    }

    // Deux doigts simulés sur un écran tactile, autour de la souris : le moteur agrandit alors l'image en continu

    static bool _down;
    static double _span, _startSpan, _done;
    static Point _middle;

    static void Spread(ChromiumWebBrowser b)
    {
        if (b.IsDisposed || !b.IsBrowserInitialized || Math.Abs(_scale) < 0.002) return;
        var host = b.GetBrowserHost();
        if (host == null) return;
        if (!_down)
        {
            // Écart de départ : le moteur ignore les premiers pixels (Slop), et tout écart sous 125 px
            _startSpan = _scale > 0 ? 260 : Math.Min(620, b.ActualWidth - 20);
            double half = _startSpan / 2;
            _middle = new Point(Math.Clamp(_pinchAt.X, half + 2, Math.Max(half + 2, b.ActualWidth - half - 2)), _pinchAt.Y);
            _down = true; _done = 0;
            Touch(host, TouchEventType.Pressed, _startSpan);
            // Seuil franchi tout de suite, dans le bon sens ; l'échelle se compte depuis là
            _startSpan += _scale > 0 ? Slop : -Slop;
            Touch(host, TouchEventType.Moved, _startSpan);
        }
        _done += _scale; _scale = 0;
        Touch(host, TouchEventType.Moved, Math.Clamp(_startSpan * Math.Exp(_done), 130, 4000));
    }

    const double Slop = 40;

    static void Touch(IBrowserHost host, TouchEventType type, double span)
    {
        _span = span;
        for (int id = 0; id < 2; id++)
            host.SendTouchEvent(new CefSharp.Structs.TouchEvent { Id = id, X = (float)(_middle.X + (id == 0 ? -span : span) / 2), Y = (float)_middle.Y, Type = type, PointerType = PointerType.Touch, Pressure = 1 });
    }

    static void Lift()
    {
        PinchEnd.Stop();
        if (!_down) return;
        _down = false;
        try { if (_pinched is { IsDisposed: false } b && b.GetBrowserHost() is { } host) Touch(host, TouchEventType.Released, _span); } catch { }
    }

    static DevToolsClient Client(ChromiumWebBrowser b) => Clients.GetValue(b, x => x.GetDevToolsClient());

    /// <summary>Évalue une promesse booléenne dans la page ; null sans réponse.</summary>
    static async Task<bool?> Evaluate(ChromiumWebBrowser b, string expression)
    {
        var ask = Engine.DevToolsCall(Client(b), "Runtime.evaluate", new Dictionary<string, object> { ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true });
        if (await Task.WhenAny(ask, Task.Delay(400)) != ask || !ask.Result.Success) return null;
        using var d = System.Text.Json.JsonDocument.Parse(ask.Result.ResponseAsJsonString);
        return d.RootElement.GetProperty("result").TryGetProperty("value", out var v) ? v.ValueKind == System.Text.Json.JsonValueKind.True : null;
    }

    // ───────── Balayer : page précédente, page suivante ─────────

    enum Swiping { Unknown, Asking, Refused, Allowed, Done }

    /// <summary>Distance à partir de laquelle le geste compte (120 = un cran de molette).</summary>
    const double Enough = 260;

    static Swiping _state = Swiping.Done;
    static double _lastSide = -1e9, _side, _up, _peak;
    static bool _fine;
    static int _gesture, _way;
    static BrowserTab? _tab;
    static readonly DispatcherTimer End = Timer(110, Release);

    /// <summary>Onglet qui affiche cette page (null : panneau, fenêtre d'extension…).</summary>
    public static Func<ChromiumWebBrowser, BrowserTab?>? TabOf;
    /// <summary>Zone où dessiner la flèche.</summary>
    public static Grid? Host;

    static DispatcherTimer Timer(int ms, Action done)
    {
        var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); done(); };
        return t;
    }

    /// <summary>Défilement vertical pendant le geste : c'est lui que l'utilisateur voulait.</summary>
    public static void Vertical(ChromiumWebBrowser b, int delta, int time)
    {
        _up += Math.Abs(delta);
        if (Fine(delta)) { _scrolled = b; _lastTime = time; _lastDelta = delta; _leaving = false; }
    }

    /// <summary>Mouvement de côté (positif : vers la droite de la page). Vrai s'il ne doit pas faire défiler la page.</summary>
    public static bool Swipe(ChromiumWebBrowser b, Point at, int delta)
    {
        if (!App.Settings.SwipeNavigation || delta == 0) return false;
        if (Now - _lastSide > 200)
        {
            _gesture++; _state = Swiping.Unknown; _side = _up = _peak = 0; _fine = false;
            _tab = TabOf?.Invoke(b);
        }
        _lastSide = Now;
        if (Fine(delta)) _fine = true;
        if (!_fine || _tab == null || _state == Swiping.Refused) return false;
        if (_state == Swiping.Done) return true; // élan du geste qui vient de changer de page
        _side += delta;
        if (_state != Swiping.Allowed)
        {
            if (_up > Math.Abs(_side)) { if (Math.Abs(_side) > 30) _state = Swiping.Refused; return false; }
            if (_state == Swiping.Unknown && Math.Abs(_side) >= 6)
            {
                _way = Math.Sign(_side);
                if (_way < 0 ? !_tab.CanGoBack : !_tab.CanGoForward) { _state = Swiping.Refused; return false; }
                _state = Swiping.Asking;
                _ = AskAsync(b, at, _gesture);
            }
            return false; // la page reçoit le début du geste, pour dire si elle s'en sert
        }
        if (_side * _way < 0) _side = 0;
        End.Stop(); End.Start();
        double speed = Math.Abs(delta);
        _peak = Math.Max(_peak * 0.98, speed);
        ShowArrow(Math.Abs(_side) / Enough);
        // Doigts levés : Windows continue seul, de plus en plus lentement
        if (Math.Abs(_side) >= Enough && speed < _peak * 0.3) Release();
        return true;
    }

    static void Release()
    {
        End.Stop();
        if (_state != Swiping.Allowed) return;
        _state = Swiping.Done;
        bool go = Math.Abs(_side) >= Enough;
        Trace?.Add($"relâché à {_side:0}");
        HideArrow(go);
        if (!go || _tab == null) return;
        if (_way < 0) _tab.GoBack(); else _tab.GoForward();
    }

    static async Task AskAsync(ChromiumWebBrowser b, Point at, int gesture)
    {
        bool free = false;
        try
        {
            double zoom = Math.Pow(1.2, b.ZoomLevel);
            FormattableString call = $"({Free})({at.X / zoom:0.##},{at.Y / zoom:0.##},{_way})";
            free = await Evaluate(b, call.ToString(System.Globalization.CultureInfo.InvariantCulture)) == true;
        }
        catch (Exception ex) { Trace?.Add("question : " + ex.Message); }
        Trace?.Add($"libre {free}, état {_state}, geste {gesture}/{_gesture}, côté {_side:0}, haut {_up:0}");
        if (gesture != _gesture || _state != Swiping.Asking) return;
        _state = free && _up <= Math.Abs(_side) ? Swiping.Allowed : Swiping.Refused;
        if (_state == Swiping.Allowed) { End.Stop(); End.Start(); }
    }

    /// <summary>Rien sous la souris ne peut encore défiler dans ce sens, et la page n'utilise pas le geste elle-même (carte, carrousel).</summary>
    const string Free = """
        function(x,y,way){
          var v=window.visualViewport,root=document.scrollingElement||document.documentElement;
          if(v&&v.scale>1.01&&(way>0?v.offsetLeft+v.width<root.clientWidth-1:v.offsetLeft>1))return false;
          if(v){x=x/v.scale+v.offsetLeft;y=y/v.scale+v.offsetTop}
          function room(e,win,isRoot){
            if(e.scrollWidth<=e.clientWidth+1)return false;
            var s=win.getComputedStyle(e),o=s.overflowX;
            if(isRoot?o==='hidden'||o==='clip':o!=='auto'&&o!=='scroll')return false;
            var max=e.scrollWidth-e.clientWidth,at=s.direction==='rtl'?max+e.scrollLeft:e.scrollLeft;
            return way>0?at<max-1:at>1;
          }
          function busy(doc,x,y){
            var win=doc.defaultView,e=doc.elementFromPoint(x,y),r=doc.scrollingElement||doc.documentElement;
            while(e&&e.shadowRoot){var i=e.shadowRoot.elementFromPoint(x,y);if(!i||i===e)break;e=i}
            if(e&&e.tagName==='IFRAME'){var c=null,b=e.getBoundingClientRect();try{c=e.contentDocument}catch(_){}
              if(!c||busy(c,x-b.left-e.clientLeft,y-b.top-e.clientTop))return true}
            for(;e;e=e.parentElement||(e.getRootNode()&&e.getRootNode().host)){
              if(e!==r&&room(e,win,false))return true;
              var k=win.getComputedStyle(e).overscrollBehaviorX;if((e===r||e===doc.body)&&k&&k!=='auto')return true;
            }
            return room(r,win,true);
          }
          if(busy(document,x,y))return false;
          // Une page qui utilise le geste le reçoit forcément ; sans nouvelles, elle ne s'en sert pas
          return new Promise(function(ok){
            var end=setTimeout(function(){done(true)},80);
            function done(r){clearTimeout(end);removeEventListener('wheel',seen,true);ok(r)}
            function seen(e){setTimeout(function(){done(!e.defaultPrevented)})}
            addEventListener('wheel',seen,{passive:true,capture:true});
          });
        }
        """;

    // ───────── Flèche ─────────

    static Border? _arrow;
    static Path? _icon;
    static TranslateTransform? _slide;

    static void ShowArrow(double progress)
    {
        if (Host == null) return;
        if (_arrow == null)
        {
            _icon = new Path { StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 24, Height = 24 };
            _slide = new TranslateTransform();
            _arrow = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(24), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Child = _icon, RenderTransform = _slide };
            _arrow.SetResourceReference(Border.BorderBrushProperty, "Accent");
            Panel.SetZIndex(_arrow, 500);
        }
        if (_arrow.Parent != Host) { (_arrow.Parent as Panel)?.Children.Remove(_arrow); Host.Children.Add(_arrow); }
        bool back = _way < 0, armed = progress >= 1;
        _arrow.BeginAnimation(UIElement.OpacityProperty, null);
        _slide!.BeginAnimation(TranslateTransform.XProperty, null);
        _arrow.HorizontalAlignment = back ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _icon!.SetResourceReference(Path.DataProperty, back ? "I_Back" : "I_Forward");
        _icon.SetResourceReference(Shape.StrokeProperty, armed ? "BgDeep" : "TextMain");
        _arrow.SetResourceReference(Border.BackgroundProperty, armed ? "Accent" : "BgPanel");
        double p = Math.Min(1, progress);
        _slide.X = (back ? 1 : -1) * (-48 + 68 * p);
        _arrow.Opacity = Math.Min(1, 0.25 + p);
        _arrow.Visibility = Visibility.Visible;
    }

    static void HideArrow(bool gone)
    {
        if (_arrow == null || _slide == null) return;
        var time = TimeSpan.FromMilliseconds(gone ? 260 : 160);
        var fade = new DoubleAnimation(0, time);
        fade.Completed += (_, _) => { if (_state != Swiping.Allowed) (_arrow.Parent as Panel)?.Children.Remove(_arrow); };
        _arrow.BeginAnimation(UIElement.OpacityProperty, fade);
        if (!gone) _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(_way < 0 ? -48 : 48, time));
    }
}
