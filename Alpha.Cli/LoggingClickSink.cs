using System.Collections.Concurrent;
using Alpha.Core;

/// <summary>
/// Affiche chaque clic envoyé en mode manuel, pour voir que le programme agit.
/// L'affichage se fait dans un fil à part : écrire dans la console peut prendre plusieurs ms
/// et ne doit pas retarder la boucle qui clique.
/// </summary>
sealed class LoggingClickSink : IClickSink, IDisposable
{
    private readonly IClickSink _inner;
    private readonly BlockingCollection<string> _lines = new();
    private readonly Thread _printer;
    private int _count;

    public LoggingClickSink(IClickSink inner)
    {
        _inner = inner;
        _printer = new Thread(() =>
        {
            foreach (var line in _lines.GetConsumingEnumerable()) Console.WriteLine(line);
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        _printer.Start();
    }

    public void Press(double timeMs)
    {
        _inner.Press(timeMs);
        _lines.Add($"  clic {++_count,4} à {timeMs,8:F0} ms");
    }

    public void Release(double timeMs) => _inner.Release(timeMs);

    /// <summary>Termine l'affichage en attente avant de rendre la main.</summary>
    public void Dispose()
    {
        _lines.CompleteAdding();
        _printer.Join(2000);
        _lines.Dispose();
    }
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
