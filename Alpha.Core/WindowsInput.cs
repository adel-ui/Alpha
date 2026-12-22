using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Alpha.Core;

/// <summary>Interop user32 / winmm pour la souris, le clavier et la fenêtre du jeu.</summary>
[SupportedOSPlatform("windows")]
internal static class NativeMethods
{
    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;

    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint MOUSEEVENTF_MOVE = 0x0001;

    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_SCANCODE = 0x0008;

    public const uint MAPVK_VK_TO_VSC = 0;
    public const int SM_CXSCREEN = 0, SM_CYSCREEN = 1;

    /// <summary>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2.</summary>
    public static readonly IntPtr PerMonitorAwareV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    /// <summary>Union : son alignement suit la taille des pointeurs (correct en 32 et 64 bits).</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll")]
    public static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    public static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint period);

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    public const int ProcessPowerThrottling = 4;
    public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    public const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetProcessInformation(IntPtr process, int infoClass,
        ref PROCESS_POWER_THROTTLING_STATE info, int size);

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint TOKEN_QUERY = 0x0008;
    public const int TokenElevation = 20;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);
}

/// <summary>Codes de touches virtuelles utiles.</summary>
public static class VirtualKeys
{
    public const int LeftButton = 0x01, Escape = 0x1B, PageUp = 0x21, PageDown = 0x22, Z = 0x5A, X = 0x58, F8 = 0x77;
}

/// <summary>Accès à l'écran, au curseur, au clavier et à la fenêtre d'osu! lazer.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsDesktop
{
    /// <summary>
    /// Coordonnées en vrais pixels (sinon Windows les met à l'échelle à 125 %, 150 %...).
    /// À appeler avant toute mesure.
    /// </summary>
    public static void EnableDpiAwareness()
    {
        try
        {
            if (NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.PerMonitorAwareV2)) return;
        }
        catch (EntryPointNotFoundException) { }
        NativeMethods.SetProcessDPIAware();
    }

    /// <summary>Fenêtre principale du processus osu! (lazer), ou IntPtr.Zero s'il ne tourne pas.</summary>
    public static IntPtr FindOsuWindow()
    {
        var found = IntPtr.Zero;
        foreach (var p in Process.GetProcessesByName("osu!"))
        {
            using (p)
            {
                if (found == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero) found = p.MainWindowHandle;
            }
        }
        return found;
    }

    /// <summary>
    /// Vrai si osu! tourne en administrateur. Un programme qui ne l'est pas ne peut alors ni lire sa mémoire
    /// (tosu) ni lui envoyer de clics (Windows les bloque sans erreur).
    /// </summary>
    public static bool IsOsuElevated()
    {
        bool elevated = false;
        foreach (var p in Process.GetProcessesByName("osu!"))
        {
            using (p) elevated |= IsElevated(p.Id);
        }
        return elevated;
    }

    private static bool IsElevated(int pid)
    {
        var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            if (!NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out var token)) return false;
            try
            {
                return NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, out int value, sizeof(int), out _)
                       && value != 0;
            }
            finally { NativeMethods.CloseHandle(token); }
        }
        finally { NativeMethods.CloseHandle(process); }
    }

    /// <summary>Zone de jeu (zone cliente de la fenêtre) en pixels écran ; null si fenêtre réduite ou absente.</summary>
    public static ScreenArea? GetClientArea(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.GetClientRect(hwnd, out var r)) return null;
        var origin = new NativeMethods.POINT();
        if (!NativeMethods.ClientToScreen(hwnd, ref origin)) return null;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        return w > 0 && h > 0 ? new ScreenArea(origin.X, origin.Y, w, h) : null;
    }

    public static ScreenArea PrimaryScreen() =>
        new(0, 0, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN),
            NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));

    public static bool IsForeground(IntPtr hwnd) => NativeMethods.GetForegroundWindow() == hwnd;

    public static bool IsKeyDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    public static CursorSample ReadCursor(double timeMs)
    {
        if (!NativeMethods.GetCursorPos(out var p))
            throw new InvalidOperationException("GetCursorPos a échoué.");
        return new CursorSample(timeMs, p.X, p.Y);
    }
}

/// <summary>Détecte le moment où une touche passe de relâchée à enfoncée.</summary>
[SupportedOSPlatform("windows")]
public sealed class KeyWatcher
{
    private readonly int _vk;
    private bool _wasDown;

