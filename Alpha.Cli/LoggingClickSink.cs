using Alpha.Core;

/// <summary>Affiche chaque clic envoyé en mode live, pour voir que le programme agit.</summary>
sealed class LoggingClickSink(IClickSink inner) : IClickSink
{
    private int _count;

    public void Press(double timeMs)
    {
        inner.Press(timeMs);
        Console.WriteLine($"  clic {++_count,4} à {timeMs,8:F0} ms");
    }

    public void Release(double timeMs) => inner.Release(timeMs);
}

static class Report
{
    public static void PrintMap(LazerSession.Loaded loaded)
    {
        var objs = loaded.Map.HitObjects;
        Console.WriteLine($"Map    : {loaded.Map.DisplayName}");
        Console.WriteLine($"Objets : {objs.Count} ({objs.Count(o => o.Kind == HitObjectKind.Circle)} cercles, " +
                          $"{objs.Count(o => o.Kind == HitObjectKind.Slider)} sliders, " +
                          $"{objs.Count(o => o.Kind == HitObjectKind.Spinner)} spinners)");
        Console.WriteLine($"Mods   : {loaded.Mods}");
    }

    public static void PrintResult(AlphaEngine engine)
    {
        Console.WriteLine();
        Console.WriteLine($"Appuis : {engine.Presses.Count}   Ratés : {engine.MissCount}");
        if (engine.Presses.Count == 0) return;
        var offsets = engine.Presses.Select(p => p.OffsetMs).ToList();
        Console.WriteLine($"Écart moyen : {offsets.Average():+0.0;-0.0;0} ms   max : {offsets.Max(Math.Abs):F0} ms");
    }
}
