using System.Diagnostics;
using System.Runtime.Versioning;

namespace Alpha.Core;

/// <summary>Où en est la boucle de jeu.</summary>
public enum AlphaPhase
{
    WaitingForTosu,
    WaitingForGame,
    Playing,
    Paused,
    Stopped,
}

/// <summary>
/// Partie en cours, pour l'affichage (mis à jour ~10 fois par seconde).
/// Errors : les écarts mesurés par osu! depuis le début de la partie (ms réelles, + = en retard).
/// </summary>
public sealed record LiveGame(string MapName, string Mods, int Objects, int Presses, int Misses, double AdjustMs,
    IReadOnlyList<double> Errors);

/// <summary>Bilan d'une partie. Errors : tous les écarts mesurés par osu! (ms réelles, + = en retard).</summary>
public sealed record GameSummary(
    string MapName,
    string Mods,
    int Objects,
    int Presses,
    int Misses,
    string Outcome,
    int OsuHits,
    double? OsuMeanErrorMs,
    double AdjustMs,
    double AutoTuneMs,
    int AutoTuneSamples,
    int Blocked,
    string LogPath,
    IReadOnlyList<double> Errors);

/// <summary>
/// Mode automatique, avec tosu : attend qu'une partie commence dans osu!, charge la map en cours
/// (fichier servi par tosu, ou base de lazer), suit le temps exact de la partie, gère pause / relance / fin,
/// et corrige la latence d'après les écarts mesurés par osu! (gardée dans les réglages).
/// Tout est signalé par événements, appelés depuis le fil de la boucle de jeu.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AutoPlayer
{
    private readonly TosuClient _tosu;
    private readonly Stopwatch _local;
    private readonly SettingsStore _store;
    private readonly string? _logDir;
    private readonly string? _dataDir;
    private readonly char? _keyOverride;
    private readonly Dictionary<string, Beatmap> _cache = new();
    private volatile LiveGame? _current;
    private AlphaPhase _phase = AlphaPhase.WaitingForTosu;

    public AutoPlayer(TosuClient tosu, Stopwatch local, SettingsStore store,
        string? logDir = null, string? dataDir = null, char? keyOverride = null)
    {
        _tosu = tosu;
        _local = local;
        _store = store;
        _logDir = logDir;
        _dataDir = dataDir;
        _keyOverride = keyOverride;
    }

    public AlphaSwitch Switch { get; } = new();
    public AlphaPhase Phase => _phase;
    public LiveGame? Current => _current;

    public event Action<string>? Message;
    public event Action<AlphaPhase>? PhaseChanged;
    public event Action<GameSummary>? GameFinished;

    private void Info(string text) => Message?.Invoke(text);

    private void SetPhase(AlphaPhase phase)
    {
        if (_phase == phase) return;
        _phase = phase;
        PhaseChanged?.Invoke(phase);
    }

    /// <summary>Joue partie après partie jusqu'à l'annulation.</summary>
    public void Run(CancellationToken cancel)
    {
        using var timer = new HighResolutionTimer();
        var hwnd = WindowsDesktop.FindOsuWindow();
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                SetPhase(AlphaPhase.WaitingForGame);
                while (_tosu.Latest is not { IsPlaying: true })
                {
                    if (cancel.IsCancellationRequested) return;
                    Switch.PollHotkey();
                    Thread.Sleep(20);
                }

                if (hwnd == IntPtr.Zero || !WindowsDesktop.GetClientArea(hwnd).HasValue)
                    hwnd = WindowsDesktop.FindOsuWindow();
                PlayOne(hwnd, cancel);
            }
        }
        finally
        {
            _current = null;
            SetPhase(AlphaPhase.Stopped);
        }
    }

    private void PlayOne(IntPtr hwnd, CancellationToken cancel)
    {
        var settings = _store.Current;
        var snap = _tosu.Latest!;
        using var log = SessionLog.Create(_logDir);
        var outputText = ClickOutput.Describe(settings, _keyOverride);
        log.Settings(settings);
        log.Line($"Mode automatique (tosu). Map : {snap.MapName}");
        log.Line($"Checksum : {snap.Checksum} ; mods tosu : {(snap.Mods.Count == 0 ? "aucun" : string.Join(",", snap.Mods))} ; vitesse {snap.Rate:0.##}");
        log.Line($"Sortie : {outputText}");
        log.Line($"RIG 1 : force {settings.Rig1Strength:0} % ; aide spinner : {settings.SpinStrength:0} % " +
                 "(valeurs au départ, modifiables pendant la partie).");

        var raw = LoadMap(snap, log);
        if (raw is null)
        {
            Info($"Map introuvable : {snap.MapName}. Alpha ne joue pas cette partie (voir le log).");
            log.Line("Map introuvable : partie ignorée.");
            while (!cancel.IsCancellationRequested && _tosu.Latest is { IsPlaying: true } s && s.Checksum == snap.Checksum)
                Thread.Sleep(50);
            return;
        }

        var mods = snap.ToGameMods();
        var unsupported = snap.Unsupported.ToList();
        var map = mods.Apply(raw);
        var measured = hwnd == IntPtr.Zero ? null : WindowsDesktop.GetClientArea(hwnd);
        var area = measured ?? WindowsDesktop.PrimaryScreen();
        var mapper = PlayfieldMapper.For(area, settings.PlayfieldShiftOsuPx);
        var notes = mapper.ToCircles(map);
        log.Mapping(area, measured is not null, mapper);
        double greatWindow = map.GreatWindowMs / mods.Rate;
        log.Line($"Objets : {notes.Count}, CS {map.CircleSize:0.##}, OD {map.OverallDifficulty:0.##} " +
                 $"(300 jusqu'à ±{greatWindow:0.#} ms), mods appliqués {mods}");

        Info($"Partie : {snap.MapName}   mods : {mods}   ({notes.Count} objets)");
        if (unsupported.Count > 0)
        {
            var list = string.Join(", ", unsupported);
            Info($"Attention : mod(s) non géré(s) par Alpha ({list}) : il risque de rater.");
            log.Line($"Mods non gérés : {list}");
        }
        if (notes.Count == 0) return;

        if (snap.IsLoading(notes[0].TimeMs, settings.MaxLateMs))
        {
            // Rien à jouer : ni touche ni souris. La vraie partie est reprise par Run dès que le temps repart au début.
            log.Line($"Chargement : temps du menu ({snap.LiveMs:F0} ms), Alpha attend le début de la partie.");
            while (!cancel.IsCancellationRequested && _tosu.Latest is { } s && s.Checksum == snap.Checksum
                   && s.IsLoading(notes[0].TimeMs, settings.MaxLateMs))
            {
                Switch.PollHotkey();
                Thread.Sleep(5);
            }
            return;
        }

        var engine = new AlphaEngine(notes, settings, greatWindow);
        var source = new TosuCursorSource(_tosu, _local, mods.Rate, settings.ClockOffsetMs, settings.OffsetStepMs, Switch, cancel);
        var tuner = new LatencyTuner();
        bool tuning = settings.AutoTune;
        int processed = 0;
        var residuals = new List<double>();
        IReadOnlyList<double> lastErrors = [];
        var modsText = mods.ToString();
        _current = new LiveGame(snap.MapName, modsText, notes.Count, 0, 0, source.AdjustMs, []);
        SetPhase(AlphaPhase.Playing);

        double trackedAt = double.NegativeInfinity;
        source.Snapshot += s =>
        {
            // Suivi (diagnostic) et affichage : temps lu par tosu, horloge d'Alpha et curseur, ~10 fois par seconde.
            bool track = s.ReceivedAtMs - trackedAt >= 95;
            if (track)
            {
                trackedAt = s.ReceivedAtMs;
                var c = WindowsDesktop.ReadCursor(0);
                log.Line($"Suivi : tosu {s.LiveMs / mods.Rate:F0} ms, horloge {source.ClockNow:F0} ms, " +
                         $"curseur ({c.X:F0}, {c.Y:F0}), frappes osu! {s.HitErrors.Count}");
            }
            lastErrors = s.HitErrors;
            if (s.HitErrors.Count < processed) processed = 0;
            if (!tuning) processed = s.HitErrors.Count;
            else if (processed < s.HitErrors.Count)
            {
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
            }
            if (track) _current = new LiveGame(snap.MapName, modsText, notes.Count, engine.Presses.Count, engine.MissCount,
                source.AdjustMs, s.HitErrors.Select(e => e / mods.Rate).ToArray());
        };
        source.ManualAdjust += step =>
        {
            Info($"Réglage : {source.AdjustMs:+0;-0;0} ms (plus = plus tôt)");
            log.Line($"Réglage manuel {step:+0;-0;0} ms -> {source.AdjustMs:+0.0;-0.0;0} ms");
        };

        using var device = ClickOutput.Create(settings, _keyOverride);
        IClickSink output = device;
        ForegroundGuardSink? guard = null;
        if (hwnd != IntPtr.Zero) output = guard = new ForegroundGuardSink(output, hwnd);

        // RIG 1 : aide au curseur. Sa force est relue en direct dans les réglages (modifiable pendant la partie).
        var assisted = new Rig1CursorSource(source, engine, _store, new WindowsMouseMover(),
            () => hwnd == IntPtr.Zero || WindowsDesktop.IsForeground(hwnd));

        int pauses = 0;
        try
        {
            while (true)
            {
                AlphaRunner.Run(engine, assisted, output);
                if (source.StopReason == TosuStop.Paused)
                {
                    pauses++;
                    SetPhase(AlphaPhase.Paused);
                    if (!source.WaitResume()) break;
                    int undone = engine.Rewind(source.FrozenAtMs);
                    if (undone > 0) log.Line($"Reprise à {source.FrozenAtMs:F0} ms : {undone} objet(s) à rejouer (joués par Alpha pendant l'arrêt).");
                    SetPhase(AlphaPhase.Playing);
                    continue;
                }
                if (source.StopReason == TosuStop.Disabled)
                {
                    log.Line("Coupé.");
                    if (!source.WaitEnabled()) break;
                    log.Line("Remis.");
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

        var outcome = source.StopReason switch
        {
            TosuStop.Restarted => "Map relancée.",
            TosuStop.Stopped => "Alpha fermé pendant la partie.",
            _ => "Partie finie.",
        };
        int early = lastErrors.Count(e => e / mods.Rate < -greatWindow), late = lastErrors.Count(e => e / mods.Rate > greatWindow);
        double? osuMean = lastErrors.Count > 0 ? lastErrors.Average() / mods.Rate : null;

        log.Line(outcome);
        log.Line($"Appuis : {engine.Presses.Count}, ratés : {engine.MissCount}, pauses/attentes : {pauses}, " +
                 $"clics bloqués : {guard?.Blocked ?? 0}");
        log.Line($"Frappes hors fenêtre du 300 : {early} trop tôt, {late} trop tard ; curseur retenu sur {assisted.HeldNotes} objet(s), " +
                 $"ramené vers la balle sur {assisted.AidedSliders} slider(s)");
        log.Line($"Écarts osu! reçus : {lastErrors.Count} ; " +
                 (residuals.Count > 0 ? $"erreur d'horloge moyenne {residuals.Average():+0.0;-0.0;0} ms ; " : "") +
                 $"correction finale {source.AdjustMs:+0.0;-0.0;0} ms (départ {settings.ClockOffsetMs:+0.0;-0.0;0})");
        log.Details(engine);

        double adjust = Math.Round(source.AdjustMs, 1);
        if (Math.Abs(adjust - settings.ClockOffsetMs) >= 0.5)
        {
            if (_store.Update(s => s with { ClockOffsetMs = adjust }) is string error)
                Info($"Correction de latence non enregistrée : {error}");
        }

        _current = null;
        GameFinished?.Invoke(new GameSummary(
            snap.MapName, modsText, notes.Count, engine.Presses.Count, engine.MissCount, outcome,
            lastErrors.Count, osuMean, source.AdjustMs, tuner.TotalMs, tuner.Samples, guard?.Blocked ?? 0, log.FilePath,
            lastErrors.Select(e => e / mods.Rate).ToArray()));
    }

    /// <summary>Le .osu de la partie : servi par tosu (vérifié par son MD5), sinon cherché dans la base de lazer.</summary>
    private Beatmap? LoadMap(TosuSnapshot snap, SessionLog log)
    {
        if (snap.Checksum.Length > 0 && _cache.TryGetValue(snap.Checksum, out var cached)) return cached;

        Beatmap? map = null;
        var bytes = _tosu.TryFetchBeatmapFile();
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
        else log.Line($"tosu ne sert pas le fichier .osu ({_tosu.LastError}).");

        if (map is null && snap.Checksum.Length > 0)
        {
            var dir = _dataDir ?? LazerBeatmapLocator.ResolveDataDir(LazerBeatmapLocator.DefaultDataDir);
            var path = LazerBeatmapLocator.FindOsuFileByMd5(dir, snap.Checksum);
            if (path is not null)
            {
                map = BeatmapParser.ParseFile(path);
                log.Line($"Fichier .osu : base de lazer, {path}");
            }
            else log.Line("Introuvable non plus dans la base de lazer.");
        }

        if (map is not null && snap.Checksum.Length > 0) _cache[snap.Checksum] = map;
        return map;
    }
}

/// <summary>Une seule instance d'Alpha à la fois (application ou console) : sinon deux programmes cliqueraient.</summary>
public static class AlphaInstance
{
    public const string MutexName = @"Local\Alpha.Instance";

    public const string ElevatedOsuWarning =
        "osu! tourne en ADMINISTRATEUR, pas Alpha. Windows empêche alors tosu de lire le jeu et bloque " +
        "les clics d'Alpha. Solution : propriétés d'osu! > Compatibilité > décocher « Exécuter ce programme " +
        "en tant qu'administrateur », puis relancer osu!.";
}

/// <summary>Lancer osu! lazer et savoir s'il tourne.</summary>
[SupportedOSPlatform("windows")]
public static class OsuGame
{
    public static bool IsRunning()
    {
        var procs = Process.GetProcessesByName("osu!");
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }

    /// <summary>osu! lazer : chemin réglé, sinon l'installation standard (%LocalAppData%\osulazer). Null si introuvable.</summary>
    public static string? Find(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osulazer");
        foreach (var candidate in new[] { Path.Combine(root, "osu!.exe"), Path.Combine(root, "current", "osu!.exe") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public const string HighPrecisionMouseWarning =
        "« Souris haute précision » est activée dans osu! : le curseur du jeu se décale de celui de Windows " +
        "(dès que la souris touche un bord d'écran) et Alpha vise à côté. Désactive-la : osu! > Réglages > " +
        "Entrée > Souris > décocher « Souris haute précision ».";

    /// <summary>
    /// Vrai si la souris d'osu! lazer est en mode relatif (« Souris haute précision », input.json) :
    /// son curseur n'est alors plus celui de Windows, que lit Alpha. Null si la config est illisible.
    /// </summary>
    public static bool? UsesHighPrecisionMouse(string? configDir = null)
    {
        var path = Path.Combine(configDir ?? LazerBeatmapLocator.DefaultDataDir, "input.json");
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("InputHandlers", out var handlers)
                || handlers.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
            foreach (var h in handlers.EnumerateArray())
            {
                if (h.ValueKind != System.Text.Json.JsonValueKind.Object
                    || !h.TryGetProperty("$type", out var type) || type.GetString()?.Contains("MouseHandler") != true) continue;
                bool enabled = !h.TryGetProperty("Enabled", out var en) || en.ValueKind != System.Text.Json.JsonValueKind.False;
                return enabled && h.TryGetProperty("UseRelativeMode", out var rel) && rel.ValueKind == System.Text.Json.JsonValueKind.True;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Lance osu! comme un double-clic (il reste ouvert quand Alpha se ferme).</summary>
    public static void Launch(string exePath) =>
        Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exePath)! })?.Dispose();
}
