using Alpha.Core;

namespace Alpha.Tests;

public class LazerSessionTests
{
    [Fact]
    public void Missing_lazer_database_is_reported()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alpha-pas-la-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<FileNotFoundException>(() => LazerSession.LoadLastPlayed(dir));
    }

    [Fact]
    public void Loads_last_played_beatmap_from_real_install_when_present()
    {
        var dataDir = LazerBeatmapLocator.ResolveDataDir(LazerBeatmapLocator.DefaultDataDir);
        if (!File.Exists(Path.Combine(dataDir, "client.realm"))) return; // pas de lazer sur cette machine

        var loaded = LazerSession.LoadLastPlayed(dataDir, GameMods.Parse("HR"));
        Assert.True(File.Exists(loaded.OsuFilePath));
        Assert.True(loaded.Map.HitObjects.Count > 0);
        Assert.True(loaded.Mods.HardRock);
    }
}
