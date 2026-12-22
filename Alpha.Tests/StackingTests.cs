using Alpha.Core;
using Xunit;

namespace Alpha.Tests;

public class StackingTests
{
    private static OsuHitObject Circle(double t, double x, double y) => new(t, x, y, HitObjectKind.Circle, t);

    [Fact]
    public void Pile_de_cercles_le_premier_est_le_plus_haut()
    {
        var notes = new[] { Circle(0, 100, 100), Circle(80, 100, 100), Circle(160, 101, 100), Circle(240, 300, 100) };
        Assert.Equal([2, 1, 0, 0], Stacking.Heights(notes, 8, 0.7));
    }

    [Fact]
    public void Trop_loin_dans_le_temps_pas_de_pile() =>
        // AR 8 : 750 ms × 0,7 = 525 ms.
        Assert.Equal([0, 0], Stacking.Heights([Circle(0, 100, 100), Circle(526, 100, 100)], 8, 0.7));

    [Fact]
    public void Cercles_sur_la_fin_d_un_slider_descendent()
    {
        var slider = new OsuHitObject(0, 0, 100, HitObjectKind.Slider, 200, SliderTrack.Parse(0, 100, "L|100:100", 100, 1));
        Assert.Equal([0, -1, -2], Stacking.Heights([slider, Circle(300, 100, 100), Circle(400, 100, 100)], 8, 0.7));
    }

    [Fact]
    public void Le_decalage_vaut_un_dixieme_de_rayon_par_etage()
    {
        var map = BeatmapParser.Parse(["osu file format v14", "[General]", "StackLeniency:0.7", "[Difficulty]", "CircleSize:4",
            "ApproachRate:8", "[HitObjects]", "199,238,54161,1,4", "199,238,54240,5,10"]);
        var o = GameMods.None.Apply(map).HitObjects;
        Assert.Equal(199 - 3.648, o[0].X, 3);
        Assert.Equal(238 - 3.648, o[0].Y, 3);
        Assert.Equal((199.0, 238.0), (o[1].X, o[1].Y));
    }

    [Theory]
    [InlineData(0, 1800)]
    [InlineData(5, 1200)]
    [InlineData(10, 450)]
    public void Duree_d_apparition(double ar, double expected) => Assert.Equal(expected, Stacking.PreemptMs(ar), 6);
}
