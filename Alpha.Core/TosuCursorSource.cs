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
    /// <summary>Le joueur a coupé Alpha avec F8.</summary>
    Disabled,
}

/// <summary>
/// Mode automatique : position réelle de la souris, datée avec le temps de la partie lu par tosu
/// (TosuClock) + AdjustMs (plus = cliquer plus tôt). Rend la main (TryRead faux) à la fin de la partie,
/// à une relance, à une pause ou sur F8 ; StopReason dit pourquoi. Page préc. / suiv. règlent AdjustMs.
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
    private readonly KeyWatcher _earlier = new(VirtualKeys.PageUp);
    private readonly KeyWatcher _later = new(VirtualKeys.PageDown);
    private readonly KeyWatcher _toggle = new(VirtualKeys.F8);
    private TosuSnapshot? _seen;
    private double _last = double.NegativeInfinity;

    public TosuCursorSource(TosuClient tosu, Stopwatch local, double rate, double adjustMs, double stepMs)
    {
        _tosu = tosu;
        _local = local;
        _rate = rate;
        _stepMs = stepMs;
        AdjustMs = adjustMs;
    }

    public double AdjustMs { get; set; }
    public TosuStop StopReason { get; private set; }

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
        if (_toggle.PressedNow()) { StopReason = TosuStop.Disabled; return false; }
        if (_earlier.PressedNow()) { AdjustMs += _stepMs; ManualAdjust?.Invoke(_stepMs); }
        if (_later.PressedNow()) { AdjustMs -= _stepMs; ManualAdjust?.Invoke(-_stepMs); }

        double now = Math.Max(_clock.Now(_local.Elapsed.TotalMilliseconds) + AdjustMs, _last);
        _last = now;
        sample = WindowsDesktop.ReadCursor(now);
        StopReason = TosuStop.None;
        return true;
    }

    /// <summary>Après une pause : attend que le temps de la map reparte. Faux si la partie s'est finie.</summary>
    public bool WaitResume()
    {
        while (true)
        {
            Thread.Sleep(2);
            if (!Pump()) return false;
            if (Running()) return true;
        }
    }

    /// <summary>Après F8 : attend un nouvel appui sur F8. Faux si la partie s'est finie entre-temps.</summary>
    public bool WaitEnabled()
    {
        while (true)
        {
            Thread.Sleep(5);
            if (!Pump()) return false;
            if (_toggle.PressedNow()) return true;
        }
    }

    private bool Running()
    {
        if (_seen is null || !_clock.Ready || _clock.Stalled || _seen.Paused) return false;
        if (_local.Elapsed.TotalMilliseconds - _seen.ReceivedAtMs > MaxSilenceMs)
        {
            _clock.ForceResync(); // tosu muet : on ne sait plus où en est la musique
            return false;
        }
        return true;
    }

    /// <summary>Intègre le dernier message de tosu. Faux (et StopReason) si la partie est finie ou relancée.</summary>
    private bool Pump()
    {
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
