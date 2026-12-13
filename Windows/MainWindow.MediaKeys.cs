using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Plume;

/// <summary>
/// Touches multimédia du clavier (lecture/pause, suivant, précédent) pour Plume Music.
/// Elles ne sont prises que pendant qu'un titre est chargé dans Plume Music, puis rendues aux autres applications.
/// </summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    const int HotPlay = 0x5101, HotNext = 0x5102, HotPrev = 0x5103;
    bool _mediaKeys;
    bool _mediaHook;

    void UpdateMediaKeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        bool want = _musicPanel?.HasTrack == true;
        if (want == _mediaKeys) return;

        if (!_mediaHook)
        {
            HwndSource.FromHwnd(hwnd)?.AddHook(MediaWndProc);
            _mediaHook = true;
        }
        if (want)
        {
            RegisterHotKey(hwnd, HotPlay, 0, 0xB3);  // VK_MEDIA_PLAY_PAUSE
            RegisterHotKey(hwnd, HotNext, 0, 0xB0);  // VK_MEDIA_NEXT_TRACK
            RegisterHotKey(hwnd, HotPrev, 0, 0xB1);  // VK_MEDIA_PREV_TRACK
        }
        else
        {
            UnregisterHotKey(hwnd, HotPlay);
            UnregisterHotKey(hwnd, HotNext);
            UnregisterHotKey(hwnd, HotPrev);
        }
        _mediaKeys = want;
    }

    IntPtr MediaWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg != WM_HOTKEY || _musicPanel == null) return IntPtr.Zero;
        switch (wParam.ToInt32())
        {
            case HotPlay: _musicPanel.MediaPlayPause(); handled = true; break;
            case HotNext: _musicPanel.MediaNext(); handled = true; break;
            case HotPrev: _musicPanel.MediaPrevious(); handled = true; break;
        }
        return IntPtr.Zero;
    }
}
