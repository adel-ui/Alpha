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
    /// <summary>
    /// Une frappe en avance n'est faite que si le curseur sort du cercle dans ce délai (ou d'ici deux échantillons).
    /// Plus long, un simple à-coup de la souris passerait pour une sortie et donnerait un 100 pour rien.
    /// </summary>
    public const double ExitLookaheadMs = 4;

    /// <summary>osu! lazer valide la fin d'un slider si le curseur le suit dans ses 36 dernières ms (24 en DT) : marge en deçà.</summary>
    public const double SliderEndMarginMs = 12;

    /// <summary>Marge gardée à l'intérieur de la fenêtre du 300 (imprécision de l'horloge).</summary>
    public const double GreatMarginMs = 4;

    private readonly IReadOnlyList<HitCircle> _notes;
    private readonly AlphaSettings _settings;
    private readonly bool[] _resolved;
    private readonly double[] _closest;
    private readonly List<PressRecord> _presses = new();
    private readonly List<MissRecord> _misses = new();
    private CursorSample? _prev;
    private double? _releaseAt;
    private int _first;

    /// <param name="greatWindowMs">Fenêtre du 300 de la map, en ms réelles (infini si inconnue).</param>
    public AlphaEngine(IReadOnlyList<HitCircle> notes, AlphaSettings? settings = null,
        double greatWindowMs = double.PositiveInfinity)
    {
        _notes = notes;
        _settings = settings ?? new AlphaSettings();
        SafeEarlyMs = Math.Clamp(greatWindowMs - GreatMarginMs, 0, _settings.MaxEarlyMs);
        _resolved = new bool[notes.Count];
        _closest = Enumerable.Repeat(double.PositiveInfinity, notes.Count).ToArray();
        for (int i = 1; i < notes.Count; i++)
            if (notes[i].TimeMs < notes[i - 1].TimeMs)
                throw new ArgumentException("Les notes doivent être triées par temps.", nameof(notes));
    }

    /// <summary>Avance maximale d'une frappe qui donne encore un 300 (ms réelles, bornée par MaxEarlyMs).</summary>
    public double SafeEarlyMs { get; }

    /// <summary>
    /// Vrai quand le curseur est retenu dans l'objet visé (HoldPlanner) : la frappe peut attendre le bon moment,
    /// et que le curseur soit loin du bord. Faux : mieux vaut un 100 qu'un raté.
    /// </summary>
    public bool CursorHeld { get; set; }

    /// <summary>Avec CursorHeld : la main cherche à quitter l'objet. Frapper dès que ça donne un 300, pour la libérer vite.</summary>
    public bool HandLeaving { get; set; }

    /// <summary>
    /// osu! lit le curseur quelques ms après la frappe : trop près du bord, il peut le voir dehors (raté).
    /// Curseur retenu : on attend qu'il soit sous cette fraction du rayon, au plus EdgeWaitMs après la cible.
    /// </summary>
    public const double SafeRadiusFactor = 0.85;
    public const double EdgeWaitMs = 8;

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

    /// <summary>
    /// Le slider frappé et encore en cours, que le joueur doit suivre, ou null. osu! valide sa fin
    /// dans ses dernières ms ; SliderEndMarginMs avant la fin, on peut déjà viser la suite.
    /// </summary>
    public HitCircle? FollowedSlider(double now) =>
        _presses.Count > 0 && _releaseAt is not null
        && _notes[_presses[^1].NoteIndex] is { HasDuration: true, IsSpinner: false } n
        && now < n.EndTimeMs - SliderEndMarginMs ? n : null;

    /// <summary>Marque une note comme déjà jouée (par le joueur, ex. le premier cercle de calage).</summary>
    public void MarkResolved(int index) => _resolved[index] = true;

    /// <summary>Oublie l'appui en cours : à appeler quand la sortie a été relâchée de force.</summary>
    public void ForceRelease() => _releaseAt = null;

    /// <summary>
    /// Revient à l'instant t : les objets frappés ou comptés ratés après t sont à rejouer. À appeler à la reprise
    /// d'une pause, bouton relâché. Retourne le nombre d'objets remis en jeu.
    /// </summary>
    public int Rewind(double t)
    {
        int undone = 0;
        while (_presses.Count > 0 && _presses[^1].PressTimeMs > t)
        {
            Reopen(_presses[^1].NoteIndex);
            _presses.RemoveAt(_presses.Count - 1);
            undone++;
        }
        while (_misses.Count > 0 && LateLimit(_notes[_misses[^1].NoteIndex]) > t)
        {
            Reopen(_misses[^1].NoteIndex);
            _misses.RemoveAt(_misses.Count - 1);
            undone++;
        }
        _prev = null;
        return undone;
    }

    private void Reopen(int index)
    {
        _resolved[index] = false;
        _closest[index] = double.PositiveInfinity;
        _first = Math.Min(_first, index);
    }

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

        if (CursorHeld)
        {
            if (now < target - SafeEarlyMs) return false; // trop tôt pour un 300
            if (HandLeaving) return true;
            if (now < target) return false;
            return Distance(cur, note) <= note.Radius * SafeRadiusFactor || now >= target + EdgeWaitMs;
        }

        // Arrivé à la cible ou en retard mais dans la note : frapper tout de suite.
        if (now >= target) return true;

        // En avance dans la note : attendre la cible, sauf si le curseur est sur le point de sortir.
        var (vx, vy) = Velocity(cur);
        double exitIn = TimeToExit(cur, vx, vy, note);
        double dt = _prev is CursorSample p ? now - p.TimeMs : 0;
        return exitIn <= Math.Min(target - now, Math.Max(ExitLookaheadMs, 2 * dt));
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
