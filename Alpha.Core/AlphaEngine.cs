namespace Alpha.Core;

/// <summary>
/// Décide, échantillon de curseur par échantillon, quand appuyer et relâcher.
/// Notes traitées dans l'ordre temporel ; une note superposée n'est traitée qu'après la précédente.
/// Cercle : appui quand le curseur est dedans, dans la fenêtre de frappe.
/// Slider : idem, puis bouton tenu jusqu'à la fin du slider.
/// Spinner : appui à son début, où que soit le curseur, tenu jusqu'à sa fin.
/// </summary>
public sealed class AlphaEngine
{
    private readonly IReadOnlyList<HitCircle> _notes;
    private readonly AlphaSettings _settings;
    private readonly bool[] _resolved;
    private readonly double[] _closest;
    private readonly List<PressRecord> _presses = new();
    private readonly List<MissRecord> _misses = new();
    private CursorSample? _prev;
    private double? _releaseAt;
    private int _first;

    public AlphaEngine(IReadOnlyList<HitCircle> notes, AlphaSettings? settings = null)
    {
        _notes = notes;
        _settings = settings ?? new AlphaSettings();
        _resolved = new bool[notes.Count];
        _closest = Enumerable.Repeat(double.PositiveInfinity, notes.Count).ToArray();
        for (int i = 1; i < notes.Count; i++)
            if (notes[i].TimeMs < notes[i - 1].TimeMs)
                throw new ArgumentException("Les notes doivent être triées par temps.", nameof(notes));
    }

    public IReadOnlyList<HitCircle> Notes => _notes;
    public IReadOnlyList<PressRecord> Presses => _presses;
    public IReadOnlyList<MissRecord> Misses => _misses;
    public int MissCount => _misses.Count;

    /// <summary>Prochain objet à frapper (pas encore résolu), ou null s'il n'en reste plus.</summary>
    public HitCircle? NextTarget
    {
        get
        {
            int idx = NextUnresolved();
            return idx < 0 ? null : _notes[idx];
        }
    }

    /// <summary>Vrai tant que le moteur tient le bouton enfoncé.</summary>
    public bool IsHolding => _releaseAt is not null;

    /// <summary>Marque une note comme déjà jouée (par le joueur, ex. le premier cercle de calage).</summary>
    public void MarkResolved(int index) => _resolved[index] = true;

    /// <summary>Oublie l'appui en cours : à appeler quand la sortie a été relâchée de force.</summary>
    public void ForceRelease() => _releaseAt = null;

    /// <summary>Donne le prochain échantillon (temps croissant) et reçoit l'action à effectuer.</summary>
    public ActionKind Step(CursorSample cur)
    {
        var result = ActionKind.None;
        double now = cur.TimeMs;

        if (_releaseAt is double releaseAt && now >= releaseAt)
        {
            _releaseAt = null;
            result = ActionKind.Release;
        }

        ExpireMisses(now);
        TrackClosest(cur);

        // Pas de nouvel appui tant que le précédent n'est pas relâché.
        if (_releaseAt is null && result == ActionKind.None)
        {
            int idx = NextUnresolved();
            if (idx >= 0 && ShouldPress(idx, cur))
            {
                var note = _notes[idx];
                _resolved[idx] = true;
                _presses.Add(new PressRecord(idx, now, now - note.TimeMs, Distance(cur, note)));
                _releaseAt = Math.Max(now + _settings.HoldMs, note.EndTimeMs);
                result = ActionKind.Press;
            }
        }

        _prev = cur;
        return result;
    }

    private int NextUnresolved()
    {
        while (_first < _notes.Count && _resolved[_first]) _first++;
        return _first < _notes.Count ? _first : -1;
    }

    /// <summary>Instant après lequel la note ne peut plus être frappée.</summary>
    private double LateLimit(HitCircle n) =>
        n.IsSpinner ? Math.Max(n.EndTimeMs, n.TimeMs + _settings.MaxLateMs) : n.TimeMs + _settings.MaxLateMs;

    private void ExpireMisses(double now)
    {
        for (int i = _first; i < _notes.Count; i++)
        {
            if (LateLimit(_notes[i]) >= now) break;
            if (!_resolved[i])
            {
                _resolved[i] = true;
                _misses.Add(new MissRecord(i, _notes[i].TimeMs, _closest[i]));
            }
        }
    }

    /// <summary>Pour le diagnostic : distance minimale du curseur à l'objet visé, pendant sa fenêtre.</summary>
    private void TrackClosest(CursorSample cur)
    {
        int idx = NextUnresolved();
        if (idx < 0) return;
        var note = _notes[idx];
        if (cur.TimeMs < note.TimeMs - _settings.MaxEarlyMs) return;
        _closest[idx] = Math.Min(_closest[idx], Distance(cur, note));
    }

    private static double Distance(CursorSample cur, HitCircle n)
    {
        double dx = cur.X - n.X, dy = cur.Y - n.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private bool ShouldPress(int idx, CursorSample cur)
    {
        var note = _notes[idx];
        double now = cur.TimeMs;
        double target = note.TimeMs;

        if (now > LateLimit(note)) return false;

        // Spinner : la position ne compte pas, on appuie dès son début.
        if (note.IsSpinner) return now >= target;

        // Fenêtre de frappe : jamais avant MaxEarly, jamais après MaxLate.
        if (now < target - _settings.MaxEarlyMs) return false;
        if (!IsInside(cur.X, cur.Y, note)) return false;

        // Arrivé à la cible ou en retard mais dans la note : frapper tout de suite.
        if (now >= target) return true;

        // En avance dans la note : attendre la cible, sauf si le curseur va sortir avant.
        var (vx, vy) = Velocity(cur);
        double exitIn = TimeToExit(cur, vx, vy, note);
        return exitIn <= target - now;
    }

    private (double vx, double vy) Velocity(CursorSample cur)
    {
        if (_prev is not CursorSample p) return (0, 0);
        double dt = cur.TimeMs - p.TimeMs;
        if (dt <= 0) return (0, 0);
        return ((cur.X - p.X) / dt, (cur.Y - p.Y) / dt);
    }

    private static bool IsInside(double x, double y, HitCircle n)
    {
        double dx = x - n.X, dy = y - n.Y;
        return dx * dx + dy * dy <= n.Radius * n.Radius;
    }

    /// <summary>Temps (ms) avant que le curseur, à vitesse constante, sorte du cercle. Infini si immobile.</summary>
    private static double TimeToExit(CursorSample cur, double vx, double vy, HitCircle n)
    {
        double a = vx * vx + vy * vy;
        if (a <= 1e-12) return double.PositiveInfinity;

        double dx = cur.X - n.X, dy = cur.Y - n.Y;
        double b = 2 * (dx * vx + dy * vy);
        double c = dx * dx + dy * dy - n.Radius * n.Radius; // <= 0 car le curseur est dedans
        double disc = b * b - 4 * a * c;
        if (disc < 0) return double.PositiveInfinity;

        double t = (-b + Math.Sqrt(disc)) / (2 * a);
        return Math.Max(t, 0);
    }
}
