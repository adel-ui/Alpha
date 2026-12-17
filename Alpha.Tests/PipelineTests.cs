using Alpha.Core;

namespace Alpha.Tests;

public class BeatmapParserTests
{
    private static readonly string[] Sample =
    {
        "osu file format v14",
        "[Difficulty]",
        "HPDrainRate:5",
        "CircleSize:4",
        "[HitObjects]",
        "256,192,2000,1,0,0:0:0:0:",
        "100,50,1000,5,0,0:0:0:0:",            // cercle + new combo, plus tôt
        "300,300,3000,2,0,B|400:300,1,100",    // slider
        "256,192,4000,12,0,5000,0:0:0:0:",     // spinner, de 4000 à 5000
    };

    [Fact]
    public void Parses_circle_size_and_keeps_circles_sliders_and_spinners_sorted()
    {
        var map = BeatmapParser.Parse(Sample);

        Assert.Equal(4, map.CircleSize);
        Assert.Equal(54.4 - 4.48 * 4, map.RadiusOsuPx, 6);
        Assert.Equal(new[] { 1000.0, 2000, 3000, 4000 }, map.HitObjects.Select(o => o.TimeMs));
        Assert.True(map.HitObjects[2].IsSliderHead);
        Assert.Equal(HitObjectKind.Spinner, map.HitObjects[3].Kind);
        Assert.Equal(5000, map.HitObjects[3].EndTimeMs);
        Assert.Equal((100.0, 50.0), (map.HitObjects[0].X, map.HitObjects[0].Y));
    }

    [Fact]
    public void Slider_end_uses_bpm_slider_multiplier_and_inherited_velocity()
    {
        var map = BeatmapParser.Parse(new[]
        {
            "[Metadata]", "Title:Chanson", "Artist:Artiste", "Version:Insane",
            "[Difficulty]", "CircleSize:4", "SliderMultiplier:1.4",
            "[TimingPoints]",
            "0,500,4,2,0,100,1,0",     // 120 BPM
            "1000,-50,4,2,0,100,0,0",  // SV x2 à partir de 1000
            "[HitObjects]",
            "100,100,500,2,0,B|200:100,1,140",   // SV 1 : 140 / 140 × 500 = 500 ms
            "100,100,3000,2,0,B|200:100,2,140",  // SV 2, aller-retour : 280 / 280 × 500 = 500 ms
        });

        Assert.Equal("Artiste - Chanson [Insane]", map.DisplayName);
        Assert.Equal(1000, map.HitObjects[0].EndTimeMs, 3);
        Assert.Equal(3500, map.HitObjects[1].EndTimeMs, 3);
    }

    [Fact]
    public void Slider_without_timing_points_is_kept_as_a_simple_hit()
    {
        var map = BeatmapParser.Parse(Sample);
        Assert.Equal(map.HitObjects[2].TimeMs, map.HitObjects[2].EndTimeMs);
    }

    [Fact]
    public void Malformed_hit_object_throws()
    {
        Assert.Throws<FormatException>(() => BeatmapParser.Parse(new[] { "[HitObjects]", "1,2" }));
    }

    [Fact]
    public void Mapper_centers_playfield_and_scales_radius()
    {
        var m = new PlayfieldMapper(1920, 1080);
        Assert.Equal(2.25, m.Scale, 6); // 1080*0.8/384
        var (cx, cy) = m.ToScreen(256, 192);
        Assert.Equal(960, cx, 6);
        Assert.Equal(540, cy, 6);

        var circles = m.ToCircles(BeatmapParser.Parse(Sample));
        Assert.Equal((54.4 - 4.48 * 4) * 2.25, circles[0].Radius, 6);
        Assert.True(circles[3].IsSpinner);
    }

    [Fact]
    public void Mapper_follows_game_window_position_and_lazer_vertical_shift()
    {
        // Fenêtre 1280×720 placée en (100, 50) ; décalage lazer de 8 px osu!.
        var m = PlayfieldMapper.For(new ScreenArea(100, 50, 1280, 720), 8);
        Assert.Equal(1.5, m.Scale, 6); // 720 × 0.8 / 384
        var (cx, cy) = m.ToScreen(256, 192);
        Assert.Equal(100 + 640, cx, 6);
        Assert.Equal(50 + 360 + 8 * 1.5, cy, 6);
    }

    [Fact]
    public void Mapper_on_narrow_window_is_limited_by_width()
    {
        var m = new PlayfieldMapper(800, 1000);
        Assert.Equal(800 * 0.8 / 512, m.Scale, 6);
    }
}

public class ModsTests
{
    private static readonly Beatmap Map = BeatmapParser.Parse(new[]
    {
        "[Difficulty]", "CircleSize:4", "[HitObjects]", "100,50,3000,1,0", "256,192,6000,12,0,9000",
    });

