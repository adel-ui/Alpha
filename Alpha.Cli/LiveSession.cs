using System.Diagnostics;
using System.Runtime.Versioning;
using Alpha.Core;

/// <summary>
/// Mode live : vraie souris, vrais clics. Déroulé :
/// 1. charge la dernière map jouée dans lazer (R pour recharger) ;
/// 2. Entrée arme Alpha ; le joueur lance la map et frappe lui-même le premier objet ;
/// 3. Alpha cale son horloge sur cette frappe, puis joue tous les objets suivants
///    quand le curseur (déplacé par le joueur) est dessus.
/// </summary>
[SupportedOSPlatform("windows")]
static class LiveSession
{
    public static int Run(CliOptions o, AlphaSettings settings)
    {
        WindowsDesktop.EnableDpiAwareness();
        var loaded = LazerSession.LoadLastPlayed(o.DataDir, o.Mods);

        while (true)
        {
            Console.WriteLine();
            Report.PrintMap(loaded);
            Console.WriteLine($"Sortie : {(o.Key is char k ? $"touche {k}" : "clic gauche")}");
            Console.WriteLine();
            Console.WriteLine("[Entrée] armer   [R] recharger la dernière map jouée   [Q] quitter");

            var key = Console.ReadKey(intercept: true).Key;
            if (key is ConsoleKey.Q or ConsoleKey.Escape) return 0;
            if (key == ConsoleKey.R)
            {
                loaded = LazerSession.LoadLastPlayed(o.DataDir, o.Mods);
                continue;
            }
            if (key != ConsoleKey.Enter) continue;

            PlayOnce(loaded, o, settings);
        }
    }

    private static void PlayOnce(LazerSession.Loaded loaded, CliOptions o, AlphaSettings settings)
    {
        if (loaded.Map.HitObjects.Count < 2)
        {
            Console.WriteLine("La map n'a pas assez d'objets.");
            return;
        }

        var hwnd = WindowsDesktop.FindOsuWindow();
        Console.WriteLine(hwnd == IntPtr.Zero
            ? "Attention : fenêtre osu! introuvable. Écran principal supposé, et pas de protection premier plan."
            : "Fenêtre osu! trouvée.");
        Console.WriteLine();
        Console.WriteLine(">> Armé. Va dans osu!, lance la map et frappe TOI-MÊME le premier objet");
        Console.WriteLine("   (Z, X ou clic, curseur dessus). Alpha se cale sur ta frappe et clique la suite.");
        Console.WriteLine("   Ensuite : bouge la souris sur les cercles, ne clique plus.");
        Console.WriteLine("   Page préc. = cliquer plus tôt, Page suiv. = plus tard. Échap = stop.");

        using var timer = new HighResolutionTimer();
        var clock = Stopwatch.StartNew();
        var triggers = new List<KeyWatcher>
        {
            new(VirtualKeys.LeftButton), new(VirtualKeys.Z), new(VirtualKeys.X),
        };
        if (o.Key is char custom) triggers.Add(new KeyWatcher(custom));

        IReadOnlyList<HitCircle> notes;
        SyncResult sync;
        while (true)
        {
            Thread.Sleep(1);
            if (WindowsDesktop.IsKeyDown(VirtualKeys.Escape))
            {
                Console.WriteLine("Annulé.");
                return;
            }

            bool pressed = false;
            foreach (var t in triggers) pressed |= t.PressedNow(); // tous lus : chacun suit son état
            if (!pressed) continue;

            var cursor = WindowsDesktop.ReadCursor(clock.Elapsed.TotalMilliseconds);

            // La fenêtre est mesurée au moment de la frappe : c'est là qu'elle est en jeu.
            var area = WindowsDesktop.GetClientArea(hwnd) ?? WindowsDesktop.PrimaryScreen();
            notes = PlayfieldMapper.For(area, settings.PlayfieldShiftOsuPx).ToCircles(loaded.Map);

            if (FirstHitSync.TryAlign(notes[0], cursor, settings.SyncRadiusFactor) is SyncResult s)
            {
                sync = s;
                break;
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Calé ! Écart entre ton curseur et le centre calculé du 1er cercle : " +
                          $"dx={sync.DeltaX:+0;-0;0} px, dy={sync.DeltaY:+0;-0;0} px (rayon {notes[0].Radius:F0} px).");

        var engine = new AlphaEngine(notes, settings);
        engine.MarkResolved(0);

        double end = notes.Max(n => Math.Max(n.TimeMs, n.EndTimeMs)) + 1500;
        var source = new WindowsCursorSource(clock, sync.OffsetMs, settings.OffsetStepMs) { StopAtMs = end };
        source.OffsetChanged += off =>
            Console.WriteLine($"  réglage : {off - sync.OffsetMs:+0;-0;0} ms (plus = plus tôt)");

        using var device = o.Key is char k ? (IDisposable)new WindowsKeyClickSink(k) : new WindowsMouseClickSink();
        IClickSink output = (IClickSink)device;
        ForegroundGuardSink? guard = null;
        if (hwnd != IntPtr.Zero) output = guard = new ForegroundGuardSink(output, hwnd);

        AlphaRunner.Run(engine, source, new LoggingClickSink(output));

        Console.WriteLine(source.StoppedByUser ? "Arrêté (Échap)." : "Fin de la map.");
        Report.PrintResult(engine);
        if (guard is { Blocked: > 0 })
            Console.WriteLine($"  {guard.Blocked} clic(s) bloqué(s) : osu! n'était pas au premier plan.");
        if (source.OffsetMs != sync.OffsetMs)
            Console.WriteLine($"  Réglage final : {source.OffsetMs - sync.OffsetMs:+0;-0;0} ms");
    }
}
