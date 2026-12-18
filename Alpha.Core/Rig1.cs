namespace Alpha.Core;

/// <summary>Envoie un déplacement relatif de la souris (pixels entiers).</summary>
public interface IMouseMover
{
    void Move(int dx, int dy);
}

/// <summary>
/// RIG 1 : aide au curseur. Quand le prochain cercle est proche dans le temps et que le curseur est
/// encore en dehors, il glisse doucement vers le centre, à la force réglée (0 à 100 %).
/// Le mouvement est une fraction de la distance restante à chaque instant (décroissance exponentielle),
/// donc il ralentit en arrivant. Il se superpose à la main du joueur, qui garde la main.
/// </summary>
public static class Rig1Planner
{
    /// <summary>Avant ce délai, l'aide ne démarre pas : le cercle est encore trop loin dans le temps.</summary>
    public const double LeadMs = 300;

    /// <summary>Déplacement maximal par échantillon (px), pour ne jamais secouer le curseur.</summary>
    public const double MaxStepPx = 40;

    /// <summary>Intervalle maximal pris en compte entre deux échantillons (une pause ne doit pas tout déplacer d'un coup).</summary>
    public const double MaxDtMs = 10;

    /// <summary>
    /// Déplacement à appliquer pour cet échantillon. strength : 0 à 1. Retourne (0, 0) si rien à faire.
    /// </summary>
    public static (double X, double Y) Plan(CursorSample cur, HitCircle note, double dtMs, double strength, double maxLateMs)
    {
        if (strength <= 0 || note.IsSpinner || dtMs <= 0) return (0, 0);

        double timeLeft = note.TimeMs - cur.TimeMs;
        if (timeLeft > LeadMs || cur.TimeMs > note.TimeMs + maxLateMs) return (0, 0);

        double dx = note.X - cur.X, dy = note.Y - cur.Y;
        if (dx * dx + dy * dy <= note.Radius * note.Radius) return (0, 0); // déjà dedans : le moteur clique

        // Temps caractéristique : plus on est proche de l'objet, plus le mouvement est rapide.
        double tau = Math.Clamp(Math.Max(timeLeft, 0) / 3, 10, 150);
        double f = Math.Min(1, (1 - Math.Exp(-Math.Min(dtMs, MaxDtMs) / tau)) * strength);
        double mx = dx * f, my = dy * f;

        double m = Math.Sqrt(mx * mx + my * my);
        if (m > MaxStepPx) { mx *= MaxStepPx / m; my *= MaxStepPx / m; }
        return (mx, my);
    }
}

/// <summary>
/// Décore la source de curseur de la partie : à chaque lecture, pousse le curseur vers le prochain cercle
/// si RIG 1 est active. La force est relue dans les réglages à chaque échantillon : elle se change en pleine partie.
/// active : false si osu! n'est pas au premier plan (on ne bouge pas la souris ailleurs).
/// </summary>
public sealed class Rig1CursorSource(ICursorSource inner, AlphaEngine engine, SettingsStore store, IMouseMover mover,
    Func<bool>? active = null) : ICursorSource
{
    private double? _last;
    private double _carryX, _carryY; // fractions de pixel gardées d'un échantillon à l'autre

    public bool TryRead(out CursorSample sample)
    {
        if (!inner.TryRead(out sample)) return false;

        var settings = store.Current;
        double strength = settings.Rig1Strength / 100;
        double dx = 0, dy = 0;
        if (strength > 0 && _last is double last && (active is null || active()) && engine.NextTarget is HitCircle note)
            (dx, dy) = Rig1Planner.Plan(sample, note, sample.TimeMs - last, strength, settings.MaxLateMs);

        if (dx == 0 && dy == 0)
        {
            // Aide au repos : on oublie les fractions restantes (sinon elles pousseraient vers l'ancienne cible).
            _carryX = _carryY = 0;
        }
        else
        {
            _carryX += dx;
            _carryY += dy;
            int ix = (int)Math.Truncate(_carryX), iy = (int)Math.Truncate(_carryY);
            if (ix != 0 || iy != 0)
            {
                mover.Move(ix, iy);
                _carryX -= ix;
                _carryY -= iy;
            }
        }
        _last = sample.TimeMs;
        return true;
    }
}
