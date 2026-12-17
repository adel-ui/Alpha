using Alpha.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Aide complète : Alpha.Cli.exe --help (voir CliOptions.Usage).
int code;
try
{
    code = Run(args);
}
catch (Exception ex) when (ex is ArgumentException or FormatException or FileNotFoundException
                               or InvalidDataException or InvalidOperationException)
{
    Console.Error.WriteLine($"Erreur : {ex.Message}");
    if (ex is ArgumentException) Console.Error.WriteLine(CliOptions.Usage);
    code = 1;
}

// Lancé par double-clic : garder la fenêtre ouverte pour lire le résultat.
if (args.Length == 0 && !Console.IsInputRedirected)
{
    Console.WriteLine();
    Console.WriteLine("Appuyez sur Entrée pour fermer.");
    Console.ReadLine();
}
return code;

static int Run(string[] args)
{
    var o = CliOptions.Parse(args);
    if (o.Help)
    {
        Console.WriteLine(CliOptions.Usage);
        return 0;
    }

    var settingsPath = Path.Combine(AppContext.BaseDirectory, "alpha.json");
    var settings = LoadSettings(settingsPath);

    if (!o.Offline)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Le mode live ne marche que sous Windows.");
        return LiveSession.Run(o, settings, settingsPath);
    }

    var loaded = LazerSession.LoadLastPlayed(o.DataDir, o.Mods);
    Report.PrintMap(loaded);

    var notes = new PlayfieldMapper(1920, 1080, settings.PlayfieldShiftOsuPx).ToCircles(loaded.Map);
    var samples = o.Replay is not null
        ? ReplayCursorSource.ParseLines(File.ReadLines(o.Replay))
        : PerfectCursor(notes);

    var engine = AlphaRunner.Run(notes, new ReplayCursorSource(samples), new RecordingClickSink(), settings);
    Console.WriteLine(o.Replay is null ? "Simulation (curseur parfait, 1920×1080)." : $"Rejeu : {o.Replay}");
    Report.PrintResult(engine);
    return 0;
}

/// <summary>alpha.json à côté de l'exe ; créé avec les valeurs par défaut s'il manque.</summary>
static AlphaSettings LoadSettings(string path)
{
    if (File.Exists(path)) return SettingsLoader.Load(path);

    var defaults = new AlphaSettings();
    try { SettingsLoader.Save(defaults, path); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* dossier en lecture seule */ }
    return defaults;
}

/// <summary>Curseur qui saute sur chaque objet à son instant exact, échantillonné chaque ms.</summary>
static IEnumerable<CursorSample> PerfectCursor(IReadOnlyList<HitCircle> notes)
{
    if (notes.Count == 0) yield break;
    double end = notes.Max(n => Math.Max(n.TimeMs, n.EndTimeMs)) + 500;
    int i = 0;
    for (double t = Math.Min(0, notes[0].TimeMs); t <= end; t++)
    {
        while (i + 1 < notes.Count && notes[i + 1].TimeMs <= t) i++;
        yield return new CursorSample(t, notes[i].X, notes[i].Y);
    }
}
