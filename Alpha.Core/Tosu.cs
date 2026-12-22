using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alpha.Core;

/// <summary>
/// Ce qu'Alpha retient d'un message tosu (websocket v2). LiveMs : temps de la map lu dans le jeu
/// (ms de la musique, avant division par la vitesse des mods). ReceivedAtMs : horloge locale à la réception.
/// </summary>
public sealed record TosuSnapshot(
    int State,
    bool Paused,
    double LiveMs,
    string Checksum,
    string MapName,
    IReadOnlyList<string> Mods,
    double Rate,
    IReadOnlyList<double> HitErrors,
    double ReceivedAtMs)
{
    /// <summary>GameState de tosu : 2 = en partie.</summary>
    public const int PlayState = 2;

    /// <summary>Mods de lazer qui déplacent les objets, changent leur taille ou la vitesse en cours de partie.</summary>
    public static readonly IReadOnlySet<string> UnsupportedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "MR", "DA", "RD", "TR", "WG", "MG", "RP", "AS", "WU", "WD", "BR", "DP", "GR", "DF" };

    public bool IsPlaying => State == PlayState && !double.IsNaN(LiveMs);

    /// <summary>
    /// Vrai pendant le chargement d'une map : tosu annonce déjà « en partie », mais le temps est encore celui de
    /// l'extrait joué dans le menu (au milieu de la map), avant de repartir au début. Une partie rejointe en route
    /// (Alpha ouvert après coup) a, elle, déjà des frappes. firstObjectMs : premier objet, en ms réelles.
    /// </summary>
    public bool IsLoading(double firstObjectMs, double lateMs) =>
        IsPlaying && HitErrors.Count == 0 && LiveMs / Rate > firstObjectMs + lateMs;

    public GameMods ToGameMods() => new(
        HardRock: Mods.Contains("HR", StringComparer.OrdinalIgnoreCase),
        Easy: Mods.Contains("EZ", StringComparer.OrdinalIgnoreCase),
        Rate: Rate);

    public IEnumerable<string> Unsupported => Mods.Where(m => UnsupportedMods.Contains(m));

    public static TosuSnapshot Parse(string json, double receivedAtMs)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var mods = new List<string>();
        if (Find(root, "play", "mods", "array") is { ValueKind: JsonValueKind.Array } arr)
        {
            foreach (var m in arr.EnumerateArray())
                if (Find(m, "acronym") is { ValueKind: JsonValueKind.String } a && a.GetString() is { Length: > 0 } s)
                    mods.Add(s.ToUpperInvariant());
        }
        else
        {
            var name = Str(root, "play", "mods", "name").Replace(",", "").Replace(" ", "");
            for (int i = 0; i + 1 < name.Length; i += 2) mods.Add(name.Substring(i, 2).ToUpperInvariant());
        }

        double rate = Num(root, "play", "mods", "rate") is double r && r > 0 ? r
            : mods.Any(m => m is "DT" or "NC") ? 1.5
            : mods.Any(m => m is "HT" or "DC") ? 0.75
            : 1;

        var errors = new List<double>();
        if (Find(root, "play", "hitErrorArray") is { ValueKind: JsonValueKind.Array } errs)
            foreach (var e in errs.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Number) errors.Add(e.GetDouble());

        var artist = Str(root, "beatmap", "artist");
        var title = Str(root, "beatmap", "title");
        var version = Str(root, "beatmap", "version");

        return new TosuSnapshot(
            State: Num(root, "state", "number") is double st ? (int)st : -1,
            Paused: Find(root, "game", "paused") is { ValueKind: JsonValueKind.True },
            LiveMs: Num(root, "beatmap", "time", "live") ?? double.NaN,
            Checksum: Str(root, "beatmap", "checksum").ToLowerInvariant(),
            MapName: title.Length == 0 ? "(map inconnue)" : $"{artist} - {title} [{version}]",
            Mods: mods,
            Rate: rate,
            HitErrors: errors,
            ReceivedAtMs: receivedAtMs);
    }

    private static JsonElement? Find(JsonElement e, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var next)) return null;
            e = next;
        }
        return e;
    }

    private static double? Num(JsonElement root, params string[] keys) =>
        Find(root, keys) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;

    private static string Str(JsonElement root, params string[] keys) =>
        Find(root, keys) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";
}

/// <summary>
/// Horloge de la partie déduite des messages tosu : temps moteur (ms réelles, comme les notes après
/// GameMods.Apply) = horloge locale + décalage.
/// Un message arrive toujours un peu après sa lecture dans le jeu : il donne un temps trop ancien,
/// jamais trop récent. Le décalage retenu est donc le plus grand observé (le message le plus frais),
/// avec une légère fuite vers le bas pour suivre une dérive entre l'horloge audio et celle du PC.
/// </summary>
public sealed class TosuClock
{
    /// <summary>Fuite du décalage, en ms par ms (200 ppm).</summary>
    public double LeakPerMs { get; init; } = 0.0002;

