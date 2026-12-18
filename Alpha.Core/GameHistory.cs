using System.Text.Json;

namespace Alpha.Core;

/// <summary>Une partie jouée, telle que gardée dans l'historique.</summary>
public sealed record HistoryEntry(
    DateTime At,
    string Map,
    string Mods,
    int Objects,
    int Presses,
    int Misses,
    double? MeanErrorMs,
    double? UnstableRate,
    string Outcome)
{
    /// <summary>Part des objets où Alpha a frappé (0 à 1).</summary>
    public double HitRate => Presses + Misses == 0 ? 0 : (double)Presses / (Presses + Misses);

    public static HistoryEntry From(GameSummary s, DateTime at) => new(
        at, s.MapName, s.Mods, s.Objects, s.Presses, s.Misses, s.OsuMeanErrorMs, Stats.UnstableRate(s.Errors), s.Outcome);
}

/// <summary>Petites statistiques sur les écarts mesurés par osu!.</summary>
public static class Stats
{
    /// <summary>« Unstable rate » d'osu! : 10 × l'écart-type des écarts (ms). Null s'il y en a moins de deux.</summary>
    public static double? UnstableRate(IReadOnlyList<double> errors)
    {
        if (errors.Count < 2) return null;
        double mean = errors.Average();
        double variance = errors.Sum(e => (e - mean) * (e - mean)) / errors.Count;
        return 10 * Math.Sqrt(variance);
    }
}

/// <summary>
/// Les dernières parties (<see cref="MaxEntries"/> au plus), gardées dans un fichier JSON.
/// Un fichier absent ou abîmé donne un historique vide : l'historique n'est qu'un affichage.
/// </summary>
public sealed class GameHistory
{
    public const int MaxEntries = 40;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly List<HistoryEntry> _items;

    public GameHistory(string path)
    {
        Path = path;
        _items = Load(path);
    }

    public string Path { get; }

    /// <summary>Des plus anciennes aux plus récentes.</summary>
    public IReadOnlyList<HistoryEntry> Items => _items;

    /// <summary>Change à chaque ajout (pour ne redessiner l'affichage que si besoin).</summary>
    public int Version { get; private set; }

    /// <summary>Ajoute une partie et enregistre. Retourne le message d'erreur si l'écriture échoue.</summary>
    public string? Add(HistoryEntry entry)
    {
        _items.Add(entry);
        if (_items.Count > MaxEntries) _items.RemoveRange(0, _items.Count - MaxEntries);
        Version++;
        try
        {
            var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
            File.Move(temp, Path, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    private static List<HistoryEntry> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var items = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path), Json) ?? [];
            items.RemoveAll(e => e is null || e.Map is null || e.Mods is null || e.Outcome is null);
            return items.Count > MaxEntries ? items.GetRange(items.Count - MaxEntries, MaxEntries) : items;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
