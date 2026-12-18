using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Alpha.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Alpha.App;

/// <summary>
/// Fenêtre d'Alpha. Au lancement : ouvre osu! s'il ne tourne pas (réglable), lance tosu caché,
/// puis joue tout seul, partie après partie. L'affichage est une page HTML (ui/index.html, intégrée à l'exe)
/// montrée par WebView2 : la fenêtre lui envoie l'état 4 fois par seconde et reçoit ses actions.
/// Fermer la fenêtre arrête Alpha et tosu.
/// </summary>
sealed partial class MainForm : Form
{
    private static readonly Color Bg = Color.FromArgb(6, 5, 6); // même noir que le fond de la page (--bg)
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private const int LiveChartPoints = 60;
    private const int HistoryItems = GameHistory.MaxEntries;
    private const int LogLines = 80;

    private readonly string _baseDir = AppContext.BaseDirectory;
    private readonly string _logDir;
    private readonly SettingsStore _store;
    private readonly GameHistory _history;
    private readonly Stopwatch _local = Stopwatch.StartNew();
    private readonly CancellationTokenSource _cancel = new();
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 250 };
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly List<(string Time, string Text)> _log = new();
    private int _logVersion;

    private TosuClient? _tosu;
    private TosuLauncher? _launcher;
    private AutoPlayer? _player;
    private Thread? _worker;
    private GameSummary? _last;
    private string? _tosuExe;
    private bool _osuRunning;
    private bool _osuElevated;
    private bool _rawMouse;
    private long _nextConfigCheck;
    private bool _tosuRunning;
    private long _nextProcessCheck;
    private bool _pageReady;
    private bool _navigationLocked;

    public MainForm()
    {
        _logDir = Path.Combine(_baseDir, "Alpha logs");
        var settingsPath = Path.Combine(_baseDir, "alpha.json");
        AlphaSettings settings;
        try { settings = SettingsLoader.LoadOrCreate(settingsPath); }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException)
        {
            MessageBox.Show($"alpha.json illisible ({e.Message}). Réglages par défaut utilisés.", "Alpha",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            settings = new AlphaSettings();
            _settingsLoadError = e.Message;
        }
        _store = new SettingsStore(settings, settingsPath);
        _history = new GameHistory(Path.Combine(_baseDir, "history.json"));

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Alpha";
        Icon = LoadIcon();
        BackColor = Bg;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1240, 850);
        MinimumSize = new Size(900, 640);
        _web.DefaultBackgroundColor = Bg; // pas d'éclair blanc pendant le chargement
        Controls.Add(_web);
        ResumeLayout(false);

        _refresh.Tick += (_, _) => PushState();
    }

    // ---------------------------------------------------------------- démarrage / arrêt

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Sur un petit écran, la fenêtre tient dans l'écran (la page défile au besoin).
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width * 94 / 100), Math.Min(Height, area.Height * 94 / 100));
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UseDarkTitleBar();
        StartAlpha();
        _refresh.Start();
        await StartPageAsync();
    }

    private void StartAlpha()
    {
        var settings = _store.Current;
        Log("Alpha démarre.");

        _osuRunning = OsuGame.IsRunning();
        if (!_osuRunning && settings.LaunchOsu) LaunchOsu();

        _tosu = new TosuClient(settings.TosuAddress, _local);
        _tosu.Start();
        StartTosu();

        _player = new AutoPlayer(_tosu, _local, _store, _logDir);
        _player.Message += text => OnUi(() => Log(text));
        _player.GameFinished += summary => OnUi(() => OnGameFinished(summary));
        _player.Switch.Changed += on => OnUi(() => Log(on ? "Alpha activé." : "Alpha coupé."));

        _worker = new Thread(WorkerMain) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Alpha : jeu" };
        _worker.Start();
    }

    private void StartTosu()
    {
        _launcher?.Dispose();
        _launcher = TosuLauncher.EnsureRunning(_store.Current.TosuPath, _baseDir,
            Path.Combine(_logDir, "tosu.log"), text => Log(text));
        _tosuExe = TosuLauncher.Find(_store.Current.TosuPath, _baseDir);
        _nextProcessCheck = 0;
    }

    /// <summary>Fil de jeu : attend tosu, puis joue jusqu'à la fermeture. Une erreur n'arrête pas Alpha.</summary>
    private void WorkerMain()
    {
        var token = _cancel.Token;
        while (!token.IsCancellationRequested && _tosu!.MessageCount == 0) Thread.Sleep(100);

        while (!token.IsCancellationRequested)
        {
            try
            {
                _player!.Run(token);
            }
            catch (Exception e)
            {
                OnUi(() =>
                {
                    Log($"Erreur : {e.Message} (Alpha continue)");
                    RecordError(e.Message);
                });
                try { File.AppendAllText(Path.Combine(_logDir, "erreurs.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e}\n"); }
                catch (IOException) { }
                Thread.Sleep(1000);
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _refresh.Stop();
        _cancel.Cancel();
        _worker?.Join(3000);
        _launcher?.Dispose();
        _tosu?.Dispose();
        base.OnFormClosing(e);
    }

    // ---------------------------------------------------------------- page

    private async Task StartPageAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_baseDir, "WebView2"));
            await _web.EnsureCoreWebView2Async(env);
            _webViewVersion = env.BrowserVersionString;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var answer = MessageBox.Show(
                "Alpha a besoin de « Microsoft Edge WebView2 » pour s'afficher (il est déjà dans Windows 11).\n\n" +
                "Ouvrir la page de téléchargement ?", "Alpha", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes)
                Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true })?.Dispose();
            Close();
            return;
        }
        if (IsDisposed) return;

        var core = _web.CoreWebView2;
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("ALPHA_DEVTOOLS") == "1";
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;

        // La page est la seule chose affichée : pas de navigation ailleurs, pas de fenêtre en plus.
        core.NavigationStarting += (_, a) =>
        {
            if (_navigationLocked) a.Cancel = true;
            _navigationLocked = true;
        };
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.WebMessageReceived += OnPageMessage;
        core.ProcessFailed += (_, a) =>
        {
            if (a.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
            _pageReady = false;
            _navigationLocked = false;
            core.NavigateToString(LoadPage());
        };
        core.NavigateToString(LoadPage());
    }

    private const string FontsLink = "<link rel=\"stylesheet\" href=\"fonts.css\">";

    /// <summary>La page, avec ses polices intégrées (NavigateToString ne peut pas charger d'autre fichier).</summary>
    private static string LoadPage()
    {
        var page = ReadResource("index.html") ?? throw new InvalidOperationException("index.html manque dans l'exe.");
        var fonts = ReadResource("fonts.css");
        return fonts is null ? page : page.Replace(FontsLink, $"<style>{fonts}</style>");
    }

    private static string? ReadResource(string name)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void OnPageMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement message;
        try { message = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch (JsonException) { return; }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("type", out var type)) return;

        if (HandleWindowMessage(type.GetString())) return;
        switch (type.GetString())
        {
            case "ready":
                _pageReady = true;
                PushState();
                break;
            case "toggle":
                _player?.Switch.Toggle();
                break;
            case "launchOsu":
                LaunchOsu();
                break;
            case "chooseTosu":
                ChooseTosu();
                break;
            case "output":
                SetOutput(message);
                break;
            case "rig1":
                SetStrength(message, spin: false);
                break;
            case "spin":
                SetStrength(message, spin: true);
                break;
            case "resetLatency":
                ResetLatency();
                break;
            case "launchOsuSetting":
                if (message.TryGetProperty("value", out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    _store.Update(s => s with { LaunchOsu = value.GetBoolean() });
                break;
            case "openLogs":
                Directory.CreateDirectory(_logDir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_logDir}\"") { UseShellExecute = true })?.Dispose();
                break;
            case "recheck":
                RequestDiagnostic();
                break;
            case "copyReport":
                CopyReport();
                break;
        }
        PushState();
    }

    // ---------------------------------------------------------------- actions

    private void LaunchOsu()
    {
        var exe = OsuGame.Find(_store.Current.OsuPath);
        if (exe is null)
        {
            Log("osu! introuvable : lance-le toi-même (ou règle OsuPath dans alpha.json).");
            return;
        }
        try
        {
            OsuGame.Launch(exe);
            Log("osu! lancé.");
            _nextProcessCheck = 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Log($"Impossible de lancer osu! : {ex.Message}");
        }
    }

    private void ChooseTosu()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Où est tosu.exe ?",
            Filter = "tosu|tosu.exe|Programmes|*.exe",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _store.Update(s => s with { TosuPath = dialog.FileName });
        StartTosu();
        RequestDiagnostic();
    }

    /// <summary>Première touche choisie : gardée quand on passe à la souris, pour la retrouver au retour au clavier.</summary>
    private string? _key1;

    /// <summary>Message de la page : { mouse, key1, key2, alternate }. Touches : une lettre ou un chiffre.</summary>
    private void SetOutput(JsonElement m)
    {
        static string? Key(JsonElement m, string name) =>
            m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && v.GetString() is { Length: 1 } k && char.IsAsciiLetterOrDigit(k[0]) ? k.ToUpperInvariant() : null;
        static bool? Flag(JsonElement m, string name) =>
            m.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        var current = _store.Current;
        var key1 = Key(m, "key1") ?? CurrentKey1(current);
        var key2 = Key(m, "key2") ?? current.OutputKey2.ToUpperInvariant();
        bool mouse = Flag(m, "mouse") ?? current.OutputKey.Length == 0;
        bool alternate = Flag(m, "alternate") ?? current.Alternate;
        _key1 = key1;

        var next = current with { OutputKey = mouse ? "" : key1, OutputKey2 = key2, Alternate = alternate };
        if (next == current) return;
        if (_store.Update(_ => next) is string error)
        {
            Log($"Réglage non enregistré : {error}");
            return;
        }
        Log($"Sortie : {ClickOutput.Describe(next)} (à partir de la prochaine partie).");
    }

    /// <summary>
    /// Force de RIG 1 ou de l'aide aux spinners (0 à 100 %). Enregistrée tout de suite :
    /// la partie en cours la prend à l'échantillon suivant.
    /// </summary>
    private void SetStrength(JsonElement m, bool spin)
    {
        if (!m.TryGetProperty("strength", out var v) || v.ValueKind != JsonValueKind.Number) return;
        double value = Math.Round(Math.Clamp(v.GetDouble(), 0, 100));
        var current = _store.Current;
        if ((spin ? current.SpinStrength : current.Rig1Strength) == value) return;
        if (_store.Update(s => spin ? s with { SpinStrength = value } : s with { Rig1Strength = value }) is string error)
            Log($"{(spin ? "Aide spinner" : "RIG 1")} non enregistré : {error}");
    }

    private string CurrentKey1(AlphaSettings s) => s.OutputKey.Length == 1 ? s.OutputKey.ToUpperInvariant() : _key1 ?? "Z";

    private void ResetLatency()
    {
        if (_player?.Phase == AlphaPhase.Playing || _store.Current.ClockOffsetMs == 0) return;
        _store.Update(s => s with { ClockOffsetMs = 0 });
        Log("Latence remise à 0 : Alpha la réapprendra pendant les prochaines parties.");
    }

    private void OnGameFinished(GameSummary summary)
    {
        _last = summary;
        Log($"{summary.Outcome} {summary.Presses} appuis, {summary.Misses} ratés.");
        // Sans aucun appui (map relancée tout de suite, partie jouée à la main) : rien à garder.
        if (summary.Presses == 0) return;
        if (_history.Add(HistoryEntry.From(summary, DateTime.Now)) is string error)
            Log($"Historique non enregistré : {error}");
    }

    // ---------------------------------------------------------------- état envoyé à la page

    private void PushState()
    {
        if (!_pageReady || _player is null || _tosu is null || WindowState == FormWindowState.Minimized) return;
        try
        {
            _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(BuildState()));
        }
        catch (Exception e) when (e is InvalidOperationException or COMException)
        {
            // Page en train de recharger : le prochain tour enverra l'état.
        }
    }

    private object BuildState()
    {
        var settings = _store.Current;
        var player = _player!;
        var tosuClient = _tosu!;

        // Processus (vérifiés chaque seconde : les énumérer coûte quelques ms)
        if (_local.ElapsedMilliseconds >= _nextProcessCheck)
        {
            _nextProcessCheck = _local.ElapsedMilliseconds + 1000;
            _osuRunning = OsuGame.IsRunning();
            _osuElevated = _osuRunning && WindowsDesktop.IsOsuElevated() && !Environment.IsPrivilegedProcess;
            _tosuRunning = TosuLauncher.IsRunning();
        }
        if (_local.ElapsedMilliseconds >= _nextConfigCheck)
        {
            _nextConfigCheck = _local.ElapsedMilliseconds + 5000; // input.json d'osu! (réglage « Souris haute précision »)
            _rawMouse = OsuGame.UsesHighPrecisionMouse() == true;
        }

        bool on = player.Switch.On;
        var phase = player.Phase;
        var snap = tosuClient.Latest;
        bool fresh = snap is not null && _local.Elapsed.TotalMilliseconds - snap.ReceivedAtMs < 2000;
        bool tosuUp = _launcher is not null || _tosuRunning;

        var osu = !_osuRunning ? Status("off", "Fermé", "Pas encore lancé", canLaunch: true)
            : _osuElevated ? Status("bad", "Admin", "Lancé en administrateur")
            : Status("ok", "Ouvert", "Le jeu tourne");
        var tosu = fresh ? Status("ok", "Connecté", "Lit le jeu en direct")
            : tosuUp && tosuClient.MessageCount == 0 ? Status("warn", "Démarrage", "tosu se lance…")
            : tosuUp && !_osuRunning ? Status("off", "En attente", "Attend qu'osu! soit ouvert")
            : tosuUp ? Status("warn", "Muet", "Ne répond plus")
            : Status("bad", "Introuvable", "Choisis tosu.exe", canChoose: true);
        var alpha = !on ? Status("warn", "Coupé", "Active-le depuis le menu")
            : phase == AlphaPhase.Playing ? Status("ok", "Joue", "Frappe pour toi")
            : Status("ok", "Actif", "Prêt à jouer");

        var (phaseText, phaseState, statusText) = phase switch
        {
            AlphaPhase.WaitingForTosu => ("Démarrage", "warn", "Démarrage de tosu…"),
            AlphaPhase.Playing when on => ("En jeu", "ok", "Alpha joue : bouge la souris, il s'occupe des clics."),
            AlphaPhase.Playing => ("En jeu · coupé", "warn", "Alpha est coupé pour cette partie : réactive-le depuis le menu."),
            AlphaPhase.Paused => ("Pause", "warn", "Partie en pause."),
            AlphaPhase.Stopped => ("Arrêté", "off", "Alpha est arrêté."),
            _ when !on => ("Coupé", "warn", "Alpha est coupé : réactive-le avec le bouton du menu."),
            _ when !_osuRunning => ("En attente d'osu!", "off", "Ouvre osu! : Alpha jouera dès que tu lanceras une map."),
            _ => ("Prêt", "info", "Lance une map dans osu! : Alpha frappe dès que ton curseur est sur un cercle."),
        };

        return new
        {
            user = Environment.UserName,
            maximized = WindowState == FormWindowState.Maximized,
            version = Application.ProductVersion.Split('+')[0],
            phaseText,
            phaseState,
            playing = phase == AlphaPhase.Playing && on,
            statusText,
            warning = _osuElevated ? AlphaInstance.ElevatedOsuWarning : _rawMouse ? OsuGame.HighPrecisionMouseWarning : null,
            on,
            osu,
            tosu,
            alpha,
            game = BuildGame(player),
            latency = Math.Round(player.Current?.AdjustMs ?? settings.ClockOffsetMs, 1),
            canResetLatency = phase != AlphaPhase.Playing && settings.ClockOffsetMs != 0,
            output = new
            {
                mouse = settings.OutputKey.Length == 0,
                key1 = CurrentKey1(settings),
                key2 = settings.OutputKey2.ToUpperInvariant(),
                alternate = settings.Alternate,
                rig1 = settings.Rig1Strength,
                spin = settings.SpinStrength,
                text = ClickOutput.Describe(settings),
            },
            launchOsu = settings.LaunchOsu,
            tosuPath = _tosuExe is null ? "introuvable"
                : _tosuExe.StartsWith(_baseDir, StringComparison.OrdinalIgnoreCase) ? "installé avec Alpha"
                : _tosuExe,
            history = new
            {
                version = _history.Version,
                items = _history.Items.Where(h => h.Presses > 0).TakeLast(HistoryItems).Select(h => new
                {
                    map = h.Map,
                    mods = h.Mods,
                    rate = h.HitRate,
                    objects = h.Objects,
                    presses = h.Presses,
                    misses = h.Misses,
                    mean = h.MeanErrorMs is double m ? Math.Round(m, 1) : (double?)null,
                    ur = h.UnstableRate,
                    outcome = h.Outcome,
                    when = h.At.ToString("ddd d MMM, HH:mm", French),
                    day = h.At.ToString("d MMM", French),
                    time = h.At.ToString("HH:mm", French),
                }),
            },
            report = BuildReport(),
            log = new
            {
                version = _logVersion,
                lines = _log.Select(l => new { time = l.Time, text = l.Text }),
            },
        };
    }

    private object? BuildGame(AutoPlayer player)
    {
        if (player.Current is LiveGame g)
            return new
            {
                live = true,
                map = g.MapName,
                mods = g.Mods,
                objects = g.Objects,
                presses = g.Presses,
                misses = g.Misses,
                judged = (int?)g.Errors.Count,
                mean = g.Errors.Count > 0 ? Math.Round(g.Errors.Average(), 1) : (double?)null,
                ur = Stats.UnstableRate(g.Errors),
                errors = g.Errors.Skip(Math.Max(0, g.Errors.Count - LiveChartPoints)).Select(e => Math.Round(e, 1)),
                foot = $"Latence {g.AdjustMs.ToString("+0.0;-0.0;0", French)} ms · mods {g.Mods}",
            };

        if (_last is GameSummary s)
            return new
            {
                live = false,
                map = s.MapName,
                mods = s.Mods,
                objects = s.Objects,
                presses = s.Presses,
                misses = s.Misses,
                judged = (int?)s.OsuHits,
                mean = s.OsuMeanErrorMs is double m ? Math.Round(m, 1) : (double?)null,
                ur = Stats.UnstableRate(s.Errors),
                errors = s.Errors.Select(e => Math.Round(e, 1)),
                foot = s.Blocked > 0 ? $"{s.Outcome} {s.Blocked} clic(s) bloqué(s) : osu! n'était pas au premier plan." : s.Outcome,
            };

        // Au démarrage : la dernière partie de l'historique (sans la courbe, qui n'y est pas gardée).
        // (les parties sans aucun appui, gardées par les anciennes versions, sont ignorées)
        if (_history.Items.LastOrDefault(e => e.Presses > 0) is { } h)
        {
            return new
            {
                live = false,
                map = h.Map,
                mods = h.Mods,
                objects = h.Objects,
                presses = h.Presses,
                misses = h.Misses,
                judged = (int?)null,
                mean = h.MeanErrorMs is double m ? Math.Round(m, 1) : (double?)null,
                ur = h.UnstableRate,
                errors = Enumerable.Empty<double>(),
                foot = $"{h.Outcome} ({h.At.ToString("ddd d MMM, HH:mm", French)})",
            };
        }
        return null;
    }

    private static object Status(string state, string label, string text, bool canLaunch = false, bool canChoose = false) =>
        new { state, label, text, canLaunch, canChoose };

    private void Log(string text)
    {
        _log.Add((DateTime.Now.ToString("HH:mm:ss", French), text));
        if (_log.Count > LogLines) _log.RemoveRange(0, _log.Count - LogLines);
        _logVersion++;
    }

    private void OnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch (InvalidOperationException) { }
    }

    // ---------------------------------------------------------------- fenêtre

    private static Icon? LoadIcon()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("alpha.ico");
        return stream is null ? null : new Icon(stream);
    }

    /// <summary>
    /// Barre de titre de la couleur du fond, sans bordure de couleur autour de la fenêtre
    /// (Windows 11 ; mode sombre seul sur Windows 10).
    /// </summary>
    private void UseDarkTitleBar()
    {
        SetWindowAttribute(DwmUseImmersiveDarkMode, 1);
        SetWindowAttribute(DwmCaptionColor, ColorRef(Bg));
        SetWindowAttribute(DwmBorderColor, ColorRef(Color.FromArgb(44, 37, 43))); // liseré discret, comme les cartes
        SetWindowAttribute(DwmTextColor, ColorRef(Color.FromArgb(252, 248, 251)));
    }

    private const int DwmUseImmersiveDarkMode = 20, DwmBorderColor = 34, DwmCaptionColor = 35, DwmTextColor = 36;

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private void SetWindowAttribute(int attribute, int value)
    {
        try { DwmSetWindowAttribute(Handle, attribute, ref value, sizeof(int)); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
