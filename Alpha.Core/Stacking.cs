namespace Alpha.Core;

/// <summary>
/// Notes empilées : osu! décale en diagonale les objets posés au même endroit et proches dans le temps
/// (un dixième de rayon par étage). Même calcul que OsuBeatmapProcessor.applyStacking d'osu! lazer.
/// </summary>
public static class Stacking
{
    private const double StackDistance = 3;

    /// <summary>Hauteur de pile de chaque objet (0 = à sa place). objects : triés, en temps et position de la map.</summary>
    public static int[] Heights(IReadOnlyList<OsuHitObject> objects, double approachRate, double stackLeniency)
    {
        var height = new int[objects.Count];
        double threshold = (int)PreemptMs(approachRate) * stackLeniency;

        for (int i = objects.Count - 1; i > 0; i--)
        {
            int current = i;
            if (height[i] != 0 || objects[i].Kind == HitObjectKind.Spinner) continue;

            if (objects[i].Kind == HitObjectKind.Circle)
            {
                for (int n = i - 1; n >= 0; n--)
                {
                    var o = objects[n];
                    if (o.Kind == HitObjectKind.Spinner) continue;
                    if ((int)objects[current].TimeMs - (int)o.EndTimeMs > threshold) break;

                    // Cercles posés sur la fin d'un slider : ce sont eux qui descendent, le slider reste en place.
                    if (o.Kind == HitObjectKind.Slider && Near(End(o), Start(objects[current])))
                    {
                        int offset = height[current] - height[n] + 1;
                        for (int j = n + 1; j <= i; j++)
                            if (Near(End(o), Start(objects[j]))) height[j] -= offset;
                        break;
                    }

                    if (Near(Start(o), Start(objects[current])))
                    {
                        height[n] = height[current] + 1;
                        current = n;
                    }
                }
            }
            else
            {
                for (int n = i - 1; n >= 0; n--)
                {
                    var o = objects[n];
                    if (o.Kind == HitObjectKind.Spinner) continue;
                    if (objects[current].TimeMs - o.TimeMs > threshold) break;
                    if (Near(End(o), Start(objects[current])))
                    {
                        height[n] = height[current] + 1;
                        current = n;
                    }
                }
            }
        }
        return height;
    }

    /// <summary>Durée d'apparition d'un objet (ms) selon l'AR : 1800 à AR 0, 1200 à AR 5, 450 à AR 10.</summary>
    public static double PreemptMs(double ar) => ar > 5 ? 1200 - 150 * (ar - 5) : 1200 + 120 * (5 - ar);

    private static (double X, double Y) Start(OsuHitObject o) => (o.X, o.Y);
    private static (double X, double Y) End(OsuHitObject o) => o.Track?.BallAt(1) ?? (o.X, o.Y);

    private static bool Near((double X, double Y) a, (double X, double Y) b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy < StackDistance * StackDistance;
    }
}
