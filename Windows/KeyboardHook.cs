using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Plume;

/// <summary>
/// Écoute le clavier pendant que Plume est au premier plan, y compris quand une page web a le focus :
/// sons du clavier (GX), et touche du Panic Button (F12), qui ne doit pas ouvrir les outils de développement.
/// Rien n'est enregistré ni envoyé : seule la catégorie de la touche (lettre, espace, Entrée…) est utilisée.
/// </summary>
static class KeyboardHook
{
    delegate IntPtr Proc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, Proc fn, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;

    static IntPtr _hook;
    static Proc? _proc; // gardé en mémoire tant que le crochet est posé
    static readonly uint Pid = (uint)Environment.ProcessId;
    static readonly HashSet<int> Down = new();

    /// <summary>Touche du Panic Button pressée (sans modificateur). Renvoie true si elle a été prise.</summary>
    public static Func<int, bool>? PanicKey;
    /// <summary>Catégorie de touche tapée : TYPING_LETTER, TYPING_SPACE, TYPING_ENTER, TYPING_BACKSPACE.</summary>
    public static Action<string>? Typed;

    public static void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Debug.WriteLine("KeyboardHook: " + Marshal.GetLastWin32Error());
    }

    public static void Remove()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    static bool PlumeInFront()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == Pid;
    }

    static IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                int msg = wParam.ToInt32();
                int vk = Marshal.ReadInt32(lParam);
                bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = msg is WM_KEYUP or WM_SYSKEYUP;
                if (up) Down.Remove(vk);
                if (down && PlumeInFront())
                {
                    bool repeat = !Down.Add(vk);
                    bool modifier = (GetAsyncKeyState(0x11) & 0x8000) != 0 || (GetAsyncKeyState(0x12) & 0x8000) != 0 ||
                                    (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;
                    if (!modifier && PanicKey?.Invoke(vk) == true) return (IntPtr)1;
                    if (!repeat && !modifier && Typed != null)
                    {
                        string? kind = vk switch
                        {
                            0x08 or 0x2E => "TYPING_BACKSPACE",
                            0x0D => "TYPING_ENTER",
                            0x20 => "TYPING_SPACE",
                            >= 0x30 and <= 0x5A => "TYPING_LETTER",
                            >= 0x60 and <= 0x6F => "TYPING_LETTER",
                            >= 0xBA and <= 0xC0 => "TYPING_LETTER",
                            >= 0xDB and <= 0xE2 => "TYPING_LETTER",
                            _ => null,
                        };
                        if (kind != null) Typed(kind);
                    }
                }
            }
        }
        catch { }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }
}
