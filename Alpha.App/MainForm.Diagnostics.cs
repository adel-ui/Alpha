using System.Globalization;
using System.Text;
using Alpha.Core;

namespace Alpha.App;

/// <summary>
/// Une vérification de l'onglet Rapport. State : ok, warn, bad, ou off (sans objet pour l'instant).
/// Fix : quoi faire quand ça ne va pas. Action : message que la page peut renvoyer pour réparer d'un clic.
/// </summary>
sealed record Check(string Group, string Title, string State, string Detail,
    string? Fix = null, string? Action = null, string? ActionLabel = null);

/// <summary>Onglet Rapport : vérifie que tout ce dont Alpha a besoin est là et dit quoi faire sinon.</summary>
sealed partial class MainForm
{
    private const int DiagnosticEveryMs = 4000;

    private IReadOnlyList<Check> _checks = Array.Empty<Check>();
    private DateTime _checkedAt;
    private long _nextDiagnostic;
    private string? _settingsLoadError;
    private string? _webViewVersion;
    private int _errorCount;
    private string? _lastError;

    /// <summary>Refait le diagnostic au prochain envoi d'état (bouton « Relancer » de la page).</summary>
    private void RequestDiagnostic()
    {
        _nextProcessCheck = 0;
        _nextDiagnostic = 0;
    }

    private void RecordError(string message)
    {
        _errorCount++;
        _lastError = message;
    }

    private object BuildReport()
    {
        if (_local.ElapsedMilliseconds >= _nextDiagnostic)
        {
            _nextDiagnostic = _local.ElapsedMilliseconds + DiagnosticEveryMs;
            _checks = RunDiagnostics();
            _checkedAt = DateTime.Now;
        }
        return new
        {
            checkedAt = _checkedAt.ToString("HH:mm:ss", French),
            ok = _checks.Count(c => c.State == "ok"),
            problems = _checks.Count(c => c.State is "warn" or "bad"),
            total = _checks.Count,
            items = _checks.Select(c => new
            {
                group = c.Group,
                title = c.Title,
                state = c.State,
                detail = c.Detail,
                fix = c.Fix,
                action = c.Action,
                actionLabel = c.ActionLabel,
            }),
        };
    }

