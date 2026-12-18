using System.Globalization;
using System.Text.Json;

namespace Alpha.Core;

/// <summary>
/// Journal d'une partie : "alpha-AAAA-MM-JJ_HH-mm-ss.log" dans le dossier des logs
/// (ou dans %TEMP% si ce dossier n'est pas accessible en écriture).
/// </summary>
public sealed class SessionLog : IDisposable
{
    private readonly StreamWriter _w;

    private SessionLog(string path)
    {
        FilePath = path;
        _w = new StreamWriter(path, append: false) { AutoFlush = true };
    }

    public string FilePath { get; }

    /// <summary>Dossier des logs par défaut : "Alpha logs" à côté de l'exe.</summary>
    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "Alpha logs");

    public static SessionLog Create(string? directory = null)
    {
        var name = $"alpha-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log";
        foreach (var dir in new[] { directory ?? DefaultDirectory, Path.GetTempPath() })
        {
            try
            {
                Directory.CreateDirectory(dir);
                return new SessionLog(Path.Combine(dir, name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        throw new IOException("Impossible de créer le fichier de log.");
    }

    public void Line(string text) =>
        _w.WriteLine($"[{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}] {text}");

    public void Settings(AlphaSettings s) => Line("Réglages : " + JsonSerializer.Serialize(s));

    public void Map(LazerSession.Loaded loaded)
    {
        Line($"Map : {loaded.Map.DisplayName}");
        Line($"Fichier : {loaded.OsuFilePath}");
        Line($"Objets : {loaded.Map.HitObjects.Count}, CS {loaded.Map.CircleSize:0.##}, mods {loaded.Mods}");
    }

    public void Mapping(ScreenArea area, bool windowFound, PlayfieldMapper m) =>
        Line($"Zone de jeu : {(windowFound ? "fenêtre osu!" : "écran principal")} " +
             $"x={area.Left:F0} y={area.Top:F0} {area.Width:F0}×{area.Height:F0} ; " +
             $"échelle {m.Scale:F4}, origine playfield ({m.OriginX:F1}, {m.OriginY:F1})");

    /// <summary>Détail objet par objet, dans l'ordre de la map.</summary>
    public void Details(AlphaEngine engine)
    {
        var presses = engine.Presses.ToDictionary(p => p.NoteIndex);
        var misses = engine.Misses.ToDictionary(m => m.NoteIndex);

        Line("Détail (n°, type, cible ms, résultat) :");
        for (int i = 0; i < engine.Notes.Count; i++)
        {
            var n = engine.Notes[i];
            var kind = n.IsSpinner ? "spinner" : n.HasDuration ? "slider " : "cercle ";
            var head = $"  #{i,4} {kind} {n.TimeMs,9:F0} à ({n.X,4:F0}, {n.Y,4:F0})";

            if (presses.TryGetValue(i, out var p))
                Line($"{head}  CLIC à {p.PressTimeMs,9:F0}  écart {p.OffsetMs,6:+0;-0;0} ms  " +
                     $"curseur à {p.DistancePx,4:F0} px du centre (rayon {n.Radius:F0})" +
                     (n.HasDuration ? $"  tenu jusqu'à {n.EndTimeMs:F0}" : ""));
            else if (misses.TryGetValue(i, out var m))
                Line($"{head}  RATÉ  " + (double.IsInfinity(m.ClosestDistancePx)
                    ? "jamais visé (bouton encore tenu ou objet précédent en cours)"
                    : $"curseur au plus près à {m.ClosestDistancePx:F0} px du centre (rayon {n.Radius:F0})"));
            else
                Line($"{head}  non joué (joué par toi ou partie arrêtée avant)");
        }
    }

    public void Dispose() => _w.Dispose();
}
