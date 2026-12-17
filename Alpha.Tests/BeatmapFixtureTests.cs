using Alpha.Core;

namespace Alpha.Tests;

public class BeatmapFixtureTests
{
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.osu");

    [Fact]
    public void Sample_beatmap_file_loads_and_alpha_hits_every_circle_when_cursor_sits_on_them()
    {
        var map = BeatmapParser.ParseFile(FixturePath);
        var notes = new PlayfieldMapper(1920, 1080).ToCircles(map);
        Assert.Equal(3, notes.Count);

        // Curseur qui suit la position de chaque cercle juste à son temps (échantillonné chaque ms).
        var samples = Enumerable.Range(0, 3500).Select(t =>
        {
            var target = notes.Where(n => n.TimeMs <= t).DefaultIfEmpty(notes[0]).Last();
            return new CursorSample(t, target.X, target.Y);
        });
        var sink = new RecordingClickSink();
        var engine = AlphaRunner.Run(notes, new ReplayCursorSource(samples), sink);

        Assert.Equal(0, engine.MissCount);
        Assert.Equal(3, engine.Presses.Count);
    }
}