    private List<Check> RunDiagnostics()
    {
        var settings = _store.Current;
        var checks = new List<Check>();

        // ------------------------------------------------ osu!
        const string game = "osu!";
        var osuExe = OsuGame.Find(settings.OsuPath);
        checks.Add(osuExe is not null
            ? new Check(game, "osu! lazer installé", "ok", osuExe)
            : string.IsNullOrWhiteSpace(settings.OsuPath)
                ? new Check(game, "osu! lazer installé", "warn", "Pas trouvé dans l'installation standard (%LocalAppData%\\osulazer).",
                    "Si osu! est installé ailleurs, indique son chemin dans alpha.json (OsuPath). Sinon, lance-le toi-même : Alpha le détectera.")
                : new Check(game, "osu! lazer installé", "bad", $"Le chemin réglé n'existe pas : {settings.OsuPath}",
                    "Corrige OsuPath dans alpha.json (chemin complet de osu!.exe), ou vide-le pour l'installation standard."));

        checks.Add(_osuRunning
            ? new Check(game, "osu! ouvert", "ok", "Le jeu tourne.")
            : new Check(game, "osu! ouvert", "off", "osu! n'est pas lancé.",
                "Ouvre osu! : Alpha jouera dès que tu lanceras une map.", osuExe is null ? null : "launchOsu", "Ouvrir osu!"));

        checks.Add(!_osuRunning
            ? new Check(game, "Droits d'osu!", "off", "Vérifié quand osu! sera ouvert.")
            : _osuElevated
                ? new Check(game, "Droits d'osu!", "bad", "osu! tourne en administrateur, pas Alpha : Windows bloque tosu et les clics.",
                    AlphaInstance.ElevatedOsuWarning)
                : new Check(game, "Droits d'osu!", "ok", "osu! et Alpha ont les mêmes droits."));

        if (_osuRunning)
        {
            var hwnd = WindowsDesktop.FindOsuWindow();
            checks.Add(hwnd != IntPtr.Zero && WindowsDesktop.GetClientArea(hwnd).HasValue
                ? new Check(game, "Fenêtre d'osu!", "ok", "Trouvée : les positions suivent sa taille et sa place.")
                : new Check(game, "Fenêtre d'osu!", "warn", "osu! tourne mais sa fenêtre n'est pas visible.",
                    "Attends la fin du chargement d'osu!, ou sors-le de la barre des tâches s'il est réduit."));
        }
        else checks.Add(new Check(game, "Fenêtre d'osu!", "off", "Vérifiée quand osu! sera ouvert."));

        var dataDir = SafeDataDir();
        checks.Add(dataDir is not null && File.Exists(Path.Combine(dataDir, "client.realm"))
            ? new Check(game, "Bibliothèque de maps", "ok", dataDir)
            : new Check(game, "Bibliothèque de maps", "warn", "Base de lazer (client.realm) introuvable.",
                "Alpha lira les maps uniquement par tosu. Si lazer garde ses données ailleurs, vérifie storage.ini dans %AppData%\\osu."));

        checks.Add(OsuGame.UsesHighPrecisionMouse() switch
        {
            true => new Check(game, "Souris d'osu!", "bad", "« Souris haute précision » activée : le curseur du jeu se décale de celui de Windows.",
                OsuGame.HighPrecisionMouseWarning),
            false => new Check(game, "Souris d'osu!", "ok", "Le curseur du jeu suit celui de Windows."),
            null => new Check(game, "Souris d'osu!", "off", "Réglages de la souris d'osu! (input.json) illisibles."),
        });

        // ------------------------------------------------ tosu
        const string tosu = "tosu";
        checks.Add(_tosuExe is not null
            ? new Check(tosu, "tosu trouvé", "ok", _tosuExe.StartsWith(_baseDir, StringComparison.OrdinalIgnoreCase) ? "Installé avec Alpha." : _tosuExe)
            : new Check(tosu, "tosu trouvé", "bad", "tosu.exe introuvable (ni réglé, ni à côté d'Alpha, ni dans Téléchargements).",
                "Télécharge tosu, puis indique où est tosu.exe.", "chooseTosu", "Choisir tosu.exe"));

        bool tosuUp = _launcher is not null || _tosuRunning;
        checks.Add(tosuUp
            ? new Check(tosu, "tosu en marche", "ok", _launcher is not null ? "Lancé par Alpha en arrière-plan." : "Lancé à part.")
            : new Check(tosu, "tosu en marche", _tosuExe is null ? "off" : "bad", "tosu ne tourne pas.",
                "Choisis tosu.exe pour le relancer, ou ferme et rouvre Alpha.", "chooseTosu", "Relancer tosu"));

        var snap = _tosu?.Latest;
        bool fresh = snap is not null && _local.Elapsed.TotalMilliseconds - snap.ReceivedAtMs < 2000;
        string address = settings.TosuAddress;
        checks.Add(fresh
            ? new Check(tosu, "Lecture du jeu", "ok", $"tosu envoie l'état d'osu! ({address}).")
            : !tosuUp ? new Check(tosu, "Lecture du jeu", "off", "En attente de tosu.")
            : !_osuRunning ? new Check(tosu, "Lecture du jeu", "off", "tosu attend qu'osu! soit ouvert.")
            : _osuElevated ? new Check(tosu, "Lecture du jeu", "bad", "Bloquée : osu! est en administrateur.", "Voir « Droits d'osu! » plus haut.")
            : (_tosu?.MessageCount ?? 0) == 0
                ? new Check(tosu, "Lecture du jeu", "warn", $"Aucune donnée reçue de {address}." + ErrorSuffix(_tosu?.LastError),
                    "Patiente quelques secondes après l'ouverture d'osu!. Si ça dure, vérifie que TosuAddress (alpha.json) est la même adresse que dans tosu.")
                : new Check(tosu, "Lecture du jeu", "warn", "tosu ne répond plus." + ErrorSuffix(_tosu?.LastError),
                    "Ferme et rouvre Alpha : tosu sera relancé."));

        // ------------------------------------------------ Alpha
        const string alpha = "Alpha";
        checks.Add(_settingsLoadError is not null
            ? new Check(alpha, "Réglages (alpha.json)", "warn", $"Illisible au démarrage : {_settingsLoadError}",
                "Réglages par défaut utilisés. Corrige ou supprime alpha.json : Alpha le recréera.")
            : CanWrite(_store.Path)
                ? new Check(alpha, "Réglages (alpha.json)", "ok", "Lus et enregistrés normalement.")
                : new Check(alpha, "Réglages (alpha.json)", "warn", "Le fichier ne peut pas être modifié : tes changements ne seront pas gardés.",
                    "Vérifie qu'alpha.json n'est pas en lecture seule, et qu'Alpha est installé dans un dossier à toi (%LocalAppData%\\Alpha)."));

        checks.Add(CanWriteDirectory(_logDir)
            ? new Check(alpha, "Dossier des logs", "ok", _logDir)
            : new Check(alpha, "Dossier des logs", "warn", "Impossible d'y écrire : les parties ne seront pas journalisées.",
                "Installe Alpha dans un dossier à toi (%LocalAppData%\\Alpha), pas dans Program Files."));

        bool workerAlive = _worker is { IsAlive: true };
        checks.Add(!workerAlive
            ? new Check(alpha, "Moteur de jeu", "bad", "La boucle de jeu est arrêtée.", "Ferme et rouvre Alpha.")
            : _errorCount == 0
                ? new Check(alpha, "Moteur de jeu", "ok", "Aucune erreur depuis le démarrage.")
                : new Check(alpha, "Moteur de jeu", "warn",
                    $"{_errorCount} erreur{(_errorCount > 1 ? "s" : "")} depuis le démarrage. Dernière : {_lastError}",
                    "Alpha a continué. Le détail complet est dans « erreurs.log ».", "openLogs", "Ouvrir les logs"));

        checks.Add(_player?.Switch.On != false
            ? new Check(alpha, "Alpha activé", "ok", "Alpha frappera à la prochaine partie.")
            : new Check(alpha, "Alpha activé", "warn", "Alpha est coupé : il ne frappera pas.",
                "Active-le avec le bouton du menu.", "toggle", "Activer Alpha"));

        checks.Add(new Check(alpha, "Affichage (WebView2)", "ok", _webViewVersion is null ? "Prêt." : $"Version {_webViewVersion}."));
        return checks;
    }

