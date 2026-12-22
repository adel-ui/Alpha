using Alpha.Core;
using Xunit;

namespace Alpha.Tests;

public class AlphaEngineTests
{
    // Simule un curseur échantillonné chaque ms, de 0 à endMs, avec une position f(t).
    private static (AlphaEngine engine, List<ActionKind> actions) Run(
        IReadOnlyList<HitCircle> notes, Func<double, (double x, double y)> path, double endMs,
        AlphaSettings? settings = null)
    {
        var engine = new AlphaEngine(notes, settings);
        var actions = new List<ActionKind>();
        for (double t = 0; t <= endMs; t += 1)
        {
            var (x, y) = path(t);
            actions.Add(engine.Step(new CursorSample(t, x, y)));
        }
        return (engine, actions);
    }

    [Fact]
    public void Cursor_arriving_on_time_presses_at_target_zero_offset()
    {
        // Cercle centré (100,100), R=20. Curseur à 0.5 px/ms : dedans entre t=160 et t=240.
        var notes = new[] { new HitCircle(200, 100, 100, 20) };
        var (engine, _) = Run(notes, t => (0.5 * t, 100), 300);

        var press = Assert.Single(engine.Presses);
        Assert.Equal(0, press.NoteIndex);
        Assert.Equal(200, press.PressTimeMs, 0);
        Assert.Equal(0, press.OffsetMs, 0);
    }

    [Fact]
    public void Cursor_arriving_late_inside_window_presses_as_soon_as_it_is_on_the_circle()
    {
        // Entre dans le cercle à t=210, cible à t=200.
        var notes = new[] { new HitCircle(200, 100, 100, 20) };
        var (engine, _) = Run(notes, t => (0.5 * (t - 50), 100), 300);

        var press = Assert.Single(engine.Presses);
        Assert.Equal(210, press.PressTimeMs, 0);
        Assert.Equal(10, press.OffsetMs, 0);
    }

    [Fact]
    public void Cursor_that_would_leave_before_target_presses_early()
    {
        // Traverse vite : dedans à partir de t=175, sort à t=195, cible à t=200.
        var notes = new[] { new HitCircle(200, 100, 100, 20) };
        var (engine, _) = Run(notes, t => (100 + 2 * (t - 185), 100), 300);

        var press = Assert.Single(engine.Presses);
        Assert.True(press.OffsetMs < 0, "doit frapper avant la cible");
        Assert.True(press.OffsetMs >= -50, "ne doit pas dépasser MaxEarly");
    }

    [Fact]
    public void Fast_cursor_that_stops_inside_the_circle_waits_for_target()
    {
        // Arrive vite (2 px/ms) puis s'arrête au centre à t=160 : ce n'est pas une sortie, pas de clic en avance.
        var notes = new[] { new HitCircle(200, 100, 100, 87) };
        var (engine, _) = Run(notes, t => (Math.Min(100, 100 + 2 * (t - 160)), 100), 300);

        var press = Assert.Single(engine.Presses);
        Assert.Equal(0, press.OffsetMs, 0);
    }

    [Fact]
    public void Cursor_crossing_the_circle_presses_just_before_leaving()
    {
        // Dedans de t=141.5 à t=228.5 pour une cible à 250 : frappe au bord, pas dès l'ouverture de la fenêtre (t=200).
        var notes = new[] { new HitCircle(250, 100, 100, 87) };
        var (engine, _) = Run(notes, t => (100 + 2 * (t - 185), 100), 300);

        var press = Assert.Single(engine.Presses);
        Assert.InRange(press.PressTimeMs, 223, 228.5);
    }

    [Fact]
    public void Rewind_replays_what_was_played_while_the_game_was_frozen()
    {
        // osu! figé à t=150 ; Alpha a continué jusqu'à 320 : note 200 frappée, note 230 (hors d'atteinte) ratée.
        var notes = new[] { new HitCircle(100, 100, 100, 20), new HitCircle(200, 100, 100, 20), new HitCircle(230, 900, 100, 20) };
        var (engine, _) = Run(notes, _ => (100, 100), 320);
        Assert.Equal(2, engine.Presses.Count);
        Assert.Equal(1, engine.MissCount);

        engine.ForceRelease();
        Assert.Equal(2, engine.Rewind(150));
        Assert.Equal(0, Assert.Single(engine.Presses).NoteIndex);
        Assert.Equal(0, engine.MissCount);

        for (double t = 150; t <= 210; t++) engine.Step(new CursorSample(t, 100, 100));
        Assert.Equal(200, engine.Presses[^1].PressTimeMs, 0);
        Assert.Equal(1, engine.Presses[^1].NoteIndex);
    }

    [Fact]
    public void Cursor_that_never_enters_is_a_miss()
    {
        var notes = new[] { new HitCircle(200, 100, 100, 20) };
        var (engine, _) = Run(notes, t => (0, 0), 300);

        Assert.Empty(engine.Presses);
        Assert.Equal(1, engine.MissCount);
    }

    [Fact]
    public void Cursor_entering_after_max_late_is_a_miss()
    {
        // Entre à t=320 ; MaxLate=50 → fenêtre fermée à t=250.
        var notes = new[] { new HitCircle(200, 100, 100, 20) };
        var (engine, _) = Run(notes, t => (0.5 * (t - 280), 100), 400);

        Assert.Empty(engine.Presses);
        Assert.Equal(1, engine.MissCount);
    }