    /// <summary>Recul au-delà duquel on considère que la map a été relancée.</summary>
    public double RestartJumpMs { get; init; } = 500;

    /// <summary>Temps de la map immobile plus longtemps que ça : pause (ou chargement).</summary>
    public double StallMs { get; init; } = 60;

    /// <summary>
    /// Un message en avance de plus que ça sur le décalage retenu est suspect (valeur fausse de tosu, par
    /// exemple juste après l'import d'une map) : il n'est retenu que si ConfirmMessages messages de suite le confirment.
    /// </summary>
    public double SpikeMs { get; init; } = 40;
    public int ConfirmMessages { get; init; } = 3;

    /// <summary>
    /// Si tous les messages de cette durée sont en retard de plus de SpikeMs, le décalage retenu est faux
    /// (pris sur un message aberrant) : on repart du plus frais de ces messages.
    /// </summary>
    public double CheckWindowMs { get; init; } = 1000;

    private double? _offset;
    private double _lastLive = double.NaN;
    private double _lastChangeAt;
    private double _lastUpdateAt;
    private bool _resync;
    private bool _frozen; // le temps n'a pas bougé entre deux messages, avant le vrai départ
    private int _aheadCount;
    private double _aheadMin;
    private readonly Queue<(double At, double Candidate)> _recent = new();

    public bool Ready => _offset is not null;

    /// <summary>
    /// Vrai dès que le temps de la map a bougé une fois. Avant, osu! est figé sur le départ (1 à 2 s) :
    /// faire tourner l'horloge ferait jouer dans le vide les notes du tout début de la map.
    /// </summary>
    public bool Moved { get; private set; }
    public bool Stalled { get; private set; }

    /// <summary>Intègre un message. Retourne vrai si la map a été relancée (temps reparti en arrière).</summary>
    public bool Update(double liveMs, double rate, double receivedAtMs)
    {
        bool restarted = !double.IsNaN(_lastLive) && liveMs < _lastLive - RestartJumpMs;
        if (!Moved && !double.IsNaN(_lastLive))
        {
            if (liveMs == _lastLive) _frozen = true;
            else
            {
                Moved = true;
                if (_frozen || _lastLive < 0) _resync = true; // le décalage pris sur le temps figé ne vaut rien
            }
        }
        if (double.IsNaN(_lastLive) || liveMs != _lastLive) _lastChangeAt = receivedAtMs;
        _lastLive = liveMs;

        Stalled = receivedAtMs - _lastChangeAt > StallMs;
        if (Stalled)
        {
            _resync = true; // à la reprise, repartir du premier message qui bouge
            return restarted;
        }

        double candidate = liveMs / rate - receivedAtMs;
        if (_offset is not double off || _resync || restarted)
        {
            Reset(candidate);
        }
        else
        {
            off -= LeakPerMs * Math.Max(0, receivedAtMs - _lastUpdateAt);
            if (candidate > off + SpikeMs)
            {
                // Saut en avant : retenu seulement s'il se confirme.
                _aheadMin = _aheadCount == 0 ? candidate : Math.Min(_aheadMin, candidate);
                if (++_aheadCount >= ConfirmMessages)
                {
                    off = _aheadMin;
                    _aheadCount = 0;
                    _recent.Clear();
                }
            }
            else
            {
                _aheadCount = 0;
                off = Math.Max(candidate, off);
            }

            _recent.Enqueue((receivedAtMs, candidate));
            while (_recent.Count > 0 && receivedAtMs - _recent.Peek().At > CheckWindowMs) _recent.Dequeue();
            if (_recent.Count >= 5 && receivedAtMs - _recent.Peek().At >= CheckWindowMs * 0.8
                && _recent.All(r => r.Candidate < off - SpikeMs))
            {
                // Le décalage retenu est en avance sur tous les messages récents : il venait d'une valeur aberrante.
                off = _recent.Max(r => r.Candidate);
                _recent.Clear();
            }
            _offset = off;
        }
        _lastUpdateAt = receivedAtMs;
        return restarted;
    }

    private void Reset(double candidate)
    {
        _offset = candidate;
        _resync = false;
        _aheadCount = 0;
        _recent.Clear();
    }

    /// <summary>Le prochain message qui bouge redéfinit le décalage (après un silence de tosu).</summary>
    public void ForceResync() => _resync = true;

    public double Now(double localMs) => localMs + (_offset ?? 0);
}