    /// <summary>Une touche déjà enfoncée à la création ne compte pas : il faut un nouvel appui.</summary>
    public KeyWatcher(int vk)
    {
        _vk = vk;
        _wasDown = WindowsDesktop.IsKeyDown(vk);
    }

    public bool PressedNow()
    {
        bool down = WindowsDesktop.IsKeyDown(_vk);
        bool edge = down && !_wasDown;
        _wasDown = down;
        return edge;
    }
}

/// <summary>
/// Passe la résolution de Sleep de ~15 ms à 1 ms, le temps de la partie.
/// Windows 11 ignore cette demande quand la fenêtre d'Alpha est réduite ou cachée (par osu! en plein écran) :
/// les clics partaient alors 0 à 15 ms en retard. On lui demande donc de ne pas brider le processus.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HighResolutionTimer : IDisposable
{
    public HighResolutionTimer()
    {
        // StateMask à 0 : bridage coupé pour les options de ControlMask. Échec sans gravité (Windows plus ancien).
        var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                          | NativeMethods.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
            StateMask = 0,
        };
        NativeMethods.SetProcessInformation(NativeMethods.GetCurrentProcess(), NativeMethods.ProcessPowerThrottling,
            ref state, Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
        NativeMethods.timeBeginPeriod(1);
    }

    public void Dispose() => NativeMethods.timeEndPeriod(1);
}

/// <summary>
/// Lit la position réelle de la souris, toutes les ~1 ms. Temps = horloge + OffsetMs (temps de la map).
/// Échap arrête. Page préc. : cliquer plus tôt, Page suiv. : plus tard (pas OffsetStepMs).
/// S'arrête seul à StopAtMs. Le temps renvoyé ne recule jamais.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCursorSource : ICursorSource
{
    private readonly Stopwatch _clock;
    private readonly double _step;
    private readonly KeyWatcher _earlier = new(VirtualKeys.PageUp);
    private readonly KeyWatcher _later = new(VirtualKeys.PageDown);
    private double _last = double.NegativeInfinity;

    public WindowsCursorSource(Stopwatch clock, double offsetMs, double offsetStepMs = 5)
    {
        _clock = clock;
        OffsetMs = offsetMs;
        _step = offsetStepMs;
    }

    public double OffsetMs { get; private set; }
    public double StopAtMs { get; init; } = double.PositiveInfinity;
    public bool StoppedByUser { get; private set; }

    /// <summary>Appelé avec le nouveau décalage quand l'utilisateur l'ajuste.</summary>
    public event Action<double>? OffsetChanged;

    /// <summary>
    /// Nouveau calage : remplace le décalage. Le temps peut alors reculer une fois
    /// (sans danger tant que le moteur n'a encore rien joué).
    /// </summary>
    public void Rebase(double offsetMs)
    {
        OffsetMs = offsetMs;
        _last = double.NegativeInfinity;
    }

    public bool TryRead(out CursorSample sample)
    {
        sample = default;
        Thread.Sleep(1);

        if (WindowsDesktop.IsKeyDown(VirtualKeys.Escape))
        {
            StoppedByUser = true;
            return false;
        }
        if (_earlier.PressedNow()) { OffsetMs += _step; OffsetChanged?.Invoke(OffsetMs); }
        if (_later.PressedNow()) { OffsetMs -= _step; OffsetChanged?.Invoke(OffsetMs); }

        double now = Math.Max(_clock.Elapsed.TotalMilliseconds + OffsetMs, _last);
        if (now >= StopAtMs) return false;
        _last = now;

        sample = WindowsDesktop.ReadCursor(now);
        return true;
    }
}

[SupportedOSPlatform("windows")]
internal static class InputSender
{
    public static void Send(NativeMethods.INPUT input)
    {
        var arr = new[] { input };
        if (NativeMethods.SendInput(1, arr, Marshal.SizeOf<NativeMethods.INPUT>()) != 1)
            throw new InvalidOperationException($"SendInput a échoué (erreur {Marshal.GetLastWin32Error()}).");
    }
}

