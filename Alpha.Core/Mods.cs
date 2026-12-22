using System.Globalization;

namespace Alpha.Core;

/// <summary>
/// Mods qui changent ce que le moteur doit viser ou quand :
/// HR (Y inversé, cercles plus petits), EZ (cercles plus grands), DT/NC/HT/DC (vitesse).
/// Les autres mods (HD, FL, ...) ne changent rien pour Alpha et sont acceptés sans effet.
/// </summary>
public sealed record GameMods(bool HardRock = false, bool Easy = false, double Rate = 1)
{
    public static readonly GameMods None = new();

    private static readonly HashSet<string> Neutral = new(StringComparer.OrdinalIgnoreCase)
        { "NM", "HD", "FL", "SD", "PF", "NF", "SO", "TD", "CL" };

    /// <summary>Lit "HR,DT" (ou "HRDT"). rateOverride remplace la vitesse des mods (ex. DT réglé à 1.3 dans lazer).</summary>
    public static GameMods Parse(string? text, double? rateOverride = null)
    {
        bool hr = false, ez = false;
        double rate = 1;
        var compact = (text ?? "").Replace(",", "").Replace("+", "").Replace(" ", "");
        if (compact.Length % 2 != 0) throw new FormatException($"Mods invalides : {text}");

        for (int i = 0; i < compact.Length; i += 2)
        {
            var mod = compact.Substring(i, 2).ToUpperInvariant();
            switch (mod)
            {
                case "HR": hr = true; break;
                case "EZ": ez = true; break;
                case "DT" or "NC": rate = 1.5; break;
                case "HT" or "DC": rate = 0.75; break;
                default:
                    if (!Neutral.Contains(mod)) throw new FormatException($"Mod inconnu : {mod}");
                    break;
            }
        }

        if (hr && ez) throw new FormatException("HR et EZ ne peuvent pas être combinés.");
        if (rateOverride is double r)
        {
            if (r <= 0 || r > 4) throw new FormatException($"Vitesse invalide : {r}");
            rate = r;
        }
        return new GameMods(hr, ez, rate);
    }

    public Beatmap Apply(Beatmap map)
    {
        double cs = map.CircleSize, od = map.OverallDifficulty, ar = map.ApproachRate;
        if (HardRock) { cs = Math.Min(cs * 1.3, 10); od = Math.Min(od * 1.4, 10); ar = Math.Min(ar * 1.4, 10); }
        if (Easy) { cs *= 0.5; od *= 0.5; ar *= 0.5; }

        var placed = !HardRock ? map.HitObjects : map.HitObjects
            .Select(o => o with
            {
                Y = PlayfieldMapper.OsuHeight - o.Y,
                Track = o.Track?.Map((x, y) => (x, PlayfieldMapper.OsuHeight - y)),
            })
            .ToList();

        // Piles : comme osu!, après HR et avant la vitesse. Un étage = un dixième de rayon vers le haut à gauche.
        var heights = map.FormatVersion >= 6 ? Stacking.Heights(placed, ar, map.StackLeniency) : new int[placed.Count];
        double step = -(map with { CircleSize = cs }).RadiusOsuPx / 10;
        var objects = placed
            .Select((o, i) =>
            {
                double shift = heights[i] * step;
                return o with
                {
                    X = o.X + shift,
                    Y = o.Y + shift,
                    Track = shift == 0 ? o.Track : o.Track?.Map((x, y) => (x + shift, y + shift)),
                    TimeMs = o.TimeMs / Rate,
                    EndTimeMs = o.EndTimeMs / Rate,
                };
            })
            .ToList();
        return map with { CircleSize = cs, OverallDifficulty = od, ApproachRate = ar, HitObjects = objects };
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (HardRock) parts.Add("HR");
        if (Easy) parts.Add("EZ");
        if (Rate != 1) parts.Add("x" + Rate.ToString("0.##", CultureInfo.InvariantCulture));
        return parts.Count == 0 ? "aucun" : string.Join(" ", parts);
    }
}
