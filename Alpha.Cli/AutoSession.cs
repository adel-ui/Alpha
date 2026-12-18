using System.Diagnostics;
using System.Runtime.Versioning;
using Alpha.Core;

/// <summary>Mode automatique (tosu) en console : affiche ce que fait AutoPlayer. Q ou Échap ici pour quitter.</summary>
[SupportedOSPlatform("windows")]
static class AutoSession
{
    public static int Run(TosuClient tosu, Stopwatch local, CliOptions o, SettingsStore store)
    {
        var settings = store.Current;
        var key = o.Key ?? settings.OutputChar;
        Console.WriteLine();
        Console.WriteLine("tosu détecté : MODE AUTOMATIQUE.");
        Console.WriteLine("  Lance une map dans osu! : Alpha se cale tout seul, tu bouges juste la souris.");
        Console.WriteLine("  En jeu : F8 = couper / remettre Alpha ; Page préc. = cliquer plus tôt, Page suiv. = plus tard.");
        Console.WriteLine($"  Sortie : {(key is char k ? $"touche {k}" : "clic gauche")}. Correction de latence : {settings.ClockOffsetMs:+0.0;-0.0;0} ms.");
        Console.WriteLine("  Dans cette fenêtre : [Q] quitter.");

        var player = new AutoPlayer(tosu, local, store, SessionLog.DefaultDirectory, o.DataDir, o.Key);
        player.Message += text => Console.WriteLine(text);
        player.Switch.Changed += on => Console.WriteLine(on ? "  Alpha remis." : "  Alpha coupé (F8 pour le remettre).");
        player.PhaseChanged += phase =>
        {
            if (phase != AlphaPhase.WaitingForGame) return;
            Console.WriteLine();
            Console.WriteLine("En attente d'une partie...");
        };
        player.GameFinished += Print;

        using var cancel = new CancellationTokenSource();
        var quitWatcher = new Thread(() =>
        {
            while (!cancel.IsCancellationRequested)
            {
                if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key is ConsoleKey.Q or ConsoleKey.Escape)
                {
                    cancel.Cancel();
                    return;
                }
                Thread.Sleep(50);
            }
        }) { IsBackground = true };
        quitWatcher.Start();

        player.Run(cancel.Token);
        return 0;
    }

    private static void Print(GameSummary s)
    {
        Console.WriteLine(s.Outcome);
        Console.WriteLine();
        Console.WriteLine($"Appuis : {s.Presses}   Ratés : {s.Misses}");
        if (s.OsuMeanErrorMs is double mean)
            Console.WriteLine($"Mesuré par osu! : écart moyen {mean:+0.0;-0.0;0} ms sur {s.OsuHits} frappes (+ = en retard).");
        Console.WriteLine($"Correction de latence : {s.AdjustMs:+0.0;-0.0;0} ms" +
                          (s.AutoTuneSamples > 0 ? $" (auto-réglage : {s.AutoTuneMs:+0.0;-0.0;0} ms sur {s.AutoTuneSamples} frappes)" : ""));
        if (s.Blocked > 0)
            Console.WriteLine($"  {s.Blocked} clic(s) bloqué(s) : osu! n'était pas au premier plan.");
        Console.WriteLine($"Log : {s.LogPath}");
    }
}