    /// <summary>Le rapport en texte, à coller dans un message quand on demande de l'aide.</summary>
    private string BuildReportText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Rapport Alpha {Application.ProductVersion.Split('+')[0]} — {DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm:ss", French)}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version} · .NET {Environment.Version} · WebView2 {_webViewVersion ?? "?"}");
        sb.AppendLine($"Dossier : {_baseDir}");
        sb.AppendLine($"État : {(_player?.Switch.On != false ? "activé" : "coupé")}, phase {_player?.Phase}");
        sb.AppendLine();

        string? group = null;
        foreach (var c in _checks)
        {
            if (c.Group != group)
            {
                group = c.Group;
                sb.AppendLine($"== {group}");
            }
            var mark = c.State switch { "ok" => "OK  ", "warn" => "ATTN", "bad" => "ERR ", _ => "--  " };
            sb.AppendLine($"[{mark}] {c.Title} : {c.Detail}");
            if (c.State is "warn" or "bad" && c.Fix is not null) sb.AppendLine($"       → {c.Fix}");
        }

        sb.AppendLine();
        sb.AppendLine("== Journal (dernières lignes)");
        foreach (var (time, text) in _log.TakeLast(25)) sb.AppendLine($"{time}  {text}");
        return sb.ToString();
    }

    private void CopyReport()
    {
        _checks = RunDiagnostics();
        _checkedAt = DateTime.Now;
        try
        {
            Clipboard.SetText(BuildReportText());
            Log("Rapport copié dans le presse-papiers.");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or ThreadStateException)
        {
            Log($"Impossible de copier le rapport : {e.Message}");
        }
    }

    private static string ErrorSuffix(string? error) => string.IsNullOrWhiteSpace(error) ? "" : $" ({error})";

    private static string? SafeDataDir()
    {
        try { return LazerBeatmapLocator.ResolveDataDir(LazerBeatmapLocator.DefaultDataDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool CanWrite(string path)
    {
        try
        {
            if (!File.Exists(path)) return CanWriteDirectory(Path.GetDirectoryName(path)!);
            using var _ = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool CanWriteDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".alpha-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
