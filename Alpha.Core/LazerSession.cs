namespace Alpha.Core;

/// <summary>Charge la beatmap jouée en dernier dans osu! lazer, mods appliqués.</summary>
public static class LazerSession
{
    public sealed record Loaded(string OsuFilePath, Beatmap Map, GameMods Mods);

    /// <summary>
    /// Lit la base de lazer (dataDir, ou le dossier par défaut / celui de storage.ini) et charge la
    /// beatmap jouée en dernier. Lève FileNotFoundException si la base ou la beatmap est introuvable.
    /// </summary>
    public static Loaded LoadLastPlayed(string? dataDir = null, GameMods? mods = null)
    {
        dataDir ??= LazerBeatmapLocator.ResolveDataDir(LazerBeatmapLocator.DefaultDataDir);
        var realm = Path.Combine(dataDir, "client.realm");
        if (!File.Exists(realm))
            throw new FileNotFoundException("Base de données d'osu! lazer introuvable.", realm);

        var osuFile = LazerBeatmapLocator.FindLastPlayedOsuFile(dataDir)
            ?? throw new FileNotFoundException("Aucune beatmap jouée trouvée dans la base de lazer.");

        mods ??= GameMods.None;
        var map = mods.Apply(BeatmapParser.ParseFile(osuFile));
        return new Loaded(osuFile, map, mods);
    }
}
