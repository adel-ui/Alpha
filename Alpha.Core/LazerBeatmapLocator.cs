using Realms;

namespace Alpha.Core;

/// <summary>
/// Trouve automatiquement la beatmap jouée en dernier dans osu! lazer, en lisant client.realm
/// (copié d'abord, pour ne pas toucher à la base pendant que le jeu tourne).
/// </summary>
public static class LazerBeatmapLocator
{
    /// <summary>Dossier de données de lazer : %AppData%\osu.</summary>
    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu");

    /// <summary>
    /// lazer peut déplacer ses données ailleurs : il l'écrit alors dans storage.ini
    /// ("FullPath = D:\..."). Retourne ce dossier s'il existe, sinon baseDir.
    /// </summary>
    public static string ResolveDataDir(string baseDir)
    {
        var ini = Path.Combine(baseDir, "storage.ini");
        if (!File.Exists(ini)) return baseDir;

        foreach (var line in File.ReadLines(ini))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || line[..eq].Trim() != "FullPath") continue;
            var path = line[(eq + 1)..].Trim();
            if (path.Length > 0 && Directory.Exists(path)) return path;
        }
        return baseDir;
    }

    /// <summary>
    /// Retourne le chemin du fichier .osu de la beatmap la plus récemment jouée,
    /// ou null si aucune beatmap n'a été jouée ou si le fichier est introuvable.
    /// </summary>
    public static string? FindLastPlayedOsuFile(string dataDir) => WithRealmCopy(dataDir, realm =>
    {
        string? hash = null;
        DateTimeOffset? latest = null;
        foreach (var beatmap in realm.DynamicApi.All("Beatmap"))
        {
            var played = beatmap.DynamicApi.Get<DateTimeOffset?>("LastPlayed");
            if (played is null || (latest is not null && played <= latest)) continue;
            latest = played;
            hash = beatmap.DynamicApi.Get<string?>("Hash");
        }
        return string.IsNullOrEmpty(hash) ? null : ResolveStoredFile(dataDir, hash);
    });

    /// <summary>
    /// Retourne le fichier .osu dont l'empreinte MD5 (celle que donne tosu) vaut md5, ou null.
    /// </summary>
    public static string? FindOsuFileByMd5(string dataDir, string md5) => WithRealmCopy(dataDir, realm =>
    {
        foreach (var beatmap in realm.DynamicApi.All("Beatmap"))
        {
            if (!string.Equals(beatmap.DynamicApi.Get<string?>("MD5Hash"), md5, StringComparison.OrdinalIgnoreCase))
                continue;
            var hash = beatmap.DynamicApi.Get<string?>("Hash");
            return string.IsNullOrEmpty(hash) ? null : ResolveStoredFile(dataDir, hash);
        }
        return null;
    });

    private static string? WithRealmCopy(string dataDir, Func<Realm, string?> query)
    {
        var realmPath = Path.Combine(dataDir, "client.realm");
        if (!File.Exists(realmPath)) return null;

        var tempDir = Path.Combine(Path.GetTempPath(), "alpha-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var copy = Path.Combine(tempDir, "client.realm");
            File.Copy(realmPath, copy);
            using var realm = Realm.GetInstance(new RealmConfiguration(copy) { IsDynamic = true, IsReadOnly = true });
            return query(realm);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Stockage lazer : files/&lt;h[0]&gt;/&lt;h[0..2]&gt;/&lt;hash&gt;.</summary>
    public static string? ResolveStoredFile(string dataDir, string hash)
    {
        var path = Path.Combine(dataDir, "files", hash[..1], hash[..2], hash);
        return File.Exists(path) ? path : null;
    }
}