    [Fact]
    public void Static_cursor_inside_circle_waits_for_target()
    {
        var notes = new[] { new HitCircle(200, 100, 100, 20) };
        var (engine, _) = Run(notes, t => (100, 100), 300);

        var press = Assert.Single(engine.Presses);
        Assert.Equal(200, press.PressTimeMs, 0);
        Assert.Equal(0, press.OffsetMs, 0);
    }

    [Fact]
    public void Overlapping_notes_are_handled_separately_with_release_between_presses()
    {
        // Deux cercles au même moment, curseur immobile dans les deux.
        var notes = new[]
        {
            new HitCircle(200, 100, 100, 20),
            new HitCircle(200, 110, 100, 20),
        };
        var (engine, actions) = Run(notes, t => (105, 100), 300);

        Assert.Equal(2, engine.Presses.Count);
        Assert.Equal(0, engine.Presses[0].NoteIndex);
        Assert.Equal(1, engine.Presses[1].NoteIndex);
        Assert.Equal(0, engine.MissCount);
        // Un relâchement doit séparer les deux appuis.
        Assert.Contains(ActionKind.Release, actions);
    }

    [Fact]
    public void Slider_is_held_until_its_end()
    {
        var notes = new[] { new HitCircle(200, 100, 100, 20, EndTimeMs: 600) };
        var (engine, actions) = Run(notes, t => (100, 100), 800);

        Assert.Single(engine.Presses);
        Assert.Equal(200, actions.IndexOf(ActionKind.Press));
        Assert.Equal(600, actions.IndexOf(ActionKind.Release));
    }

    [Fact]
    public void Spinner_is_pressed_wherever_the_cursor_is_and_held_until_its_end()
    {
        var notes = new[] { new HitCircle(200, 960, 540, 50, EndTimeMs: 1000, IsSpinner: true) };
        var (engine, actions) = Run(notes, t => (0, 0), 1200);

        Assert.Equal(0, engine.MissCount);
        Assert.Equal(200, actions.IndexOf(ActionKind.Press));
        Assert.Equal(1000, actions.IndexOf(ActionKind.Release));
    }

    [Fact]
    public void Note_marked_as_played_by_the_player_is_skipped_without_miss()
    {
        var notes = new[] { new HitCircle(200, 100, 100, 20), new HitCircle(400, 100, 100, 20) };
        var engine = new AlphaEngine(notes);
        engine.MarkResolved(0);
        for (double t = 0; t <= 600; t++) engine.Step(new CursorSample(t, 100, 100));

        var press = Assert.Single(engine.Presses);
        Assert.Equal(1, press.NoteIndex);
        Assert.Equal(0, engine.MissCount);
    }

    [Fact]
    public void Runner_always_releases_a_button_still_held_when_the_source_stops()
    {
        // La source s'arrête à t=300, au milieu d'un slider qui finit à 1000.
        var notes = new[] { new HitCircle(200, 100, 100, 20, EndTimeMs: 1000) };
        var samples = Enumerable.Range(0, 301).Select(t => new CursorSample(t, 100, 100));
        var sink = new RecordingClickSink();
        var engine = AlphaRunner.Run(notes, new ReplayCursorSource(samples), sink);

        Assert.False(engine.IsHolding);
        Assert.Equal(new[] { ActionKind.Press, ActionKind.Release }, sink.Events.Select(e => e.Kind));
        Assert.Equal(300, sink.Events[1].TimeMs);
    }

    [Fact]
    public void Miss_records_how_close_the_cursor_got_and_press_records_distance()
    {
        // Note 0 : curseur posé à 5 px du centre → clic. Note 1 : curseur reste à 30 px (rayon 20) → raté.
        var notes = new[] { new HitCircle(200, 100, 100, 20), new HitCircle(400, 300, 100, 20) };
        var (engine, _) = Run(notes, t => t < 300 ? (105, 100) : (330, 100), 600);

        Assert.Equal(5, Assert.Single(engine.Presses).DistancePx, 6);
        var miss = Assert.Single(engine.Misses);
        Assert.Equal(1, miss.NoteIndex);
        Assert.Equal(30, miss.ClosestDistancePx, 6);
    }

    [Fact]
    public void Sync_rejects_a_tap_outside_the_first_circle_by_default()
    {
        // Cas réel (log 23:53:56) : frappe à dx=-67 dy=+128 d'un cercle de rayon 102, acceptée à tort.
        var first = new HitCircle(3664, 958, 540, 102);
        var factor = new AlphaSettings().SyncRadiusFactor;

        Assert.Null(FirstHitSync.TryAlign(first, new CursorSample(6339, 891, 668), factor));
        var ok = FirstHitSync.TryAlign(first, new CursorSample(8807, 953, 553), factor);
        Assert.NotNull(ok);
        Assert.Equal(-5143, ok.Value.OffsetMs, 6);
    }

    [Fact]
    public void Notes_must_be_sorted_by_time()
    {
        var notes = new[] { new HitCircle(300, 0, 0, 10), new HitCircle(100, 0, 0, 10) };
        Assert.Throws<ArgumentException>(() => new AlphaEngine(notes));
    }
}
