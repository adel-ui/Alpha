using System.Globalization;

namespace Alpha.Core;

/// <summary>Fournit les positions successives du curseur, temps croissant.</summary>
public interface ICursorSource
{
    bool TryRead(out CursorSample sample);
}

/// <summary>Reçoit les appuis et relâchements décidés par le moteur.</summary>
public interface IClickSink
{
    void Press(double timeMs);
    void Release(double timeMs);
}

/// <summary>Sortie réelle (souris, clavier) : Dispose relâche ce qui est resté enfoncé.</summary>
public interface IClickDevice : IClickSink, IDisposable;

/// <summary>
/// Alterne entre deux sorties, un appui sur deux (comme on alterne Z / X à la main).
/// Chaque relâchement va à la sortie du dernier appui.
/// </summary>
public sealed class AlternatingClickSink(IClickDevice first, IClickDevice second) : IClickDevice
{
    private IClickDevice _next = first;
    private IClickDevice? _held;

    public void Press(double timeMs)
    {
        _held?.Release(timeMs);
        _held = _next;
        _next = ReferenceEquals(_next, first) ? second : first;
        _held.Press(timeMs);
    }

    public void Release(double timeMs)
    {
        _held?.Release(timeMs);
        _held = null;
    }

    public void Dispose()
    {
        first.Dispose();
        second.Dispose();
    }
}

/// <summary>Rejoue un enregistrement de curseur : lignes "temps,x,y" (ms, pixels écran).</summary>
public sealed class ReplayCursorSource : ICursorSource
{
    private readonly IEnumerator<CursorSample> _samples;

    public ReplayCursorSource(IEnumerable<CursorSample> samples) => _samples = samples.GetEnumerator();

    public static ReplayCursorSource FromFile(string path) => new(ParseLines(File.ReadLines(path)));

    public static IEnumerable<CursorSample> ParseLines(IEnumerable<string> lines)
    {
        double last = double.NegativeInfinity;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var p = line.Split(',');
            if (p.Length != 3) throw new FormatException($"Ligne de rejeu invalide : {line}");
            var s = new CursorSample(D(p[0]), D(p[1]), D(p[2]));
            if (s.TimeMs < last) throw new FormatException($"Temps non croissant : {line}");
            last = s.TimeMs;
            yield return s;
        }
    }

    public bool TryRead(out CursorSample sample)
    {
        if (_samples.MoveNext()) { sample = _samples.Current; return true; }
        sample = default;
        return false;
    }

    private static double D(string s) => double.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
}

public readonly record struct ClickEvent(double TimeMs, ActionKind Kind);

/// <summary>Enregistre les clics au lieu de les envoyer : pour les tests et l'analyse.</summary>
public sealed class RecordingClickSink : IClickSink
{
    private readonly List<ClickEvent> _events = new();
    public IReadOnlyList<ClickEvent> Events => _events;
    public void Press(double timeMs) => _events.Add(new ClickEvent(timeMs, ActionKind.Press));
    public void Release(double timeMs) => _events.Add(new ClickEvent(timeMs, ActionKind.Release));
}

/// <summary>Relie une source de curseur, le moteur et une sortie de clics.</summary>
public static class AlphaRunner
{
    public static AlphaEngine Run(IReadOnlyList<HitCircle> notes, ICursorSource source, IClickSink sink,
        AlphaSettings? settings = null) =>
        Run(new AlphaEngine(notes, settings), source, sink);

    /// <summary>
    /// Fait tourner le moteur jusqu'à la fin de la source. Si le bouton est encore tenu à la fin
    /// (arrêt pendant un slider, exception...), il est toujours relâché.
    /// </summary>
    public static AlphaEngine Run(AlphaEngine engine, ICursorSource source, IClickSink sink)
    {
        double last = 0;
        try
        {
            while (source.TryRead(out var sample))
            {
                last = sample.TimeMs;
                switch (engine.Step(sample))
                {
                    case ActionKind.Press: sink.Press(sample.TimeMs); break;
                    case ActionKind.Release: sink.Release(sample.TimeMs); break;
                }
            }
        }
        finally
        {
            if (engine.IsHolding)
            {
                engine.ForceRelease();
                sink.Release(last);
            }
        }
        return engine;
    }
}

/// <summary>Résultat du calage : décalage d'horloge et écart entre le curseur et le centre du premier cercle.</summary>
public readonly record struct SyncResult(double OffsetMs, double DeltaX, double DeltaY)
{
    public double Distance => Math.Sqrt(DeltaX * DeltaX + DeltaY * DeltaY);
}

/// <summary>
/// Calage sur la frappe du joueur : quand il tape le premier objet, l'horloge brute vaut rawTime
/// et la map est à first.TimeMs ; d'où le décalage à ajouter à l'horloge brute.
/// Refusé si le curseur est trop loin du premier cercle (clic dans un menu, par exemple).
/// </summary>
public static class FirstHitSync
{
    public static SyncResult? TryAlign(HitCircle first, CursorSample rawAtPress, double radiusFactor)
    {
        double dx = rawAtPress.X - first.X, dy = rawAtPress.Y - first.Y;
        double max = first.Radius * radiusFactor;
        if (!first.IsSpinner && dx * dx + dy * dy > max * max) return null;
        return new SyncResult(first.TimeMs - rawAtPress.TimeMs, dx, dy);
    }
}