/// <summary>Clic réel, gauche ou droit (SendInput). Dispose relâche le bouton s'il est resté enfoncé.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMouseClickSink(bool right = false) : IClickDevice
{
    private bool _down;

    public void Press(double timeMs) { Send(right ? NativeMethods.MOUSEEVENTF_RIGHTDOWN : NativeMethods.MOUSEEVENTF_LEFTDOWN); _down = true; }
    public void Release(double timeMs)
    {
        if (!_down) return;
        Send(right ? NativeMethods.MOUSEEVENTF_RIGHTUP : NativeMethods.MOUSEEVENTF_LEFTUP);
        _down = false;
    }
    public void Dispose() => Release(0);

    private static void Send(uint flags) => InputSender.Send(new NativeMethods.INPUT
    {
        type = NativeMethods.INPUT_MOUSE,
        u = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = flags } },
    });
}

/// <summary>
/// Déplacement relatif de la souris (SendInput) : vu aussi par les jeux en Raw Input, donc par osu! en mode relatif.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMouseMover : IMouseMover
{
    public void Move(int dx, int dy) => InputSender.Send(new NativeMethods.INPUT
    {
        type = NativeMethods.INPUT_MOUSE,
        u = new NativeMethods.InputUnion
        {
            mi = new NativeMethods.MOUSEINPUT { dx = dx, dy = dy, dwFlags = NativeMethods.MOUSEEVENTF_MOVE },
        },
    });
}

/// <summary>
/// Touche réelle du clavier, envoyée par code scan (vue par les jeux en Raw Input).
/// virtualKey : 0x5A pour Z. Dispose relâche la touche si elle est restée enfoncée.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsKeyClickSink : IClickDevice
{
    private readonly ushort _scan;
    private bool _down;

    public WindowsKeyClickSink(ushort virtualKey)
    {
        _scan = (ushort)NativeMethods.MapVirtualKey(virtualKey, NativeMethods.MAPVK_VK_TO_VSC);
        if (_scan == 0) throw new ArgumentException($"Touche inconnue : 0x{virtualKey:X2}", nameof(virtualKey));
    }

    public void Press(double timeMs) { Send(NativeMethods.KEYEVENTF_SCANCODE); _down = true; }

    public void Release(double timeMs)
    {
        if (!_down) return;
        Send(NativeMethods.KEYEVENTF_SCANCODE | NativeMethods.KEYEVENTF_KEYUP);
        _down = false;
    }

    public void Dispose() => Release(0);

    private void Send(uint flags) => InputSender.Send(new NativeMethods.INPUT
    {
        type = NativeMethods.INPUT_KEYBOARD,
        u = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wScan = _scan, dwFlags = flags } },
    });
}

/// <summary>La sortie choisie dans les réglages : souris ou clavier, une seule touche ou en alterné.</summary>
[SupportedOSPlatform("windows")]
public static class ClickOutput
{
    /// <summary>keyOverride (console) : une seule touche imposée, sans alterner.</summary>
    public static IClickDevice Create(AlphaSettings s, char? keyOverride = null)
    {
        if (keyOverride is char forced) return new WindowsKeyClickSink(forced);
        if (s.OutputChar is not char k1)
            return s.Alternate ? new AlternatingClickSink(new WindowsMouseClickSink(), new WindowsMouseClickSink(right: true))
                : new WindowsMouseClickSink();
        if (!s.Alternate || s.OutputChar2 is not char k2 || k2 == k1) return new WindowsKeyClickSink(k1);
        return new AlternatingClickSink(new WindowsKeyClickSink(k1), new WindowsKeyClickSink(k2));
    }

    /// <summary>Description pour les logs et la console, ex. "touches W / X en alterné".</summary>
    public static string Describe(AlphaSettings s, char? keyOverride = null) =>
        keyOverride is char forced ? $"touche {forced}"
        : s.OutputChar is not char k1 ? (s.Alternate ? "clics gauche / droit en alterné" : "clic gauche")
        : s.Alternate && s.OutputChar2 is char k2 && k2 != k1 ? $"touches {k1} / {k2} en alterné"
        : $"touche {k1}";
}

/// <summary>
/// Sécurité : n'appuie que si la fenêtre du jeu est au premier plan (sinon on cliquerait ailleurs).
/// Un appui bloqué bloque aussi son relâchement.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ForegroundGuardSink(IClickSink inner, IntPtr gameWindow) : IClickSink
{
    private bool _pressed;
    public int Blocked { get; private set; }

    public void Press(double timeMs)
    {
        if (!WindowsDesktop.IsForeground(gameWindow)) { Blocked++; return; }
        inner.Press(timeMs);
        _pressed = true;
    }

    public void Release(double timeMs)
    {
        if (!_pressed) return;
        inner.Release(timeMs);
        _pressed = false;
    }
}
