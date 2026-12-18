using Alpha.Core;
using Xunit;

namespace Alpha.Tests;

public class Rig1Tests
{
    private sealed class RecordingMover : IMouseMover
    {
        public List<(int Dx, int Dy)> Moves { get; } = new();
        public void Move(int dx, int dy) => Moves.Add((dx, dy));
    }

    // Cercle au centre (500, 300), rayon 40, frappé à t = 1000 ms.
    private static readonly HitCircle Note = new(1000, 500, 300, 40);

    [Fact]
    public void Plan_ne_bouge_pas_quand_la_force_est_nulle()
    {
        var (x, y) = Rig1Planner.Plan(new CursorSample(800, 100, 300), Note, 1, 0, 50);
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void Plan_ne_bouge_pas_dans_le_cercle()
    {
        var (x, y) = Rig1Planner.Plan(new CursorSample(900, 510, 300), Note, 1, 1, 50);
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void Plan_attend_que_le_cercle_soit_proche_dans_le_temps()
    {
        // 500 ms avant le cercle : au-delà de LeadMs (300), rien à faire.
        var (x, y) = Rig1Planner.Plan(new CursorSample(500, 100, 300), Note, 1, 1, 50);
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void Plan_ignore_les_spinners()
    {
        var spinner = new HitCircle(1000, 500, 300, 40, EndTimeMs: 2000, IsSpinner: true);
        var (x, y) = Rig1Planner.Plan(new CursorSample(900, 100, 300), spinner, 1, 1, 50);
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void Plan_va_vers_le_centre_et_plafonne_le_pas()
    {
        var (x, y) = Rig1Planner.Plan(new CursorSample(900, 100, 300), Note, 1, 1, 50);
        Assert.True(x > 0);
        Assert.Equal(0, y, 6);
        Assert.True(x <= Rig1Planner.MaxStepPx + 1e-9);
    }

    [Fact]
    public void Plus_la_force_est_grande_plus_le_pas_est_grand()
    {
        var faible = Rig1Planner.Plan(new CursorSample(900, 100, 300), Note, 1, 0.2, 50).X;
        var forte = Rig1Planner.Plan(new CursorSample(900, 100, 300), Note, 1, 0.8, 50).X;
        Assert.True(forte > faible);
    }

    [Fact]
    public void La_force_se_change_en_pleine_partie()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = new SettingsStore(new AlphaSettings(Rig1Strength: 100), path);
            var engine = new AlphaEngine(new[] { Note }, store.Current);
            var mover = new RecordingMover();
            var samples = new ReplayCursorSource(Enumerable.Range(700, 60).Select(t => new CursorSample(t, 100, 300)));
            var source = new Rig1CursorSource(samples, engine, store, mover);

            for (int i = 0; i < 30; i++) Assert.True(source.TryRead(out _));
            int before = mover.Moves.Count;
            Assert.True(before > 0);
            Assert.True(mover.Moves.Sum(m => m.Dx) > 0);

            // Coupée en pleine partie : plus aucun déplacement.
            store.Update(s => s with { Rig1Strength = 0 });
            for (int i = 0; i < 30; i++) Assert.True(source.TryRead(out _));
            Assert.Equal(before, mover.Moves.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Force_hors_bornes_refusee_et_zero_par_defaut()
    {
        Assert.Equal(0, SettingsLoader.Parse("{}").Rig1Strength);
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "Rig1Strength": 150 }"""));
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "Rig1Strength": -5 }"""));
        Assert.Equal(0, SettingsLoader.Parse("{}").SpinStrength);
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "SpinStrength": 101 }"""));
    }

    // ------------------------------------------------------------ aide aux spinners

    // Spinner centré en (500, 300), de 1000 à 2000 ms ; rayon de cercle 40 -> orbite 50 px.
    private static readonly HitCircle Spinner = new(1000, 500, 300, 40, EndTimeMs: 2000, IsSpinner: true);

    /// <summary>Un seul échantillon, sans historique d'angle visé.</summary>
    private static (double X, double Y) SpinPlan(CursorSample c, HitCircle s, double dt, double strength, int dir)
    {
        double? phase = null;
        return SpinPlanner.Plan(c, s, dt, strength, dir, ref phase);
    }

    [Fact]
    public void Spin_rattrape_la_rotation_perdue_quand_le_curseur_ne_suit_pas()
    {
        // Le curseur ne bouge pas (main immobile, déplacements avalés) : l'angle visé continue d'avancer,
        // donc la poussée grandit d'un échantillon à l'autre au lieu de rester faible.
        double? phase = null;
        var cur = new CursorSample(1500, 550, 300);
        var first = SpinPlanner.Plan(cur, Spinner, 1, 0.5, 1, ref phase);
        (double X, double Y) last = first;
        for (int i = 0; i < 20; i++) last = SpinPlanner.Plan(cur with { TimeMs = 1501 + i }, Spinner, 1, 0.5, 1, ref phase);
        Assert.True(last.Y > first.Y * 5);
    }

    [Fact]
    public void Spin_ne_freine_jamais_le_joueur_plus_rapide()
    {
        // Angle visé en retard sur le curseur : la poussée reste dans le sens de rotation.
        double? phase = 0; // angle 0 (à droite) alors que le curseur est déjà en bas (angle +π/2)
        var (_, y) = SpinPlanner.Plan(new CursorSample(1500, 500, 350), Spinner, 1, 1, 1, ref phase);
        var (x, _) = SpinPlanner.Plan(new CursorSample(1501, 500, 350), Spinner, 1, 1, 1, ref phase);
        Assert.True(x < 0); // de (500, 350) vers la gauche = sens +1, pas de retour vers la droite
    }

    [Fact]
    public void Spin_rien_hors_du_spinner()
    {
        Assert.Equal((0, 0), SpinPlan(new CursorSample(900, 550, 300), Spinner, 1, 1, 1));
        Assert.Equal((0, 0), SpinPlan(new CursorSample(2100, 550, 300), Spinner, 1, 1, 1));
        Assert.Equal((0, 0), SpinPlan(new CursorSample(1500, 550, 300), Spinner, 1, 0, 1));
    }

    [Fact]
    public void Spin_tourne_dans_le_sens_demande()
    {
        // Curseur sur l'orbite, à droite du centre : en sens +1 il descend (y écran croissant), en -1 il monte.
        var plus = SpinPlan(new CursorSample(1500, 550, 300), Spinner, 1, 1, 1);
        var moins = SpinPlan(new CursorSample(1500, 550, 300), Spinner, 1, 1, -1);
        Assert.True(plus.Y > 0);
        Assert.True(moins.Y < 0);
    }

    [Fact]
    public void Spin_plus_fort_tourne_plus_vite()
    {
        var faible = SpinPlan(new CursorSample(1500, 550, 300), Spinner, 1, 0.2, 1).Y;
        var fort = SpinPlan(new CursorSample(1500, 550, 300), Spinner, 1, 1, 1).Y;
        Assert.True(fort > faible);
    }

    [Fact]
    public void Spin_arrondit_vers_l_orbite()
    {
        // Trop près du centre : poussé vers l'extérieur. Trop loin : ramené vers l'intérieur.
        Assert.True(SpinPlan(new CursorSample(1500, 510, 300), Spinner, 1, 1, 1).X > 0);
        Assert.True(SpinPlan(new CursorSample(1500, 700, 300), Spinner, 1, 1, 1).X < 0);
    }

    [Fact]
    public void Spin_detecte_le_sens_du_joueur()
    {
        var droite = new CursorSample(0, 550, 300);
        Assert.Equal(1, SpinPlanner.Direction(droite, new CursorSample(1, 549, 310), Spinner, -1));
        Assert.Equal(-1, SpinPlanner.Direction(droite, new CursorSample(1, 549, 290), Spinner, 1));
        // Immobile : on garde le sens courant.
        Assert.Equal(-1, SpinPlanner.Direction(droite, droite, Spinner, -1));
    }

    [Fact]
    public void Pendant_un_spinner_c_est_l_aide_spinner_qui_agit_et_se_regle_en_direct()
    {
        var path = Path.GetTempFileName();
        try
        {
            // RIG 1 coupé, aide spinner à fond.
            var store = new SettingsStore(new AlphaSettings(Rig1Strength: 0, SpinStrength: 100), path);
            var engine = new AlphaEngine(new[] { Spinner }, store.Current);
            var mover = new RecordingMover();
            var samples = new ReplayCursorSource(Enumerable.Range(1100, 60).Select(t => new CursorSample(t, 550, 300)));
            var source = new Rig1CursorSource(samples, engine, store, mover);

            for (int i = 0; i < 30; i++) Assert.True(source.TryRead(out _));
            int before = mover.Moves.Count;
            Assert.True(before > 0);

            store.Update(s => s with { SpinStrength = 0 });
            for (int i = 0; i < 30; i++) Assert.True(source.TryRead(out _));
            Assert.Equal(before, mover.Moves.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
