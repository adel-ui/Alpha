using System.Text.Json;

namespace Alpha.Core;

/// <summary>Charge les réglages depuis un fichier JSON. Les champs absents gardent leur valeur par défaut.</summary>
public static class SettingsLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static AlphaSettings Load(string path)
    {
        if (!File.Exists(path)) return new AlphaSettings();
        return Parse(File.ReadAllText(path));
    }

    public static AlphaSettings Parse(string json)
    {
        var s = JsonSerializer.Deserialize<AlphaSettings>(json, Options) ?? new AlphaSettings();
        Validate(s);
        return s;
    }

    public static void Save(AlphaSettings settings, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Options));

    private static void Validate(AlphaSettings s)
    {
        if (s.MaxEarlyMs < 0 || s.MaxLateMs < 0)
            throw new InvalidDataException("MaxEarlyMs et MaxLateMs doivent être positifs.");
        if (s.HoldMs <= 0)
            throw new InvalidDataException("HoldMs doit être strictement positif.");
        if (s.SyncRadiusFactor <= 0)
            throw new InvalidDataException("SyncRadiusFactor doit être strictement positif.");
        if (s.OffsetStepMs <= 0)
            throw new InvalidDataException("OffsetStepMs doit être strictement positif.");
        if (string.IsNullOrWhiteSpace(s.TosuAddress))
            throw new InvalidDataException("TosuAddress ne peut pas être vide (par défaut 127.0.0.1:24050).");
        if (Math.Abs(s.ClockOffsetMs) > 200)
            throw new InvalidDataException("ClockOffsetMs doit rester entre -200 et 200.");
        if (s.OutputKey.Length > 1 || (s.OutputKey.Length == 1 && !char.IsAsciiLetterOrDigit(s.OutputKey[0])))
            throw new InvalidDataException("OutputKey : vide (souris) ou une lettre / un chiffre (ex. \"W\").");
        if (s.OutputKey2.Length != 1 || !char.IsAsciiLetterOrDigit(s.OutputKey2[0]))
            throw new InvalidDataException("OutputKey2 : une lettre ou un chiffre (ex. \"X\").");
        if (s.Rig1Strength < 0 || s.Rig1Strength > 100)
            throw new InvalidDataException("Rig1Strength : entre 0 et 100 (%).");
        if (s.SpinStrength < 0 || s.SpinStrength > 100)
            throw new InvalidDataException("SpinStrength : entre 0 et 100 (%).");
    }

    /// <summary>Charge le fichier, ou le crée avec les valeurs par défaut s'il manque.</summary>
    public static AlphaSettings LoadOrCreate(string path)
    {
        if (File.Exists(path)) return Load(path);
        var defaults = new AlphaSettings();
        try { Save(defaults, path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* dossier en lecture seule */ }
        return defaults;
    }
}

/// <summary>
/// Réglages partagés entre la fenêtre et la boucle de jeu : lecture à tout moment,
/// modification sous verrou, enregistrée aussitôt dans le fichier.
/// </summary>
public sealed class SettingsStore(AlphaSettings initial, string path)
{
    private readonly object _lock = new();
    private volatile AlphaSettings _current = initial;

    public string Path { get; } = path;
    public AlphaSettings Current => _current;

    /// <summary>Appelé après chaque modification, avec les nouveaux réglages.</summary>
    public event Action<AlphaSettings>? Changed;

    /// <summary>Applique la modification et l'enregistre. Retourne le message d'erreur si l'écriture échoue.</summary>
    public string? Update(Func<AlphaSettings, AlphaSettings> change)
    {
        AlphaSettings next;
        string? error = null;
        lock (_lock)
        {
            next = change(_current);
            if (next == _current) return null;
            _current = next;
            try { SettingsLoader.Save(next, Path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
        }
        Changed?.Invoke(next);
        return error;
    }
}
