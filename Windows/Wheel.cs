using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CefSharp;
using CefSharp.Wpf;
using CefSharp.Wpf.Internals;

namespace Plume;

/// <summary>
/// Molette et pavé tactile, partout comme dans Chrome (mesuré par le banc « defilement »). Dans les pages, c'est Chromium qui anime :
/// Plume ne fait que lui donner la bonne distance, sans rien ajouter ni retarder.
/// </summary>
static class Wheel
{
    /// <summary>Onglet dont la page vient d'être zoomée par Ctrl + molette.</summary>
    public static Action<ChromiumWebBrowser>? Zoomed;

    static bool _installed;

    /// <summary>Une fois pour toutes les pages (onglets, panneaux, fenêtres d'extension) et toutes les listes de Plume.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(ChromiumWebBrowser), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnPage));
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnList));
        EventManager.RegisterClassHandler(typeof(TextBoxBase), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnText));
        EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnCombo));
        // Glissement de côté : WPF l'ignore. Pris ici pour toutes les fenêtres (panneaux, menus, fenêtres d'extension), pas seulement la principale
        System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += (ref System.Windows.Interop.MSG m, ref bool handled) =>
        {
            if (handled || m.message != 0x020E) return; // WM_MOUSEHWHEEL
            int delta = (short)((m.wParam.ToInt64() >> 16) & 0xFFFF);
            handled = Horizontal(delta) || GxShell.HorizontalWheel(Mouse.DirectlyOver as DependencyObject, delta * 0.9);
        };
    }

    // ───────── Pages ─────────

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool GetSystemParameter(uint action, uint param, out uint value, uint ini);

    static ChromiumWebBrowser? _page;
    static bool _zoom;
    static double _restX, _restY;

    /// <summary>
    /// Le moteur hors écran arrondit chaque mouvement au pixel inférieur : sur un pavé tactile (2,5 px à la fois), un cinquième du
    /// geste se perdait. Le reste est gardé pour le mouvement suivant. Renvoie ce qu'il faut envoyer au moteur (0 = rien encore).
    /// Avec Ctrl, le moteur compte des crans de 120 px (et non de 100) : sans correction, un cran de zoom sur six se perdait.
    /// </summary>
    static int Whole(int delta, uint lines, bool zoom, ref double rest)
    {
        // Cran entier, ou « un écran à la fois » (le moteur s'en charge)
        if (lines == 0 || lines > 1000 || (!zoom && delta % 120 == 0 && rest == 0)) return delta;
        float Pixels(int d) => (float)d / 120 * (lines * (100f / 3f)); // même calcul que le moteur (GetUiWheelEventOffset)
        if (Math.Sign(rest) != Math.Sign(delta)) rest = 0;
        rest += zoom ? delta : delta / 120.0 * lines * 100 / 3;
        int send = (int)(rest / (lines / 3.6) + Math.Sign(delta) * 1e-3);
        int px = (int)Pixels(send);
        if (px == 0) return 0;
        rest -= px;
        if (Math.Abs(rest) < 1e-3) rest = 0;
        return send;
    }

    static void Send(ChromiumWebBrowser b, Point at, int delta, bool horizontal, CefEventFlags modifiers)
    {
        bool zoom = modifiers.HasFlag(CefEventFlags.ControlDown);
        if (_page != b || _zoom != zoom) { _page = b; _zoom = zoom; _restX = _restY = 0; }
        GetSystemParameter(horizontal ? 0x006Cu : 0x0068u, 0, out var lines, 0); // SPI_GETWHEELSCROLLCHARS, SPI_GETWHEELSCROLLLINES
        int d = Whole(delta, lines, zoom, ref (horizontal ? ref _restX : ref _restY));
        if (d == 0) return;
        // Pavé tactile : la page suit les doigts. Sans ce drapeau, le moteur anime chaque petit pas comme un cran de molette et traîne derrière
        if (!zoom && !SelfTestAnimated && Touchpad.Fine(delta)) modifiers |= PrecisePixels;
        b.GetBrowserHost()?.SendMouseWheelEvent((int)at.X, (int)at.Y, horizontal ? d : 0, horizontal ? 0 : d, modifiers);
    }

    /// <summary>Banc de test : ancien réglage, pour comparer.</summary>
    internal static bool SelfTestAnimated;

    /// <summary>EVENTFLAG_PRECISION_SCROLLING_DELTA du moteur (absent de la liste de CefSharp).</summary>
    const CefEventFlags PrecisePixels = (CefEventFlags)(1 << 14);

    static void OnPage(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ChromiumWebBrowser { IsBrowserInitialized: true, IsDisposed: false } b) return;
        try
        {
            var modifiers = e.GetModifiers();
            if (Touchpad.Fine(e.Delta) && Touchpad.Coasting(b, e.Delta, e.Timestamp, out bool elsewhere))
            {
                // Élan d'un défilement déjà lancé : l'onglet qu'on vient d'ouvrir ne le reçoit pas, et un raccourci (Ctrl+T, Ctrl+C…) n'en fait pas un zoom
                if (elsewhere) { e.Handled = true; return; }
                modifiers &= ~(CefEventFlags.ControlDown | CefEventFlags.ShiftDown);
            }
            // Pincement du pavé tactile : zoom continu, comme dans Chrome
            if (modifiers.HasFlag(CefEventFlags.ControlDown) && Touchpad.Pinch(b, e.GetPosition(b), e.Delta)) { e.Handled = true; return; }
            if (Touchpad.IsRest(b, e.Delta)) { e.Handled = true; return; }
            Touchpad.Vertical(b, e.Delta, e.Timestamp);
            // Maj + molette : Chromium fait lui-même défiler de côté, et la page reçoit le même évènement que dans Chrome
            Send(b, e.GetPosition(b), e.Delta, false, modifiers);
            e.Handled = true;
            if (modifiers.HasFlag(CefEventFlags.ControlDown)) Zoomed?.Invoke(b);
        }
        catch { }
    }

    /// <summary>Molette inclinable ou glissement de côté sur le pavé tactile (WM_MOUSEHWHEEL) : WPF ne le transmet pas aux pages.</summary>
    public static bool Horizontal(int delta)
    {
        if (Mouse.DirectlyOver is not DependencyObject d) return false;
        while (d != null && d is not ChromiumWebBrowser) d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        if (d is not ChromiumWebBrowser { IsBrowserInitialized: true, IsDisposed: false } b) return false;
        if (Touchpad.IsRest(b, delta) || Touchpad.IsPinch(delta)) return true;
        if (Touchpad.Swipe(b, Mouse.GetPosition(b), delta)) return true;
        try { Send(b, Mouse.GetPosition(b), -delta, true, WpfExtensions.GetModifierKeys()); return true; } // Windows : + à droite ; Chromium : + à gauche
        catch { return false; }
    }

    // ───────── Listes et panneaux de Plume ─────────

    /// <summary>Les listes sans réglage propre sautaient de 48 px d'un coup : même défilement doux que les Paramètres.</summary>
    static void OnList(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer v || v.TemplatedParent is TextBoxBase) return; // champs de texte : OnText
        bool pad = Touchpad.Fine(e.Delta);
        if (Touchpad.IsPinch(e.Delta)) { e.Handled = true; return; } // pincer une liste ne la fait pas défiler
        // Rien à faire défiler ici : WPF gardait quand même le geste, et la liste autour restait immobile
        if (v.ScrollableHeight <= 0) { Pass(v, e); return; }
        // Listes qui avancent ligne par ligne : WPF avançait de trois lignes à chaque évènement, même pour un pas minuscule du pavé
        if (v.CanContentScroll && VirtualizingPanel.GetScrollUnit(v.TemplatedParent ?? v) != ScrollUnit.Pixel)
        {
            if (!pad) return;
            if (_lined != v || Math.Sign(_lines) != Math.Sign(e.Delta)) { _lined = v; _lines = 0; }
            _lines += e.Delta;
            for (; _lines >= 40; _lines -= 40) v.LineUp();
            for (; _lines <= -40; _lines += 40) v.LineDown();
        }
        else GxShell.SmoothWheel(v, e.Delta);
        e.Handled = true;
    }

    static ScrollViewer? _lined;
    static int _lines;

    /// <summary>Le geste passe à ce qui contient l'élément.</summary>
    static void Pass(FrameworkElement from, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if ((System.Windows.Media.VisualTreeHelper.GetParent(from) ?? from.Parent) is UIElement parent)
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = from });
    }

    /// <summary>Texte de plusieurs lignes : même défilement que les listes (WPF sautait trois lignes par évènement).</summary>
    static void OnText(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not TextBoxBase t) return;
        if (Touchpad.IsPinch(e.Delta)) { e.Handled = true; return; }
        if (t.Template?.FindName("PART_ContentHost", t) is not ScrollViewer { ScrollableHeight: > 0 } v) return;
        GxShell.SmoothWheel(v, e.Delta);
        e.Handled = true;
    }

    /// <summary>Liste de choix fermée : WPF changeait le réglage à chaque évènement quand on défilait par-dessus. Arrêté dès
    /// l'aperçu : sur l'évènement lui-même, la liste agit même s'il est déjà traité.</summary>
    static void OnCombo(object sender, MouseWheelEventArgs e)
    {
        if (!e.Handled && sender is ComboBox { IsDropDownOpen: false } c) Pass(c, e);
    }

    // ───────── Fréquence de l'écran ─────────

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public ushort LogPixels;
        public uint BitsPerPel, Width, Height, Flags, Frequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size;
        public int L, T, R, B, WL, WT, WR, WB;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")] static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode value);

    /// <summary>
    /// Images par seconde demandées au moteur : la fréquence de l'écran où est Plume, comme Chrome (60 images/s sur un écran à 144 Hz
    /// se répètent irrégulièrement : défilement saccadé). Une page immobile n'en dessine aucune.
    /// </summary>
    public static int FrameRate { get; private set; } = 60;

    static IntPtr _monitor;

    /// <summary>La fenêtre est passée sur un autre écran (y compris avec Win + Maj + flèche).</summary>
    public static bool MonitorChanged(IntPtr hwnd)
    {
        var now = MonitorFromWindow(hwnd, 2);
        if (now == _monitor) return false;
        _monitor = now;
        return true;
    }

    /// <summary>Relit la fréquence de l'écran ; vrai si elle a changé.</summary>
    public static bool UpdateFrameRate(IntPtr hwnd)
    {
        int hz = 60;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) && EnumDisplaySettings(info.Device, -1, ref mode)) hz = (int)mode.Frequency;
        if (BatterySaver.Active) hz = 60;
        while (hz > 170) hz /= 2; // 240 Hz : une image sur deux, régulière, sans recopier 240 pages entières par seconde
        hz = Math.Max(60, hz);
        if (hz == FrameRate) return false;
        FrameRate = hz;
        return true;
    }
}
