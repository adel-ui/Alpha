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
/// donc il ralentit en arrivant. Pendant un slider, l'aide attend sa fin et laisse la place à SliderPlanner.
/// Il se superpose à la main du joueur, qui garde la main.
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
/// Retenue du curseur (avec RIG 1), pendant la frappe : le curseur est dans le cercle, il y reste, loin du bord,
/// jusqu'à SettleMs après la frappe (osu! lit sa position un peu après Alpha). Seul le dépassement est annulé.
/// Si la main cherche à partir, le moteur frappe dès que ça donne un 300 : elle est libre aussitôt après.
/// </summary>
public static class HoldPlanner
{
    /// <summary>Durée de la retenue après la frappe (ms).</summary>
    public const double SettleMs = 12;

    /// <summary>Le curseur est gardé dans cette fraction du rayon.</summary>
    public const double InnerFactor = 0.7;

    /// <summary>handX / handY : déplacement attendu de la main d'ici le prochain échantillon (px).</summary>
    public static (double X, double Y) Plan(CursorSample cur, HitCircle note, double handX, double handY) =>
        KeepWithin(cur, note.X, note.Y, note.Radius * InnerFactor, handX, handY);

    /// <summary>Déplacement qui ramène le curseur à la distance max du point (x, y) ; (0, 0) s'il y est déjà.</summary>
    public static (double X, double Y) KeepWithin(CursorSample cur, double x, double y, double max, double handX, double handY)
    {
        double px = cur.X + handX - x, py = cur.Y + handY - y;
        double d = Math.Sqrt(px * px + py * py);
        if (d <= max) return (0, 0);
        double back = 1 - max / d;
        double mx = -px * back, my = -py * back;
        double m = Math.Sqrt(mx * mx + my * my);
        if (m > Rig1Planner.MaxStepPx) { mx *= Rig1Planner.MaxStepPx / m; my *= Rig1Planner.MaxStepPx / m; }
        return (mx, my);
    }
}

/// <summary>
/// RIG 1 pendant un slider : garde le curseur assez près de la balle pour qu'osu! le compte comme suivi.
/// Près de la balle, la main est libre ; au-delà de la limite, seul le dépassement est annulé.
/// </summary>
public static class SliderPlanner
{
    /// <summary>Distance permise à la balle, en rayons de cercle. osu! décroche à 2,4 : toujours en deçà, même à faible force.</summary>
    public static double LimitFactor(double strength) => 2 - Math.Clamp(strength, 0, 1);

    /// <summary>strength : 0 à 1. ball : la balle au prochain échantillon. handX / handY : geste attendu d'ici là (px).</summary>
    public static (double X, double Y) Plan(CursorSample cur, (double X, double Y) ball, double radius,
        double handX, double handY, double strength) =>
        strength <= 0 ? (0, 0)
            : HoldPlanner.KeepWithin(cur, ball.X, ball.Y, radius * LimitFactor(strength), handX, handY);
}

/// <summary>
/// Aide aux spinners : pendant un spinner, fait tourner le curseur autour de son centre, sur un cercle bien rond
/// (rayon tiré vers OrbitRadius) et plus vite (jusqu'à MaxTurnsPerSec tours/s à 100 %), dans le sens où tourne déjà
/// le joueur. Le mouvement s'ajoute à celui de la main.
/// </summary>
public static class SpinPlanner
{
    /// <summary>Vitesse de rotation ajoutée à 100 % : 8 tours/s (≈ 480 tr/min).</summary>
    public const double MaxTurnsPerSec = 8;

    /// <summary>Rayon de rotation visé (px écran) : un peu plus grand qu'un cercle de la map.</summary>
    public static double OrbitRadius(HitCircle spinner) => Math.Max(spinner.Radius * 1.25, 40);

    /// <summary>Retard maximal toléré entre le curseur et l'angle visé (au-delà, l'angle visé attend le curseur).</summary>
    public const double MaxLagRad = Math.PI / 2;

