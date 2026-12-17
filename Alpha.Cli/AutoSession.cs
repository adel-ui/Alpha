using System.Diagnostics;
using System.Runtime.Versioning;
using Alpha.Core;

/// <summary>
/// Mode automatique, avec tosu : plus besoin de frapper la première note.
/// Alpha attend qu'une partie commence dans osu!, charge la map en cours (fichier servi par tosu, ou base
/// de lazer), suit le temps exact de la partie, gère pause / relance / fin, et corrige sa latence
/// d'après les écarts mesurés par osu!. La correction est gardée dans alpha.json pour les parties suivantes.
/// </summary>
[SupportedOSPlatform("windows")]
static class AutoSession
{
    public static int Run(TosuClient tosu, Stopwatch local, CliOptions o, AlphaSettings settings, string settingsPath)
    {
        Console.WriteLine();
        Console.WriteLine("tosu détecté : MODE AUTOMATIQUE.");
        Console.WriteLine("  Lance une map dans osu! : Alpha se cale tout seul, tu bouges juste la souris.");
        Console.WriteLine("  En jeu : F8 = couper / remettre Alpha ; Page préc. = cliquer plus tôt, Page suiv. = plus tard.");
        Console.WriteLine($"  Sortie : {(o.Key is char k ? $"touche {k}" : "clic gauche")}. Correction de latence : {settings.ClockOffsetMs:+0.0;-0.0;0} ms.");
        Console.WriteLine("  Dans cette fenêtre : [Q] quitter.");

        var hwnd = WindowsDesktop.FindOsuWindow();
        var cache = new Dictionary<string, Beatmap>();
        using var timer = new HighResolutionTimer();

        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("En attente d'une partie...");
            while (tosu.Latest is not { IsPlaying: true })
            {
                if (QuitRequested()) return 0;
                Thread.Sleep(20);
            }

            if (hwnd == IntPtr.Zero || !WindowsDesktop.GetClientArea(hwnd).HasValue)
                hwnd = WindowsDesktop.FindOsuWindow();

            double adjust = PlayOne(tosu, local, o, settings, hwnd, cache);
            if (Math.Abs(adjust - settings.ClockOffsetMs) >= 0.5)
            {
                settings = settings with { ClockOffsetMs = Math.Round(adjust, 1) };
                try { SettingsLoader.Save(settings, settingsPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"  (correction non enregistrée : {e.Message})");
                }
            }
        }
    }

    private static bool QuitRequested()
    {
        if (!Console.KeyAvailable) return false;
        var key = Console.ReadKey(intercept: true).Key;
        return key is ConsoleKey.Q or ConsoleKey.Escape;
    }

    /// <summary>Joue une partie, de son début à sa fin (ou relance). Retourne la correction de latence finale.</summary>
    private static double PlayOne(TosuClient tosu, Stopwatch local, CliOptions o, AlphaSettings settings,
        IntPtr hwnd, Dictionary<string, Beatmap> cache)
    {
        var snap = tosu.Latest!;
        using var log = SessionLog.Create();
        log.Settings(settings);
        log.Line($"Mode automatique (tosu). Map : {snap.MapName}");
        log.Line($"Checksum : {snap.Checksum} ; mods tosu : {(snap.Mods.Count == 0 ? "aucun" : string.Join(",", snap.Mods))} ; vitesse {snap.Rate:0.##}");
        log.Line($"Sortie : {(o.Key is char ok ? $"touche {ok}" : "clic gauche")}");

        var raw = LoadMap(tosu, snap, o.DataDir, cache, log);
        if (raw is null)
        {
            Console.WriteLine($"Map introuvable : {snap.MapName}. Alpha ne joue pas cette partie (voir le log).");
            log.Line("Map introuvable : partie ignorée.");
            while (tosu.Latest is { IsPlaying: true } s && s.Checksum == snap.Checksum) Thread.Sleep(50);
            return settings.ClockOffsetMs;
        }

        var mods = snap.ToGameMods();
        var unsupported = snap.Unsupported.ToList();
        var map = mods.Apply(raw);
        var measured = hwnd == IntPtr.Zero ? null : WindowsDesktop.GetClientArea(hwnd);
        var area = measured ?? WindowsDesktop.PrimaryScreen();
        var mapper = PlayfieldMapper.For(area, settings.PlayfieldShiftOsuPx);
        var notes = mapper.ToCircles(map);
        log.Mapping(area, measured is not null, mapper);
        log.Line($"Objets : {notes.Count}, CS {map.CircleSize:0.##}, mods appliqués {mods}");

        Console.WriteLine($"Partie : {snap.MapName}   mods : {mods}   ({notes.Count} objets)");
        if (unsupported.Count > 0)
        {
            var list = string.Join(", ", unsupported);
            Console.WriteLine($"  Attention : mod(s) non géré(s) par Alpha ({list}) : il risque de rater.");
            log.Line($"Mods non gérés : {list}");
        }
        if (notes.Count == 0) return settings.ClockOffsetMs;

        var engine = new AlphaEngine(notes, settings);
        var source = new TosuCursorSource(tosu, local, mods.Rate, settings.ClockOffsetMs, settings.OffsetStepMs);
        var tuner = new LatencyTuner();
        bool tuning = settings.AutoTune;
        int processed = 0;
        var residuals = new List<double>();
        IReadOnlyList<double> lastErrors = [];

        source.Snapshot += s =>
        {
            lastErrors = s.HitErrors;
            if (s.HitErrors.Count < processed) processed = 0;
            if (!tuning) { processed = s.HitErrors.Count; return; }

            // La k-ième frappe jugée par osu! correspond à la k-ième frappe d'Alpha hors spinner.
            var presses = engine.Presses.Where(p => !engine.Notes[p.NoteIndex].IsSpinner).ToList();
            for (; processed < s.HitErrors.Count; processed++)
            {
                if (processed >= presses.Count)
                {
                    tuning = false;
                    log.Line("Auto-réglage coupé : osu! compte plus de frappes qu'Alpha (clic à la main ?).");
                    break;
                }
                double residual = s.HitErrors[processed] / mods.Rate - presses[processed].OffsetMs;
                residuals.Add(residual);
                source.AdjustMs += tuner.Add(residual);
            }
        };
        source.ManualAdjust += step =>
        {
            Console.WriteLine($"  réglage : {source.AdjustMs:+0;-0;0} ms (plus = plus tôt)");
            log.Line($"Réglage manuel {step:+0;-0;0} ms -> {source.AdjustMs:+0.0;-0.0;0} ms");
        };

        using var device = o.Key is char key ? (IDisposable)new WindowsKeyClickSink(key) : new WindowsMouseClickSink();
        IClickSink output = (IClickSink)device;
        ForegroundGuardSink? guard = null;
        if (hwnd != IntPtr.Zero) output = guard = new ForegroundGuardSink(output, hwnd);

        int pauses = 0;
        try
        {
            while (true)
            {
                AlphaRunner.Run(engine, source, output);
                if (source.StopReason == TosuStop.Paused)
                {
                    pauses++;
                    if (!source.WaitResume()) break;
                    continue;
                }
                if (source.StopReason == TosuStop.Disabled)
                {
                    Console.WriteLine("  Alpha coupé (F8). F8 pour le remettre.");
                    log.Line("Coupé (F8).");
                    if (!source.WaitEnabled()) break;
                    Console.WriteLine("  Alpha remis.");
                    log.Line("Remis (F8).");
                    continue;
                }
                break;
            }
        }
        catch (Exception e)
        {
            log.Line($"ERREUR pendant la partie : {e}");
            throw;
        }

        var outcome = source.StopReason == TosuStop.Restarted ? "Map relancée." : "Partie finie.";
        Console.WriteLine(outcome);
        Report.PrintResult(engine);
        if (lastErrors.Count > 0)
        {
            var real = lastErrors.Select(e => e / mods.Rate).ToList();
            Console.WriteLine($"Mesuré par osu! : écart moyen {real.Average():+0.0;-0.0;0} ms sur {real.Count} frappes " +
                              "(+ = en retard).");
        }
        Console.WriteLine($"Correction de latence : {source.AdjustMs:+0.0;-0.0;0} ms" +
                          (tuner.Samples > 0 ? $" (auto-réglage : {tuner.TotalMs:+0.0;-0.0;0} ms sur {tuner.Samples} frappes)" : ""));
        if (guard is { Blocked: > 0 })
            Console.WriteLine($"  {guard.Blocked} clic(s) bloqué(s) : osu! n'était pas au premier plan.");

        log.Line(outcome);
        log.Line($"Appuis : {engine.Presses.Count}, ratés : {engine.MissCount}, pauses/attentes : {pauses}, " +
                 $"clics bloqués : {guard?.Blocked ?? 0}");
        log.Line($"Écarts osu! reçus : {lastErrors.Count} ; " +
                 (residuals.Count > 0 ? $"erreur d'horloge moyenne {residuals.Average():+0.0;-0.0;0} ms ; " : "") +
                 $"correction finale {source.AdjustMs:+0.0;-0.0;0} ms (départ {settings.ClockOffsetMs:+0.0;-0.0;0})");
        log.Details(engine);
        Console.WriteLine($"Log : {log.FilePath}");
        return source.AdjustMs;
    }

    /// <summary>Le .osu de la partie : servi par tosu (vérifié par son MD5), sinon cherché dans la base de lazer.</summary>
    private static Beatmap? LoadMap(TosuClient tosu, TosuSnapshot snap, string? dataDir,
        Dictionary<string, Beatmap> cache, SessionLog log)
    {
        if (snap.Checksum.Length > 0 && cache.TryGetValue(snap.Checksum, out var cached)) return cached;

        Beatmap? map = null;
        var bytes = tosu.TryFetchBeatmapFile();
        if (bytes is not null)
        {
            var md5 = TosuClient.Md5(bytes);
            if (snap.Checksum.Length == 0 || md5 == snap.Checksum)
            {
                map = TosuClient.ParseBeatmap(bytes);
                log.Line("Fichier .osu : servi par tosu.");
            }
            else log.Line($"Fichier servi par tosu ignoré : MD5 {md5} différent du checksum.");
        }
        else log.Line($"tosu ne sert pas le fichier .osu ({tosu.LastError}).");

        if (map is null && snap.Checksum.Length > 0)
        {
            var dir = dataDir ?? LazerBeatmapLocator.ResolveDataDir(LazerBeatmapLocator.DefaultDataDir);
            var path = LazerBeatmapLocator.FindOsuFileByMd5(dir, snap.Checksum);
            if (path is not null)
            {
                map = BeatmapParser.ParseFile(path);
                log.Line($"Fichier .osu : base de lazer, {path}");
            }
            else log.Line("Introuvable non plus dans la base de lazer.");
        }

        if (map is not null && snap.Checksum.Length > 0) cache[snap.Checksum] = map;
        return map;
    }
}