/// <summary>
/// Corrige la latence d'après les écarts mesurés par osu! (hitErrorArray de tosu, + = en retard).
/// residual = écart mesuré par le jeu - écart que le moteur croyait avoir : c'est l'erreur de l'horloge.
/// Chaque frappe rapproche un peu la correction (gain), par petits pas bornés.
/// </summary>
public sealed class LatencyTuner(double gain = 0.2, double maxStepMs = 3, double maxTotalMs = 40, double outlierMs = 40)
{
    /// <summary>Correction cumulée par ce réglage (ms, plus = cliquer plus tôt).</summary>
    public double TotalMs { get; private set; }
    public int Samples { get; private set; }

    /// <summary>Retourne le pas appliqué (0 si l'écart est aberrant).</summary>
    public double Add(double residualMs)
    {
        if (double.IsNaN(residualMs) || Math.Abs(residualMs) > outlierMs) return 0;
        double step = Math.Clamp(gain * residualMs, -maxStepMs, maxStepMs);
        double next = Math.Clamp(TotalMs + step, -maxTotalMs, maxTotalMs);
        step = next - TotalMs;
        TotalMs = next;
        Samples++;
        return step;
    }
}

/// <summary>
/// Connexion à tosu (ws://adresse/websocket/v2) en tâche de fond, reconnexion automatique.
/// Latest : dernier message reçu. Le fichier .osu de la partie en cours vient de /files/beatmap/file.
/// </summary>
public sealed class TosuClient : IDisposable
{
    private readonly Uri _ws;
    private readonly Uri _http;
    private readonly Stopwatch _clock;
    private readonly CancellationTokenSource _cts = new();
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(3) };
    private volatile TosuSnapshot? _latest;
    private long _messages;
    private Task? _loop;

    public TosuClient(string address, Stopwatch clock)
    {
        _ws = new Uri($"ws://{address}/websocket/v2");
        _http = new Uri($"http://{address}/");
        _clock = clock;
    }

    public TosuSnapshot? Latest => _latest;
    public long MessageCount => Interlocked.Read(ref _messages);
    public string? LastError { get; private set; }

    public void Start() => _loop ??= Task.Run(() => LoopAsync(_cts.Token));

    /// <summary>Attend un premier message. Faux si tosu ne répond pas dans le délai.</summary>
    public bool WaitForData(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (MessageCount > 0) return true;
            Thread.Sleep(20);
        }
        return MessageCount > 0;
    }

    private double _retryAt; // après un échec de Refresh, on n'insiste pas tout de suite

    /// <summary>
    /// Demande l'état tout de suite (/json/v2). tosu n'envoie ses messages que toutes les 100 ms, mais lit le temps
    /// du jeu bien plus souvent : utile pour saisir l'instant exact d'un départ ou d'une reprise.
    /// Bloque ~1 ms ; faux si tosu ne répond pas (le websocket continue alors seul).
    /// </summary>
    public bool Refresh()
    {
        if (_clock.Elapsed.TotalMilliseconds < _retryAt) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(250);
            var json = _httpClient.GetStringAsync(new Uri(_http, "json/v2"), timeout.Token).GetAwaiter().GetResult();
            _latest = TosuSnapshot.Parse(json, _clock.Elapsed.TotalMilliseconds);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            _retryAt = _clock.Elapsed.TotalMilliseconds + 1000;
            return false;
        }
    }

    /// <summary>Contenu du .osu en cours selon tosu (null si tosu ne le sert pas).</summary>
    public byte[]? TryFetchBeatmapFile()
    {
        try
        {
            return _httpClient.GetByteArrayAsync(new Uri(_http, "files/beatmap/file")).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = e.Message;
            return null;
        }
    }

    public static string Md5(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    public static Beatmap ParseBeatmap(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return BeatmapParser.Parse(lines);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(_ws, ct);
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    message.SetLength(0);
                    double receivedAt = double.NaN;
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(buffer, ct);
                        if (double.IsNaN(receivedAt)) receivedAt = _clock.Elapsed.TotalMilliseconds;
                        message.Write(buffer, 0, r.Count);
                    } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);

                    if (r.MessageType == WebSocketMessageType.Close) break;
                    if (r.MessageType != WebSocketMessageType.Text) continue;

                    try
                    {
                        var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                        _latest = TosuSnapshot.Parse(json, receivedAt);
                        Interlocked.Increment(ref _messages);
                    }
                    catch (JsonException e) { LastError = "message tosu illisible : " + e.Message; }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException)
            {
                LastError = e.Message;
            }

            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(1000); } catch (AggregateException) { }
        _cts.Dispose();
        _httpClient.Dispose();
    }
}