    /// <summary>
    /// Déplacement pour cet échantillon. strength : 0 à 1. dir : +1 ou -1, sens de rotation (angle écran).
    /// phase : angle visé, gardé d'un échantillon à l'autre (null au début du spinner).
    /// L'angle visé avance à vitesse garantie (strength × MaxTurnsPerSec) : si un déplacement a été moins efficace
    /// que prévu (accélération du pointeur Windows, main qui freine), l'écart est rattrapé au suivant. Le joueur
    /// n'est jamais freiné : s'il tourne plus vite, l'angle visé le suit. Tout seul, le curseur tourne donc à cette vitesse.
    /// Retourne (0, 0) hors du spinner.
    /// </summary>
    public static (double X, double Y) Plan(CursorSample cur, HitCircle spinner, double dtMs, double strength, int dir,
        ref double? phase)
    {
        if (strength <= 0 || dtMs <= 0 || !spinner.IsSpinner) return (0, 0);
        if (cur.TimeMs < spinner.TimeMs || cur.TimeMs > spinner.EndTimeMs) return (0, 0);

        double dt = Math.Min(dtMs, Rig1Planner.MaxDtMs);
        int sign = dir >= 0 ? 1 : -1;
        double ox = cur.X - spinner.X, oy = cur.Y - spinner.Y;
        double r = Math.Sqrt(ox * ox + oy * oy);
        double theta = r < 1 ? phase ?? 0 : Math.Atan2(oy, ox);

        // Avance de l'angle visé par rapport au curseur, dans le sens de rotation.
        double target = phase ?? theta;
        double lead = WrapPi(target - theta) * sign;
        if (lead < 0) target = theta;                                  // le joueur est en avance : on le suit
        else if (lead > MaxLagRad) target = theta + sign * MaxLagRad;  // trop de retard : on ne tire pas en travers
        target += sign * strength * MaxTurnsPerSec * 2 * Math.PI / 1000 * dt;
        phase = WrapPi(target);

        // Arrondir : rayon ramené vers l'orbite.
        double pull = Math.Min(1, strength * (1 - Math.Exp(-dt / 25)));
        double newR = r + (OrbitRadius(spinner) - r) * pull;

        double mx = spinner.X + newR * Math.Cos(target) - cur.X;
        double my = spinner.Y + newR * Math.Sin(target) - cur.Y;
        double m = Math.Sqrt(mx * mx + my * my);
        if (m > Rig1Planner.MaxStepPx) { mx *= Rig1Planner.MaxStepPx / m; my *= Rig1Planner.MaxStepPx / m; }
        return (mx, my);
    }

    /// <summary>Sens de rotation entre deux échantillons (+1 / -1) ; garde current si le curseur n'a pas tourné.</summary>
    public static int Direction(CursorSample prev, CursorSample cur, HitCircle spinner, int current)
    {
        double px = prev.X - spinner.X, py = prev.Y - spinner.Y, cx = cur.X - spinner.X, cy = cur.Y - spinner.Y;
        if (px * px + py * py < 25 || cx * cx + cy * cy < 25) return current; // trop près du centre : angle instable
        double d = WrapPi(Math.Atan2(cy, cx) - Math.Atan2(py, px));
        if (Math.Abs(d) < 0.01) return current;
        return d > 0 ? 1 : -1;
    }

    /// <summary>Angle ramené dans ]-π, π].</summary>
    private static double WrapPi(double a)
    {
        a %= 2 * Math.PI;
        if (a > Math.PI) a -= 2 * Math.PI;
        else if (a <= -Math.PI) a += 2 * Math.PI;
        return a;
    }
}