    [Fact]
    public void Hard_rock_flips_vertically_and_shrinks_circles()
    {
        var m = GameMods.Parse("HR").Apply(Map);
        Assert.Equal(384 - 50, m.HitObjects[0].Y);
        Assert.Equal(4 * 1.3, m.CircleSize, 6);
    }

    [Fact]
    public void Double_time_speeds_up_every_time_including_ends()
    {
        var m = GameMods.Parse("HD,DT").Apply(Map);
        Assert.Equal(2000, m.HitObjects[0].TimeMs, 6);
        Assert.Equal(6000, m.HitObjects[1].EndTimeMs, 6);
    }

    [Fact]
    public void Rate_override_and_errors()
    {
        Assert.Equal(1.3, GameMods.Parse("DT", 1.3).Rate);
        Assert.Equal(GameMods.None, GameMods.Parse(null));
        Assert.Throws<FormatException>(() => GameMods.Parse("XX"));
        Assert.Throws<FormatException>(() => GameMods.Parse("HREZ"));
        Assert.Throws<FormatException>(() => GameMods.Parse("", 0));
    }
}

public class FirstHitSyncTests
{
    private static readonly HitCircle First = new(1500, 500, 400, 50);

    [Fact]
    public void Hit_on_first_circle_gives_clock_offset_and_position_error()
    {
        var s = FirstHitSync.TryAlign(First, new CursorSample(10_000, 520, 390), 2);
        Assert.NotNull(s);
        Assert.Equal(1500 - 10_000, s!.Value.OffsetMs);
        Assert.Equal(20, s.Value.DeltaX);
        Assert.Equal(-10, s.Value.DeltaY);
    }

    [Fact]
    public void Click_far_from_first_circle_is_ignored()
    {
        Assert.Null(FirstHitSync.TryAlign(First, new CursorSample(0, 1800, 1000), 2));
    }

    [Fact]
    public void First_object_spinner_accepts_any_position()
    {
        var spinner = First with { IsSpinner = true, EndTimeMs = 3000 };
        Assert.NotNull(FirstHitSync.TryAlign(spinner, new CursorSample(0, 1800, 1000), 2));
    }
}

public class SettingsLoaderTests
{
    [Fact]
    public void Missing_fields_keep_defaults()
    {
        var s = SettingsLoader.Parse("{ \"maxEarlyMs\": 20, // commentaire\n }");
        Assert.Equal(20, s.MaxEarlyMs);
        Assert.Equal(new AlphaSettings().MaxLateMs, s.MaxLateMs);
        Assert.Equal(new AlphaSettings().HoldMs, s.HoldMs);
    }

    [Fact]
    public void Invalid_values_are_rejected()
    {
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("{ \"HoldMs\": 0 }"));
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("{ \"MaxLateMs\": -1 }"));
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("{ \"SyncRadiusFactor\": 0 }"));
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("{ \"OffsetStepMs\": -5 }"));
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        var path = Path.GetTempFileName();
        try
        {
            var s = new AlphaSettings(10, 20, 40);
            SettingsLoader.Save(s, path);
            Assert.Equal(s, SettingsLoader.Load(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        Assert.Equal(new AlphaSettings(), SettingsLoader.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")));
    }
}

public class ReplayTests
{
    [Fact]
    public void Replay_parses_lines_and_rejects_time_going_backwards()
    {
        var ok = ReplayCursorSource.ParseLines(new[] { "# t,x,y", "0,1,2", "5,3.5,4" }).ToList();
        Assert.Equal(new CursorSample(5, 3.5, 4), ok[1]);

        Assert.Throws<FormatException>(() => ReplayCursorSource.ParseLines(new[] { "5,0,0", "4,0,0" }).ToList());
    }

    [Fact]
    public void Runner_drives_engine_from_beatmap_and_replay_end_to_end()
    {
        var map = BeatmapParser.Parse(new[] { "[Difficulty]", "CircleSize:4", "[HitObjects]",
            "256,192,200,1,0", "256,192,500,1,0" });
        var mapper = new PlayfieldMapper(1920, 1080);
        var notes = mapper.ToCircles(map);

        // Curseur immobile au centre de l'écran, échantillonné chaque ms.
        var samples = Enumerable.Range(0, 700).Select(t => new CursorSample(t, 960, 540));
        var sink = new RecordingClickSink();
        var engine = AlphaRunner.Run(notes, new ReplayCursorSource(samples), sink);

        Assert.Equal(0, engine.MissCount);
        Assert.Equal(new[] { 200.0, 500 }, sink.Events.Where(e => e.Kind == ActionKind.Press).Select(e => e.TimeMs));
        Assert.Equal(2, sink.Events.Count(e => e.Kind == ActionKind.Release));
    }
}
