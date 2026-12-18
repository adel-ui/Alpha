using Alpha.Core;

namespace Alpha.Tests;

public class GameHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alpha-history-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "history.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static HistoryEntry Entry(string map, int presses = 90, int misses = 10) =>
        new(new DateTime(2026, 12, 18, 21, 30, 0), map, "HD", 100, presses, misses, 1.5, 80, "Partie finie.");

    [Fact]
    public void Missing_file_gives_an_empty_history()
    {
        var history = new GameHistory(FilePath);
        Assert.Empty(history.Items);
    }

    [Fact]
    public void Entries_are_saved_and_read_back()
    {
        var history = new GameHistory(FilePath);
        Assert.Null(history.Add(Entry("A")));
        Assert.Null(history.Add(Entry("B")));
        Assert.Equal(2, history.Version);

        var reloaded = new GameHistory(FilePath);
        Assert.Equal(["A", "B"], reloaded.Items.Select(e => e.Map));
        Assert.Equal(Entry("A"), reloaded.Items[0]);
    }

    [Fact]
    public void Only_the_most_recent_games_are_kept()
    {
        var history = new GameHistory(FilePath);
        for (int i = 0; i < GameHistory.MaxEntries + 5; i++) history.Add(Entry($"map {i}"));

        Assert.Equal(GameHistory.MaxEntries, history.Items.Count);
        Assert.Equal("map 5", history.Items[0].Map);
        Assert.Equal(GameHistory.MaxEntries, new GameHistory(FilePath).Items.Count);
    }

    [Fact]
    public void Damaged_file_gives_an_empty_history_instead_of_failing()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ pas du json");
        Assert.Empty(new GameHistory(FilePath).Items);
    }

    [Fact]
    public void Hit_rate_counts_presses_against_presses_plus_misses()
    {
        Assert.Equal(0.9, Entry("A", 90, 10).HitRate, 6);
        Assert.Equal(0, Entry("A", 0, 0).HitRate);
    }

    [Fact]
    public void Unstable_rate_is_ten_times_the_standard_deviation()
    {
        Assert.Null(Stats.UnstableRate([]));
        Assert.Null(Stats.UnstableRate([3]));
        // écarts -10 et +10 : écart-type 10 -> UR 100
        Assert.Equal(100, Stats.UnstableRate([-10, 10])!.Value, 6);
    }

    [Fact]
    public void Summary_becomes_an_entry_with_its_unstable_rate()
    {
        var summary = new GameSummary("Map", "DT", 50, 45, 5, "Partie finie.", 45, 2.0, 1.0, 0.5, 10, 0, "log.txt",
            [-5, 5, -5, 5]);
        var entry = HistoryEntry.From(summary, new DateTime(2026, 12, 18));
        Assert.Equal("Map", entry.Map);
        Assert.Equal(0.9, entry.HitRate, 6);
        Assert.Equal(50, entry.UnstableRate!.Value, 6);
        Assert.Equal(2.0, entry.MeanErrorMs);
    }
}