/// <summary>
/// Décore la source de curseur de la partie : à chaque lecture, applique l'aide qui convient.
/// Pendant un spinner : aide aux spinners (SpinStrength). Sinon : RIG 1 (Rig1Strength), qui suit le slider en cours
/// ou va vers le prochain cercle.
/// Les forces sont relues dans les réglages à chaque échantillon : elles se changent en pleine partie.
/// active : false si osu! n'est pas au premier plan (on ne bouge pas la souris ailleurs).
/// </summary>
public sealed class Rig1CursorSource(ICursorSource inner, AlphaEngine engine, SettingsStore store, IMouseMover mover,
    Func<bool>? active = null) : ICursorSource
{
    private CursorSample? _last;
    private int _movedX, _movedY;    // déplacement envoyé à l'échantillon précédent (à retirer du geste de la main)
    private double _heldNote = double.NaN; // objet dans lequel le curseur est retenu (son TimeMs)

    /// <summary>Nombre d'objets sur lesquels le curseur a été retenu (pour le log).</summary>
    public int HeldNotes { get; private set; }

    private double _aidedSlider = double.NaN; // dernier slider rattrapé (son TimeMs)

    /// <summary>Nombre de sliders sur lesquels le curseur a été ramené vers la balle (pour le log).</summary>
    public int AidedSliders { get; private set; }

    private double _carryX, _carryY; // fractions de pixel gardées d'un échantillon à l'autre
    private int _scan;               // premier objet pas encore dépassé (recherche du spinner en cours)
    private int _spinDir = 1;
    private double? _spinPhase;      // angle visé dans le spinner en cours
    private double _spinOf = double.NaN; // début du spinner auquel _spinPhase se rapporte

    /// <summary>Le spinner en cours à l'instant t, ou null. Le temps avance : la recherche reprend où elle s'était arrêtée.</summary>
    private HitCircle? ActiveSpinner(double t)
    {
        var notes = engine.Notes;
        while (_scan < notes.Count && notes[_scan].TimeMs <= t && (!notes[_scan].IsSpinner || notes[_scan].EndTimeMs < t))
            _scan++;
        return _scan < notes.Count && notes[_scan].IsSpinner && notes[_scan].TimeMs <= t ? notes[_scan] : null;
    }

    public bool TryRead(out CursorSample sample)
    {
        if (!inner.TryRead(out sample)) return false;

        var settings = store.Current;
        double dx = 0, dy = 0;
        int sentX = 0, sentY = 0;
        engine.CursorHeld = engine.HandLeaving = false;
        if (_last is CursorSample last && sample.TimeMs >= last.TimeMs && (active is null || active()))
        {
            double dt = sample.TimeMs - last.TimeMs;
            double handX = sample.X - last.X - _movedX, handY = sample.Y - last.Y - _movedY;
            if (ActiveSpinner(sample.TimeMs) is HitCircle spinner)
            {
                if (_spinOf != spinner.TimeMs) { _spinOf = spinner.TimeMs; _spinPhase = null; } // nouveau spinner
                int dir = SpinPlanner.Direction(last, sample, spinner, _spinDir);
                if (dir != _spinDir) { _spinDir = dir; _spinPhase = null; } // le joueur change de sens : on repart de lui
                (dx, dy) = SpinPlanner.Plan(sample, spinner, dt, settings.SpinStrength / 100, _spinDir, ref _spinPhase);
            }
            else if (settings.Rig1Strength > 0 && JustPressed(sample.TimeMs) is HitCircle pressed)
                (dx, dy) = HoldPlanner.Plan(sample, pressed, handX, handY);
            else if (settings.Rig1Strength > 0 && engine.FollowedSlider(sample.TimeMs) is HitCircle slider)
            {
                if (slider.Track is not null) // tracé illisible : la main reste seule
                    (dx, dy) = SliderPlanner.Plan(sample, slider.BallAt(sample.TimeMs + Math.Min(dt, Rig1Planner.MaxDtMs)),
                        slider.Radius, handX, handY, settings.Rig1Strength / 100);
                if ((dx != 0 || dy != 0) && _aidedSlider != slider.TimeMs) { _aidedSlider = slider.TimeMs; AidedSliders++; }
            }
            else if (settings.Rig1Strength > 0 && engine.NextTarget is HitCircle note)
            {
                if (ShouldHold(sample, note, settings))
                {
                    engine.CursorHeld = true;
                    (dx, dy) = HoldPlanner.Plan(sample, note, handX, handY);
                    engine.HandLeaving = (dx != 0 || dy != 0)
                        && handX * (sample.X - note.X) + handY * (sample.Y - note.Y) > 0;
                    if ((dx != 0 || dy != 0) && _heldNote != note.TimeMs) { _heldNote = note.TimeMs; HeldNotes++; }
                }
                else (dx, dy) = Rig1Planner.Plan(sample, note, dt, settings.Rig1Strength / 100, settings.MaxLateMs);
            }
        }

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
                (sentX, sentY) = (ix, iy);
                _carryX -= ix;
                _carryY -= iy;
            }
        }
        _last = sample;
        (_movedX, _movedY) = (sentX, sentY);
        return true;
    }

    /// <summary>L'objet frappé il y a moins de SettleMs, ou null.</summary>
    private HitCircle? JustPressed(double now) =>
        engine.Presses.Count > 0 && engine.Presses[^1] is var p && now - p.PressTimeMs < HoldPlanner.SettleMs
        && engine.Notes[p.NoteIndex] is { IsSpinner: false } n ? n : null;

    /// <summary>
    /// Vrai pendant la fenêtre de frappe, si le curseur est dans l'objet
    /// (ou vient d'en être retenu : un geste brusque peut l'en sortir le temps d'un échantillon).
    /// </summary>
    private bool ShouldHold(CursorSample cur, HitCircle note, AlphaSettings settings)
    {
        if (note.IsSpinner || cur.TimeMs < note.TimeMs - settings.MaxEarlyMs || cur.TimeMs > note.TimeMs + settings.MaxLateMs)
            return false;
        double dx = cur.X - note.X, dy = cur.Y - note.Y;
        return _heldNote == note.TimeMs || dx * dx + dy * dy <= note.Radius * note.Radius;
    }
}
