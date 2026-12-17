using Alpha.Core;

namespace Alpha.Tests;

public class LazerBeatmapLocatorTests
{
    [Fact]
    public void Stored_file_path_follows_lazer_hash_layout()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alpha-test-" + Guid.NewGuid().ToString("N"));
        var hash = "abcdef0123456789";
        var target = Path.Combine(dir, "files", "a", "ab", hash);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "osu file format v14");
        try
        {
            Assert.Equal(target, LazerBeatmapLocator.ResolveStoredFile(dir, hash));
            Assert.Null(LazerBeatmapLocator.ResolveStoredFile(dir, "ffff"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Storage_ini_redirects_data_dir_only_when_target_exists()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "alpha-test-" + Guid.NewGuid().ToString("N"));
        var moved = Path.Combine(baseDir, "ailleurs");
        Directory.CreateDirectory(moved);
        try
        {
            Assert.Equal(baseDir, LazerBeatmapLocator.ResolveDataDir(baseDir)); // pas de storage.ini

            File.WriteAllText(Path.Combine(baseDir, "storage.ini"), $"FullPath = {moved}\n");
            Assert.Equal(moved, LazerBeatmapLocator.ResolveDataDir(baseDir));

            File.WriteAllText(Path.Combine(baseDir, "storage.ini"), "FullPath = Z:\\nexiste\\pas\n");
            Assert.Equal(baseDir, LazerBeatmapLocator.ResolveDataDir(baseDir));
        }
        finally { Directory.Delete(baseDir, recursive: true); }
    }

    [Fact]
    public void Finds_last_played_beatmap_in_real_lazer_install_when_present()
    {
        var dataDir = LazerBeatmapLocator.DefaultDataDir;
        if (!File.Exists(Path.Combine(dataDir, "client.realm"))) return; // pas de lazer sur cette machine

        var path = LazerBeatmapLocator.FindLastPlayedOsuFile(dataDir);
        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        var map = BeatmapParser.ParseFile(path!);
        Assert.True(map.HitObjects.Count > 0);
    }

    [Fact]
    public void Finds_a_beatmap_by_md5_in_real_lazer_install_when_present()
    {
        var dataDir = LazerBeatmapLocator.ResolveDataDir(LazerBeatmapLocator.DefaultDataDir);
        var path = LazerBeatmapLocator.FindLastPlayedOsuFile(dataDir);
        if (path is null) return; // pas de lazer (ou rien joué) sur cette machine

        var md5 = TosuClient.Md5(File.ReadAllBytes(path));
        Assert.Equal(path, LazerBeatmapLocator.FindOsuFileByMd5(dataDir, md5));
        Assert.Null(LazerBeatmapLocator.FindOsuFileByMd5(dataDir, new string('0', 32)));
    }
}
