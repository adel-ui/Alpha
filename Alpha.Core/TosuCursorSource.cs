using System.Diagnostics;
using System.Runtime.Versioning;

namespace Alpha.Core;

/// <summary>Pourquoi TosuCursorSource a rendu la main.</summary>
public enum TosuStop
{
    None,
    /// <summary>La partie est finie (résultats, retour au menu) ou tosu ne répond plus.</summary>
    Ended,
    /// <summary>La map a été relancée (le temps est reparti en arrière).</summary>
    Restarted,
    /// <summary>Le jeu est en pause ou charge : le temps de la map ne bouge plus.</summary>
    Paused,
    /// <summary>Alpha est coupé (F8 ou bouton de la fenêtre).</summary>
    Disabled,
    /// <summary>Alpha se ferme.</summary>
    Stopped,
}

/// <summary>
/// Interrupteur d'Alpha, partagé entre la fenêtre (bouton) et le jeu (F8).
/// PollHotkey ne doit être appelé que depuis la boucle de jeu.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AlphaSwitch
{
    private readonly KeyWatcher _f8 = new(VirtualKeys.F8);
    private volatile bool _on = true;

    public bool On
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            Changed?.Invoke(value);
        }
    }

    public event Action<bool>? Changed;

    public void Toggle() => On = !On;

    /// <summary>Bascule si F8 vient d'être appuyé.</summary>
    public void PollHotkey()
    {
        if (_f8.PressedNow()) Toggle();
    }
}

/// <summary>
/// Mode automatique : position réelle de la souris, datée avec le temps de la partie lu par tosu
/// (TosuClock) + AdjustMs (plus = cliquer plus tôt). Rend la main (TryRead faux) à la fin de la partie,
/// à une relance, à une pause, quand Alpha est coupé ou fermé ; StopReason dit pourquoi.
/// Page préc. / suiv. règlent AdjustMs.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TosuCursorSource : ICursorSource
{
    /// <summary>Sans message de tosu depuis ce délai, on considère que le temps est inconnu : pause.</summary>
    public const double MaxSilenceMs = 400;

    private readonly TosuClient _tosu;
    private readonly TosuClock _clock = new();
    private readonly Stopwatch _local;
    private readonly double _rate;
    private readonly double _stepMs;
    private readonly AlphaSwitch _switch;
    private readonly CancellationToken _cancel;
    private readonly KeyWatcher _earlier = new(VirtualKeys.PageUp);
    private readonly KeyWatcher _later = new(VirtualKeys.PageDown);
    private TosuSnapshot? _seen;
    private double _last = double.NegativeInfinity;

    public TosuCursorSource(TosuClient tosu, Stopwatch local, double rate, double adjustMs, double stepMs,
        AlphaSwitch alphaSwitch, CancellationToken cancel = default)
    {
        _tosu = tosu;
        _local = local;
        _rate = rate;
        _stepMs = stepMs;
        _switch = alphaSwitch;
        _cancel = cancel;
        AdjustMs = adjustMs;
    }

    public double AdjustMs { get; set; }
    public TosuStop StopReason { get; private set; }

    /// <summary>Temps de la partie selon Alpha, maintenant (pour le suivi dans le log).</summary>
    public double ClockNow => _clock.Now(_local.Elapsed.TotalMilliseconds) + AdjustMs;

    /// <summary>Chaque nouveau message de tosu pendant la partie.</summary>
    public event Action<TosuSnapshot>? Snapshot;

    /// <summary>Réglage manuel (Page préc. / suiv.) : le pas appliqué.</summary>
    public event Action<double>? ManualAdjust;

    public bool TryRead(out CursorSample sample)
    {
        sample = default;
        Thread.Sleep(1);

        if (!Pump()) return false;
        if (!Running()) { StopReason = TosuStop.Paused; return false; }
        _switch.PollHotkey();
        if (!_switch.On) { StopReason = TosuStop.Disabled; return false; }
        if (_earlier.PressedNow()) { AdjustMs += _stepMs; ManualAdjust?.Invoke(_stepMs); }
        if (_later.PressedNow()) { AdjustMs -= _stepMs; ManualAdjust?.Invoke(-_stepMs); }

        double now = Math.Max(_clock.Now(_local.Elapsed.TotalMilliseconds) + AdjustMs, _last);
        _last = now;
        sample = WindowsDesktop.ReadCursor(now);
        StopReason = TosuStop.None;
        return true;
    }

    /// <summary>Marge sur le temps figé, pour l'imprécision de l'horloge (ms).</summary>
    private const double FrozenMarginMs = 8;

    /// <summary>
    /// Pendant une pause : temps de la map où osu! s'est arrêté. L'horloge d'Alpha l'a dépassé (tosu ne parle que
    /// toutes les 100 ms) : ce qui a été joué après cet instant ne l'a pas été dans osu!.
    /// </summary>
    public double FrozenAtMs { get; private set; } = double.PositiveInfinity;

    /// <summary>Après une pause : attend que le temps de la map reparte. Faux si la partie s'est finie.</summary>
    public bool WaitResume()
    {
        double askedAt = double.NegativeInfinity;
        while (true)
        {
            double now = _local.Elapsed.TotalMilliseconds;
            if (now - askedAt >= 10) { askedAt = now; _tosu.Refresh(); } // départ et reprise saisis à ~15 ms près
            if (_seen is not null) FrozenAtMs = _seen.LiveMs / _rate + AdjustMs + FrozenMarginMs;
            Thread.Sleep(2);
            if (!Pump()) return false;
            if (Running())
            {
                _last = double.NegativeInfinity; // le temps repart d'où osu! s'est arrêté, un peu en arrière du nôtre
                return true;
            }
        }
    }

    /// <summary>Alpha coupé : attend qu'il soit remis (F8 ou bouton). Faux si la partie s'est finie.</summary>
    public bool WaitEnabled()
    {
        while (true)
        {
            Thread.Sleep(5);
            if (!Pump()) return false;
            _switch.PollHotkey();
            if (_switch.On) return true;
        }
    }

    private bool Running()
    {
        if (_seen is null || !_clock.Ready || !_clock.Moved || _clock.Stalled || _seen.Paused) return false;
        if (_local.Elapsed.TotalMilliseconds - _seen.ReceivedAtMs > MaxSilenceMs)
        {
            _clock.ForceResync(); // tosu muet : on ne sait plus où en est la musique
            return false;
        }
        return true;
    }

    /// <summary>Intègre le dernier message de tosu. Faux (et StopReason) si la partie est finie, relancée ou Alpha fermé.</summary>
    private bool Pump()
    {
        if (_cancel.IsCancellationRequested) { StopReason = TosuStop.Stopped; return false; }
        var snap = _tosu.Latest;
        if (snap is null) { StopReason = TosuStop.Ended; return false; }
        if (!ReferenceEquals(snap, _seen))
        {
            _seen = snap;
            if (!snap.IsPlaying) { StopReason = TosuStop.Ended; return false; }
            if (_clock.Update(snap.LiveMs, _rate, snap.ReceivedAtMs)) { StopReason = TosuStop.Restarted; return false; }
            Snapshot?.Invoke(snap);
        }
        else if (!snap.IsPlaying) { StopReason = TosuStop.Ended; return false; }
        return true;
    }
}
