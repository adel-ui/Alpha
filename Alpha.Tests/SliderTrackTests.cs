using Alpha.Core;
using Xunit;

namespace Alpha.Tests;

public class SliderTrackTests
{
    private static void Near((double X, double Y) expected, (double X, double Y) actual, double tolerance = 0.5)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
    }

    [Fact]
    public void Ligne_avec_aller_retour()
    {
        var t = SliderTrack.Parse(0, 0, "L|100:0", 100, 2)!;
        Near((50, 0), t.BallAt(0.25));
        Near((100, 0), t.BallAt(0.5));
        Near((50, 0), t.BallAt(0.75));
        Near((0, 0), t.BallAt(1));
    }

    [Fact]
    public void Arc_de_cercle()
    {
        // Demi-cercle de rayon 100 centré en (100, 0), par (100, 100).
        var t = SliderTrack.Parse(0, 0, "P|100:100|200:0", Math.PI * 100, 1)!;
        Near((100, 100), t.BallAt(0.5));
        Near((200, 0), t.BallAt(1));
    }

    [Fact]
    public void Bezier_avec_point_rouge()
    {
        // Point doublé en (100, 0) : deux droites à angle droit.
        var t = SliderTrack.Parse(0, 0, "B|100:0|100:0|100:100", 200, 1)!;
        Near((100, 0), t.BallAt(0.5));
        Near((100, 50), t.BallAt(0.75));
    }

    [Fact]
    public void Bezier_quadratique_passe_par_son_milieu()
    {
        var t = SliderTrack.Parse(0, 0, "B|50:100|100:0", 0, 1)!;
        Near((50, 50), t.BallAt(0.5));
    }

    [Theory]
    [InlineData(60, 60)]   // coupée
    [InlineData(150, 150)] // prolongée
    public void Longueur_de_la_map_respectee(double length, double endX) =>
        Near((endX, 0), SliderTrack.Parse(0, 0, "L|100:0", length, 1)!.BallAt(1));

    [Theory]
    [InlineData("L|abc")]
    [InlineData("L|0:0")]
    [InlineData("")]
    public void Courbe_illisible_ou_vide_donne_null(string curve) =>
        Assert.Null(SliderTrack.Parse(0, 0, curve, 100, 1));

    [Fact]
    public void Trace_converti_en_pixels_ecran_et_inverse_en_HR()
    {
        var map = BeatmapParser.Parse(["[Difficulty]", "SliderMultiplier:1", "[TimingPoints]", "0,500,4,1,0,100,1,0",
            "[HitObjects]", "100,100,1000,2,0,L|200:100,1,100"]);
        var mapper = new PlayfieldMapper(1920, 1080, 8);
        foreach (var (mods, y) in new[] { (GameMods.None, 100.0), (new GameMods(HardRock: true), 284.0) })
        {
            var note = Assert.Single(mapper.ToCircles(mods.Apply(map)));
            Near(mapper.ToScreen(100, y), note.BallAt(1000));
            Near(mapper.ToScreen(150, y), note.BallAt(1250));
            Near(mapper.ToScreen(200, y), note.BallAt(1500));
        }
    }
}
