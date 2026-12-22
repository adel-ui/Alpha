using System.Globalization;

namespace Alpha.Core;

public enum HitObjectKind
{
    Circle,
    Slider,
    Spinner,
}

/// <summary>Objet en coordonnées osu! (playfield 512×384). EndTimeMs = TimeMs pour un cercle.</summary>
public readonly record struct OsuHitObject(double TimeMs, double X, double Y, HitObjectKind Kind, double EndTimeMs,
    SliderTrack? Track = null)
{
    public bool IsSliderHead => Kind == HitObjectKind.Slider;
}

public sealed record Beatmap(double CircleSize, IReadOnlyList<OsuHitObject> HitObjects)
{
    public string Artist { get; init; } = "";
    public string Title { get; init; } = "";
    public string Version { get; init; } = "";

    /// <summary>OD : précision demandée. 5 par défaut, comme osu!.</summary>
    public double OverallDifficulty { get; init; } = 5;

    /// <summary>AR : vitesse d'apparition (sert au calcul des piles). Absent des vieilles maps : égal à l'OD.</summary>
    public double ApproachRate { get; init; } = 5;
    public double StackLeniency { get; init; } = 0.7;

    /// <summary>Version du format .osu. Avant la 6, osu! empile autrement : pas de décalage appliqué.</summary>
    public int FormatVersion { get; init; } = 14;

    /// <summary>Écart maximal (ms, temps de la map) qui donne encore un 300, d'après l'OD.</summary>
    public double GreatWindowMs => 80 - 6 * OverallDifficulty;

    /// <summary>Rayon d'un cercle en unités osu!, d'après CircleSize.</summary>
    public double RadiusOsuPx => 54.4 - 4.48 * CircleSize;

    public string DisplayName =>
        Title.Length == 0 ? "(sans titre)" : $"{Artist} - {Title} [{Version}]";
}

/// <summary>
/// Lit le format texte .osu : [Metadata], [Difficulty], [TimingPoints], [HitObjects].
/// Garde cercles, sliders (avec leur fin, calculée depuis les timing points) et spinners.
/// </summary>
public static class BeatmapParser
{
    private readonly record struct TimingPoint(double TimeMs, double BeatLength, bool Uninherited);
    private readonly record struct RawSlider(int Index, double TimeMs, int Slides, double Length);

    public static Beatmap ParseFile(string path) => Parse(File.ReadLines(path));

    public static Beatmap Parse(IEnumerable<string> lines)
    {
        double cs = 5, od = 5, sliderMultiplier = 1.4, stackLeniency = 0.7;
        double? ar = null;
        int format = 14;
        string artist = "", title = "", version = "";
        var objects = new List<OsuHitObject>();
        var timing = new List<TimingPoint>();
        var sliders = new List<RawSlider>();
        string section = "";

        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith("//")) continue;
            if (line.StartsWith("osu file format v") && int.TryParse(line["osu file format v".Length..], out var v))
            {
                format = v;
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line;
                continue;
            }

