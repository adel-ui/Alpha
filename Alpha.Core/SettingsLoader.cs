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
    }
}
