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
    public static int Run(CliOptions o, SettingsStore store)
    {
        using var instance = new Mutex(true, AlphaInstance.MutexName, out bool first);
        if (!first)
        {
            Console.WriteLine("Alpha est déjà ouvert (application ou console) : ferme-le d'abord.");
            return 1;
        }

        var settings = store.Current;
        WindowsDesktop.EnableDpiAwareness();

        // Avec tosu : mode automatique (pas de frappe de calage). Sans : mode manuel ci-dessous.
        if (WindowsDesktop.IsOsuElevated() && !Environment.IsPrivilegedProcess)
        {
            Console.WriteLine("ATTENTION : " + AlphaInstance.ElevatedOsuWarning);
            Console.WriteLine();
        }

        var local = Stopwatch.StartNew();
        using var tosu = new TosuClient(settings.TosuAddress, local);
        tosu.Start();
        using var launched = TosuLauncher.EnsureRunning(settings.TosuPath, AppContext.BaseDirectory,
            Path.Combine(SessionLog.DefaultDirectory, "tosu.log"), text => Console.WriteLine(text));
        Console.WriteLine(launched is null ? "Connexion à tosu..." : "Démarrage de tosu (quelques secondes)...");
        if (tosu.WaitForData(TimeSpan.FromSeconds(launched is null ? 3 : 25)))
            return AutoSession.Run(tosu, local, o, store);

        Console.WriteLine("tosu ne répond pas : MODE MANUEL (tu frappes la 1re note pour caler Alpha).");
        Console.WriteLine(launched is null
            ? "Indique le chemin de tosu.exe dans alpha.json (TosuPath) : Alpha le lancera tout seul."
            : $"Voir {Path.Combine(AppContext.BaseDirectory, "Alpha logs", "tosu.log")}. Alpha passera en automatique dès que tosu répond.");
        var loaded = LazerSession.LoadLastPlayed(o.DataDir, o.Mods);

        while (true)
        {
            Console.WriteLine();
            Report.PrintMap(loaded);
            Console.WriteLine($"Sortie : {(o.Key is char k ? $"touche {k}" : "clic gauche")}");
            Console.WriteLine();
            Console.WriteLine("[Entrée] armer   [R] recharger la dernière map jouée   [Q] quitter");

            while (!Console.KeyAvailable)
            {
                if (tosu.MessageCount > 0) return AutoSession.Run(tosu, local, o, store);
                Thread.Sleep(50);
            }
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

        using var log = SessionLog.Create();
        log.Settings(settings);
        log.Map(loaded);
        log.Line($"Sortie : {(o.Key is char ok ? $"touche {ok}" : "clic gauche")}");

        var hwnd = WindowsDesktop.FindOsuWindow();
        log.Line(hwnd == IntPtr.Zero ? "Fenêtre osu! introuvable." : "Fenêtre osu! trouvée.");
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

        log.Line("Armé : en attente de la frappe sur le premier objet.");

        IReadOnlyList<HitCircle> notes;
        SyncResult sync;
        while (true)
        {
            Thread.Sleep(1);
            if (WindowsDesktop.IsKeyDown(VirtualKeys.Escape))
            {
                Console.WriteLine("Annulé.");
                log.Line("Annulé (Échap) avant le calage.");
                return;
            }

            bool pressed = false;
            foreach (var t in triggers) pressed |= t.PressedNow(); // tous lus : chacun suit son état
            if (!pressed) continue;

            var cursor = WindowsDesktop.ReadCursor(clock.Elapsed.TotalMilliseconds);

            // La fenêtre est mesurée au moment de la frappe : c'est là qu'elle est en jeu.
            var measured = WindowsDesktop.GetClientArea(hwnd);
            var area = measured ?? WindowsDesktop.PrimaryScreen();
            var mapper = PlayfieldMapper.For(area, settings.PlayfieldShiftOsuPx);
            notes = mapper.ToCircles(loaded.Map);

            if (FirstHitSync.TryAlign(notes[0], cursor, settings.SyncRadiusFactor) is SyncResult s)
            {
                sync = s;
                log.Mapping(area, measured is not null, mapper);
                log.Line($"Calé : frappe à {cursor.TimeMs:F0} ms (horloge brute), curseur ({cursor.X:F0}, {cursor.Y:F0}), " +
                         $"1er objet ({notes[0].X:F0}, {notes[0].Y:F0}) à {notes[0].TimeMs:F0} ms ; " +
                         $"dx={s.DeltaX:+0;-0;0} dy={s.DeltaY:+0;-0;0} ; décalage horloge {s.OffsetMs:F0} ms");
                break;
            }

            log.Line($"Frappe ignorée : curseur ({cursor.X:F0}, {cursor.Y:F0}) trop loin du 1er objet " +
                     $"({notes[0].X:F0}, {notes[0].Y:F0}), max {notes[0].Radius * settings.SyncRadiusFactor:F0} px.");
        }

        Console.WriteLine();
        Console.WriteLine($"Calé ! Écart entre ton curseur et le centre calculé du 1er cercle : " +
                          $"dx={sync.DeltaX:+0;-0;0} px, dy={sync.DeltaY:+0;-0;0} px (rayon {notes[0].Radius:F0} px).");

        var engine = new AlphaEngine(notes, settings);
        engine.MarkResolved(0);

        double end = notes.Max(n => Math.Max(n.TimeMs, n.EndTimeMs)) + 1500;
        var source = new WindowsCursorSource(clock, sync.OffsetMs, settings.OffsetStepMs) { StopAtMs = end };
        source.OffsetChanged += off =>
        {
            Console.WriteLine($"  réglage : {off - sync.OffsetMs:+0;-0;0} ms (plus = plus tôt)");
            log.Line($"Réglage du décalage : {off - sync.OffsetMs:+0;-0;0} ms");
        };

        // Tant qu'Alpha n'a rien joué, une nouvelle frappe sur le 1er objet refait le calage :
        // si le premier calage venait d'un clic de menu, la vraie frappe le corrige.
        var watched = new RecalibratingSource(source, triggers, clock,
            canRecalibrate: () => engine.Presses.Count == 0 && engine.MissCount == 0,
            tryAlign: raw => FirstHitSync.TryAlign(notes[0], raw, settings.SyncRadiusFactor));
        watched.Recalibrated += (s, raw) =>
        {
            double userAdjust = source.OffsetMs - sync.OffsetMs;
            source.Rebase(s.OffsetMs + userAdjust);
            log.Line($"Recalé : frappe à {raw.TimeMs:F0} ms (horloge brute), curseur ({raw.X:F0}, {raw.Y:F0}) ; " +
                     $"dx={s.DeltaX:+0;-0;0} dy={s.DeltaY:+0;-0;0} ; décalage horloge {s.OffsetMs:F0} ms " +
                     $"(avant {sync.OffsetMs:F0} ms)");
            Console.WriteLine($"Recalé sur ta nouvelle frappe : dx={s.DeltaX:+0;-0;0} px, dy={s.DeltaY:+0;-0;0} px.");
            sync = s;
        };
        watched.Ignored += raw =>
            log.Line($"Frappe ignorée après calage : curseur ({raw.X:F0}, {raw.Y:F0}) hors du 1er objet.");

        using var device = o.Key is char k ? (IDisposable)new WindowsKeyClickSink(k) : new WindowsMouseClickSink();
        IClickSink output = (IClickSink)device;
        ForegroundGuardSink? guard = null;
        if (hwnd != IntPtr.Zero) output = guard = new ForegroundGuardSink(output, hwnd);

        try
        {
            using var printed = new LoggingClickSink(output);
            AlphaRunner.Run(engine, watched, printed);
        }
        catch (Exception e)
        {
            log.Line($"ERREUR pendant la partie : {e}");
            throw;
        }

        var outcome = source.StoppedByUser ? "Arrêté (Échap)." : "Fin de la map.";
        Console.WriteLine(outcome);
        Report.PrintResult(engine);
        if (guard is { Blocked: > 0 })
            Console.WriteLine($"  {guard.Blocked} clic(s) bloqué(s) : osu! n'était pas au premier plan.");
        if (source.OffsetMs != sync.OffsetMs)
            Console.WriteLine($"  Réglage final : {source.OffsetMs - sync.OffsetMs:+0;-0;0} ms");

        log.Line(outcome);
        log.Line($"Appuis : {engine.Presses.Count}, ratés : {engine.MissCount}, " +
                 $"clics bloqués (osu! pas au premier plan) : {guard?.Blocked ?? 0}, " +
                 $"réglage final : {source.OffsetMs - sync.OffsetMs:+0;-0;0} ms");
        log.Details(engine);
        Console.WriteLine($"Log : {log.FilePath}");
    }
}

/// <summary>
/// Enveloppe la source de curseur : avant le premier clic d'Alpha, surveille les frappes du joueur
/// et signale celles qui tombent sur le 1er objet (nouveau calage) ou à côté.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class RecalibratingSource(
    WindowsCursorSource inner,
    IReadOnlyList<KeyWatcher> triggers,
    Stopwatch clock,
    Func<bool> canRecalibrate,
    Func<CursorSample, SyncResult?> tryAlign) : ICursorSource
{
    private bool _done;

    public event Action<SyncResult, CursorSample>? Recalibrated;
    public event Action<CursorSample>? Ignored;

    public bool TryRead(out CursorSample sample)
    {
        if (!_done)
        {
            if (!canRecalibrate()) _done = true; // Alpha a joué : on ne touche plus à l'horloge.
            else
            {
                bool pressed = false;
                foreach (var t in triggers) pressed |= t.PressedNow();
                if (pressed)
                {
                    var raw = WindowsDesktop.ReadCursor(clock.Elapsed.TotalMilliseconds);
                    if (tryAlign(raw) is SyncResult s) Recalibrated?.Invoke(s, raw);
                    else Ignored?.Invoke(raw);
                }
            }
        }
        return inner.TryRead(out sample);
    }
}
