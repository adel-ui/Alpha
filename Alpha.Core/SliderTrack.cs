using System.Globalization;

namespace Alpha.Core;

/// <summary>
/// Tracé d'un slider : ligne brisée, longueur utile et nombre de passages (2 = un aller-retour).
/// Sert à savoir où est la balle à chaque instant.
/// </summary>
public sealed class SliderTrack
{
    private const int CurveSteps = 48;

    private readonly (double X, double Y)[] _points;
    private readonly double[] _at; // distance parcourue à chaque point

    private SliderTrack((double X, double Y)[] points, double[] at, int slides)
    {
        _points = points;
        _at = at;
        Slides = slides;
    }

    public int Slides { get; }
    public double Length => _at[^1];

    /// <summary>
    /// Lit la courbe d'un slider ("P|x:y|x:y", types L, P, B, C) à partir de sa tête. length : longueur donnée par
    /// la map (la courbe est coupée ou prolongée, comme dans osu!). Null si la courbe est illisible : pas d'aide sur ce slider.
    /// </summary>
    public static SliderTrack? Parse(double headX, double headY, string curve, double length, int slides)
    {
        var path = new List<(double X, double Y)> { (headX, headY) };
        var segment = new List<(double X, double Y)> { (headX, headY) };
        char kind = 'B';
        foreach (var token in curve.Split('|'))
        {
            if (token.Length == 0) return null;
            if (char.IsAsciiLetter(token[0]))
            {
                // lazer peut enchaîner plusieurs types dans un même slider : le dernier point sert de départ au suivant.
                if (segment.Count > 1) { Flatten(kind, segment, path); segment = [segment[^1]]; }
                kind = char.ToUpperInvariant(token[0]);
                continue;
            }
            var xy = token.Split(':');
            if (xy.Length != 2
                || !double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) return null;
            segment.Add((x, y));
        }
        Flatten(kind, segment, path);
        return Create(path, length, slides);
    }

    /// <summary>Position de la balle ; progress : 0 au début du slider, 1 à sa fin (tous passages compris).</summary>
    public (double X, double Y) BallAt(double progress)
    {
        double p = Math.Clamp(progress, 0, 1) * Slides;
        int pass = Math.Min((int)p, Slides - 1);
        double f = p - pass;
        double d = (pass % 2 == 0 ? f : 1 - f) * Length;

        int i = Array.BinarySearch(_at, d);
        if (i >= 0) return _points[i];
        i = Math.Clamp(~i, 1, _points.Length - 1);
        double u = (d - _at[i - 1]) / (_at[i] - _at[i - 1]);
        var (a, b) = (_points[i - 1], _points[i]);
        return (a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);
    }

    /// <summary>Le même tracé dans d'autres coordonnées (écran, ou Y inversé en HR).</summary>
    public SliderTrack Map(Func<double, double, (double X, double Y)> transform)
    {
        var pts = _points.Select(p => transform(p.X, p.Y)).ToArray();
        return new SliderTrack(pts, Distances(pts), Slides);
    }

    private static SliderTrack? Create(List<(double X, double Y)> path, double length, int slides)
    {
        // Points confondus retirés : chaque morceau a une longueur non nulle.
        var pts = new List<(double X, double Y)> { path[0] };
        foreach (var p in path.Skip(1))
            if (Dist(pts[^1], p) > 1e-6) pts.Add(p);
        if (pts.Count < 2) return null;

        if (length > 0)
        {
            double done = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                double d = Dist(pts[i - 1], pts[i]);
                // Coupe ici si la longueur est atteinte ; prolonge le dernier morceau si la courbe est trop courte.
                if (done + d >= length || i == pts.Count - 1)
                {
                    double u = (length - done) / d;
                    var (a, b) = (pts[i - 1], pts[i]);
                    pts[i] = (a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);
                    pts.RemoveRange(i + 1, pts.Count - i - 1);
                    break;
                }
                done += d;
            }
        }
        var array = pts.ToArray();
        return new SliderTrack(array, Distances(array), Math.Max(slides, 1));
    }

    private static double[] Distances((double X, double Y)[] pts)
    {
        var at = new double[pts.Length];
        for (int i = 1; i < pts.Length; i++) at[i] = at[i - 1] + Dist(pts[i - 1], pts[i]);
        return at;
    }

    private static void Flatten(char kind, List<(double X, double Y)> p, List<(double X, double Y)> output)
    {
        if (p.Count < 2) return;
        switch (kind)
        {
            case 'L':
                output.AddRange(p.Skip(1));
                return;
            case 'P' when p.Count == 3 && Arc(p, output):
                return;
            case 'C':
                Catmull(p, output);
                return;
        }

        // Bézier : un point doublé sépare deux courbes.
        var part = new List<(double X, double Y)> { p[0] };
        for (int i = 1; i < p.Count; i++)
        {
            if (p[i] == p[i - 1])
            {
                Bezier(part, output);
                part.Clear();
            }
            part.Add(p[i]);
        }
        Bezier(part, output);
    }

    private static void Bezier(List<(double X, double Y)> p, List<(double X, double Y)> output)
    {
        if (p.Count < 2) return;
        if (p.Count == 2) { output.Add(p[1]); return; }
        var q = new (double X, double Y)[p.Count];
        for (int k = 1; k <= CurveSteps; k++)
        {
            double u = (double)k / CurveSteps;
            p.CopyTo(q);
            for (int n = q.Length - 1; n > 0; n--)
                for (int i = 0; i < n; i++)
                    q[i] = (q[i].X + (q[i + 1].X - q[i].X) * u, q[i].Y + (q[i + 1].Y - q[i].Y) * u);
            output.Add(q[0]);
        }
    }

    /// <summary>Arc de cercle par trois points. Faux s'ils sont alignés (tracé alors comme une Bézier, donc droit).</summary>
    private static bool Arc(List<(double X, double Y)> p, List<(double X, double Y)> output)
    {
        var (a, b, c) = (p[0], p[1], p[2]);
        double d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        if (Math.Abs(d) < 1e-3) return false;
        double a2 = a.X * a.X + a.Y * a.Y, b2 = b.X * b.X + b.Y * b.Y, c2 = c.X * c.X + c.Y * c.Y;
        double ox = (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d;
        double oy = (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d;
        double r = Dist(a, (ox, oy)), start = Math.Atan2(a.Y - oy, a.X - ox);
        double end = Math.Atan2(c.Y - oy, c.X - ox);
        double turn = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) > 0 ? 1 : -1;
        double sweep = (end - start) * turn;
        while (sweep <= 0) sweep += 2 * Math.PI;
        for (int k = 1; k <= CurveSteps; k++)
        {
            double angle = start + turn * sweep * k / CurveSteps;
            output.Add((ox + r * Math.Cos(angle), oy + r * Math.Sin(angle)));
        }
        return true;
    }

    private static void Catmull(List<(double X, double Y)> p, List<(double X, double Y)> output)
    {
        for (int i = 0; i < p.Count - 1; i++)
        {
            var b = p[i];
            var c = p[i + 1];
            var a = i > 0 ? p[i - 1] : b;
            var d = i < p.Count - 2 ? p[i + 2] : (X: 2 * c.X - b.X, Y: 2 * c.Y - b.Y);
            for (int k = 1; k <= CurveSteps; k++)
            {
                double t = (double)k / CurveSteps;
                output.Add((Spline(a.X, b.X, c.X, d.X, t), Spline(a.Y, b.Y, c.Y, d.Y, t)));
            }
        }
    }

    private static double Spline(double a, double b, double c, double d, double t) =>
        0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);

    private static double Dist((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