            switch (section)
            {
                case "[General]":
                case "[Metadata]":
                case "[Difficulty]":
                {
                    int colon = line.IndexOf(':');
                    if (colon <= 0) break;
                    var key = line[..colon].Trim();
                    var value = line[(colon + 1)..].Trim();
                    switch (key)
                    {
                        case "Artist": artist = value; break;
                        case "Title": title = value; break;
                        case "Version": version = value; break;
                        case "CircleSize": cs = ParseDouble(value); break;
                        case "ApproachRate": ar = ParseDouble(value); break;
                        case "StackLeniency": stackLeniency = ParseDouble(value); break;
                        case "OverallDifficulty": od = ParseDouble(value); break;
                        case "SliderMultiplier": sliderMultiplier = ParseDouble(value); break;
                    }
                    break;
                }
                case "[TimingPoints]":
                {
                    var p = line.Split(',');
                    if (p.Length < 2) throw new FormatException($"Timing point invalide : {line}");
                    bool uninherited = p.Length <= 6 || p[6].Trim() != "0";
                    timing.Add(new TimingPoint(ParseDouble(p[0]), ParseDouble(p[1]), uninherited));
                    break;
                }
                case "[HitObjects]":
                    ParseHitObject(line, objects, sliders);
                    break;
            }
        }

        ResolveSliderEnds(objects, sliders, timing, sliderMultiplier);
        objects.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return new Beatmap(cs, objects)
        {
            Artist = artist, Title = title, Version = version, OverallDifficulty = od,
            ApproachRate = ar ?? od, StackLeniency = stackLeniency, FormatVersion = format,
        };
    }

    private static void ParseHitObject(string line, List<OsuHitObject> objects, List<RawSlider> sliders)
    {
        var p = line.Split(',');
        if (p.Length < 4) throw new FormatException($"Ligne HitObject invalide : {line}");

        double x = ParseDouble(p[0]), y = ParseDouble(p[1]), time = ParseDouble(p[2]);
        int type = int.Parse(p[3], CultureInfo.InvariantCulture);

        if ((type & 1) != 0)
        {
            objects.Add(new OsuHitObject(time, x, y, HitObjectKind.Circle, time));
        }
        else if ((type & 2) != 0)
        {
            int slides = p.Length > 6 ? int.Parse(p[6], CultureInfo.InvariantCulture) : 1;
            double length = p.Length > 7 ? ParseDouble(p[7]) : 0;
            sliders.Add(new RawSlider(objects.Count, time, Math.Max(slides, 1), length));
            var track = p.Length > 5 ? SliderTrack.Parse(x, y, p[5], length, Math.Max(slides, 1)) : null;
            objects.Add(new OsuHitObject(time, x, y, HitObjectKind.Slider, time, track));
        }
        else if ((type & 8) != 0)
        {
            double end = p.Length > 5 ? ParseDouble(p[5]) : time;
            objects.Add(new OsuHitObject(time, x, y, HitObjectKind.Spinner, Math.Max(end, time)));
        }
        // Autres types (hold notes mania) : ignorés.
    }

    /// <summary>Durée = longueur × passages / (SliderMultiplier × 100 × SV) × durée d'un temps.</summary>
    private static void ResolveSliderEnds(List<OsuHitObject> objects, List<RawSlider> sliders,
        List<TimingPoint> timing, double sliderMultiplier)
    {
        if (sliders.Count == 0 || sliderMultiplier <= 0) return;

        // À temps égal, le point non hérité passe avant le point hérité (qui fixe le SV).
        var points = timing.OrderBy(t => t.TimeMs).ThenBy(t => t.Uninherited ? 0 : 1).ToList();
        var firstUninherited = points.FirstOrDefault(t => t.Uninherited && t.BeatLength > 0);
        if (firstUninherited.BeatLength <= 0) return; // pas de BPM : on garde les sliders comme des cercles

        foreach (var s in sliders)
        {
            double beat = firstUninherited.BeatLength, sv = 1;
            foreach (var t in points)
            {
                if (t.TimeMs > s.TimeMs) break;
                if (t.Uninherited)
                {
                    if (t.BeatLength > 0) beat = t.BeatLength;
                    sv = 1;
                }
                else if (t.BeatLength < 0)
                {
                    sv = Math.Clamp(-100 / t.BeatLength, 0.1, 10);
                }
            }

            double duration = s.Length * s.Slides / (sliderMultiplier * 100 * sv) * beat;
            var o = objects[s.Index];
            objects[s.Index] = o with { EndTimeMs = s.TimeMs + Math.Max(duration, 0) };
        }
    }

    private static double ParseDouble(string s) =>
        double.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
}

/// <summary>
/// Convertit les coordonnées osu! (512×384) en pixels écran, comme osu! lazer :
/// le playfield est une zone 4:3 qui tient dans 80 % de la fenêtre, centrée,
/// puis décalée vers le bas de ShiftOsuPx (8 px osu! en jeu, comme osu! stable).
/// Left / Top : coin haut-gauche de la zone cliente de la fenêtre du jeu sur l'écran.
/// </summary>
public sealed record PlayfieldMapper(
    double ScreenWidth, double ScreenHeight, double ShiftOsuPx = 0, double Left = 0, double Top = 0)
{
    public const double OsuWidth = 512, OsuHeight = 384, SizeAdjust = 0.8;

    public static PlayfieldMapper For(ScreenArea area, double shiftOsuPx) =>
        new(area.Width, area.Height, shiftOsuPx, area.Left, area.Top);

    public double Scale => Math.Min(ScreenWidth * SizeAdjust / OsuWidth, ScreenHeight * SizeAdjust / OsuHeight);
    public double OriginX => Left + (ScreenWidth - OsuWidth * Scale) / 2;
    public double OriginY => Top + (ScreenHeight - OsuHeight * Scale) / 2 + ShiftOsuPx * Scale;

    public (double X, double Y) ToScreen(double osuX, double osuY) =>
        (OriginX + osuX * Scale, OriginY + osuY * Scale);

    public IReadOnlyList<HitCircle> ToCircles(Beatmap map)
    {
        double r = map.RadiusOsuPx * Scale;
        return map.HitObjects
            .Select(o =>
            {
                var (x, y) = ToScreen(o.X, o.Y);
                return new HitCircle(o.TimeMs, x, y, r, o.EndTimeMs, o.Kind == HitObjectKind.Spinner, o.Track?.Map(ToScreen));
            })
            .ToList();
    }
}
