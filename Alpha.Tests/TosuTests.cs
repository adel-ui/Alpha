using System.Text;
using Alpha.Core;

namespace Alpha.Tests;

public class TosuTests
{
    [Fact]
    public void Horloge_arretee_tant_que_le_temps_n_a_pas_bouge()
    {
        var clock = new TosuClock();
        for (int i = 0; i < 20; i++) clock.Update(-10, 1, 1000 + 100 * i);
        Assert.False(clock.Moved);

        clock.Update(21, 1, 3000);
        Assert.True(clock.Moved);
        Assert.Equal(31, clock.Now(3010), 3);
    }

    [Theory]
    [InlineData(2, 58153, 0, 1.0, true)]    // chargement : temps de l'extrait du menu, aucune frappe
    [InlineData(2, 29, 0, 1.0, false)]      // vrai début de partie
    [InlineData(2, 5430, 0, 1.0, false)]    // premier objet encore jouable
    [InlineData(2, 22340, 54, 1.0, false)]  // Alpha ouvert en cours de partie
    [InlineData(5, 58153, 0, 1.0, false)]   // menu
    [InlineData(2, 8000, 0, 1.5, false)]    // DT : 8000 ms de musique = 5333 ms réelles, avant le premier objet
    public void Chargement_reconnu(int state, double live, int hits, double rate, bool expected)
    {
        var snap = new TosuSnapshot(state, false, live, "", "", [], rate, new double[hits], 0);
        Assert.Equal(expected, snap.IsLoading(5392, 50));
    }

    private const string PlayingJson = """
        {
          "state": { "number": 2, "name": "play" },
          "game": { "focused": true, "paused": false },
          "beatmap": {
            "time": { "live": 12345.5, "firstObject": 1000, "lastObject": 90000, "mp3Length": 95000 },
            "checksum": "ABCDEF0123",
            "artist": "Icon For Hire", "title": "Make a Move", "version": "Normal"
          },
          "play": {
            "mods": { "checksum": "", "number": 80, "name": "HRDT",
                      "array": [ { "acronym": "HR" }, { "acronym": "DT", "settings": { "speed_change": 1.3 } } ],
                      "rate": 1.3 },
            "hitErrorArray": [ 4.5, -2, 10 ]
          }
        }
        """;

    [Fact]
    public void Parses_the_fields_alpha_needs()
    {
        var s = TosuSnapshot.Parse(PlayingJson, 777);

        Assert.True(s.IsPlaying);
        Assert.False(s.Paused);
        Assert.Equal(12345.5, s.LiveMs);
        Assert.Equal("abcdef0123", s.Checksum);
        Assert.Equal("Icon For Hire - Make a Move [Normal]", s.MapName);
        Assert.Equal(new[] { "HR", "DT" }, s.Mods);
        Assert.Equal(1.3, s.Rate);
        Assert.Equal(new[] { 4.5, -2, 10 }, s.HitErrors);
        Assert.Equal(777, s.ReceivedAtMs);

        var mods = s.ToGameMods();
        Assert.True(mods.HardRock);
        Assert.False(mods.Easy);
        Assert.Equal(1.3, mods.Rate);
        Assert.Empty(s.Unsupported);
    }

    [Fact]
    public void Missing_fields_fall_back_to_safe_values()
    {
        var s = TosuSnapshot.Parse("""{ "state": { "number": 5 }, "play": { "mods": { "name": "DTMR" } } }""", 0);

        Assert.False(s.IsPlaying);
        Assert.True(double.IsNaN(s.LiveMs));
        Assert.Equal("", s.Checksum);
        Assert.Equal(1.5, s.Rate); // déduit de DT faute de "rate"
        Assert.Equal(new[] { "MR" }, s.Unsupported);
        Assert.Empty(s.HitErrors);
    }

    [Fact]
    public void Clock_keeps_the_freshest_message_and_ignores_late_ones()
    {
        var clock = new TosuClock { LeakPerMs = 0 };
        clock.Update(liveMs: 1000, rate: 1, receivedAtMs: 0);     // décalage 1000
        clock.Update(liveMs: 1080, rate: 1, receivedAtMs: 100);   // arrivé 20 ms en retard : ignoré
        Assert.Equal(1200, clock.Now(200), 6);

        clock.Update(liveMs: 1205, rate: 1, receivedAtMs: 200);   // plus frais : retenu
        Assert.Equal(1305, clock.Now(300), 6);
    }

    [Fact]
    public void Clock_follows_mod_rate()
    {
        var clock = new TosuClock();
        clock.Update(liveMs: 3000, rate: 1.5, receivedAtMs: 0);
        Assert.Equal(2000 + 100, clock.Now(100), 6); // temps moteur = ms réelles (notes divisées par la vitesse)
    }

    [Fact]
    public void Clock_detects_pause_then_resyncs_on_resume()
    {
        var clock = new TosuClock { LeakPerMs = 0 };
        clock.Update(5000, 1, 0);
        clock.Update(5100, 1, 100);
        Assert.False(clock.Stalled);

        clock.Update(5150, 1, 150);   // pause à 5150
        clock.Update(5150, 1, 250);
        Assert.True(clock.Stalled);
        clock.Update(5150, 1, 3000);
        Assert.True(clock.Stalled);

        clock.Update(5160, 1, 3010);  // reprise : le temps de la map repart de 5150
        Assert.False(clock.Stalled);
        Assert.Equal(5170, clock.Now(3020), 6);
    }

    [Fact]
    public void Clock_reports_a_restart()
    {
        var clock = new TosuClock();
        clock.Update(40000, 1, 0);
        Assert.False(clock.Update(40100, 1, 100));
        Assert.True(clock.Update(-1500, 1, 200));
        Assert.Equal(-1500 + 100, clock.Now(300), 6);
    }

    [Fact]
    public void Clock_leaks_down_to_follow_a_slower_audio_clock()
    {
        var clock = new TosuClock { LeakPerMs = 0.001 };
        clock.Update(0, 1, 0);
        clock.Update(990, 1, 1000);        // l'audio a pris 10 ms de retard sur le PC
        Assert.Equal(-1, clock.Now(0), 6); // 0 - 1 ms de fuite ; le message (-10) reste plus bas
    }

    [Fact]
    public void Clock_ignores_a_single_message_far_ahead()
    {
        var clock = new TosuClock { LeakPerMs = 0 };
        clock.Update(1000, 1, 0);
        clock.Update(1400, 1, 10);   // tosu se trompe une fois : 390 ms d'avance
        clock.Update(1020, 1, 20);
        Assert.Equal(1000 + 30, clock.Now(30), 6);
    }

    [Fact]
    public void Clock_accepts_a_forward_jump_confirmed_by_several_messages()
    {
        var clock = new TosuClock { LeakPerMs = 0 };
        clock.Update(1000, 1, 0);
        clock.Update(1310, 1, 10);   // le jeu a vraiment sauté de 300 ms
        clock.Update(1320, 1, 20);
        clock.Update(1330, 1, 30);
        Assert.Equal(1300 + 40, clock.Now(40), 6);
    }

    [Fact]
    public void Clock_recovers_when_it_started_from_a_bad_message()
    {
        var clock = new TosuClock { LeakPerMs = 0 };
        clock.Update(1300, 1, 0);    // premier message aberrant : 300 ms d'avance
        for (int t = 10; t <= 1200; t += 10) clock.Update(1000 + t, 1, t);
        Assert.Equal(1000 + 1300, clock.Now(1300), 6);
    }

    [Fact]
    public void Clock_resyncs_after_a_forced_resync()
    {
        var clock = new TosuClock { LeakPerMs = 0 };
        clock.Update(1000, 1, 0);
        clock.ForceResync();
        clock.Update(900, 1, 500); // plus bas que le décalage retenu, mais imposé par le resync
        Assert.Equal(400 + 600, clock.Now(600), 6);
    }

    [Fact]
    public void Tuner_moves_towards_the_measured_error_in_bounded_steps()
    {
        var tuner = new LatencyTuner(gain: 0.5, maxStepMs: 3, maxTotalMs: 5, outlierMs: 40);

        Assert.Equal(2, tuner.Add(4), 6);      // en retard de 4 ms : 2 ms plus tôt
        Assert.Equal(3, tuner.Add(30), 6);     // pas borné à 3
        Assert.Equal(0, tuner.Add(100), 6);    // aberrant : ignoré
        Assert.Equal(0, tuner.Add(10), 6);     // total déjà à la borne (5)
        Assert.Equal(5, tuner.TotalMs, 6);
        Assert.Equal(-3, tuner.Add(-20), 6);
        Assert.Equal(4, tuner.Samples);
    }

    [Fact]
    public void Beatmap_file_from_tosu_is_parsed_even_with_a_bom()
    {
        var text = """
            osu file format v14

            [Metadata]
            Title:T
            Artist:A
            Version:V

            [Difficulty]
            CircleSize:4
            SliderMultiplier:1.4

            [TimingPoints]
            0,500,4,2,0,100,1,0

            [HitObjects]
            256,192,1000,1,0,0:0:0:0:
            100,100,1500,1,0,0:0:0:0:
            """;
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();

        var map = TosuClient.ParseBeatmap(bytes);
        Assert.Equal(2, map.HitObjects.Count);
        Assert.Equal("A - T [V]", map.DisplayName);
        Assert.Equal(32, TosuClient.Md5(bytes).Length);
    }

    [Fact]
    public async Task Client_reads_messages_and_beatmap_file_from_a_local_tosu()
    {
        int port = FreePort();
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var osuBytes = Encoding.UTF8.GetBytes("osu file format v14\n[HitObjects]\n256,192,1000,1,0,0:0:0:0:\n");

        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); } catch { return; }
                if (ctx.Request.IsWebSocketRequest)
                {
                    var wsCtx = await ctx.AcceptWebSocketAsync(null);
                    var payload = Encoding.UTF8.GetBytes(PlayingJson);
                    await wsCtx.WebSocket.SendAsync(payload, System.Net.WebSockets.WebSocketMessageType.Text, true, default);
                }
                else
                {
                    ctx.Response.OutputStream.Write(osuBytes);
                    ctx.Response.Close();
                }
            }
        });

        var local = System.Diagnostics.Stopwatch.StartNew();
        using (var client = new TosuClient($"localhost:{port}", local))
        {
            client.Start();
            Assert.True(client.WaitForData(TimeSpan.FromSeconds(5)), client.LastError);
            Assert.Equal(12345.5, client.Latest!.LiveMs);
            Assert.Equal(osuBytes, client.TryFetchBeatmapFile());
        }
        listener.Stop();
        await Task.WhenAny(server, Task.Delay(2000));
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public void Tosu_env_gets_alpha_settings_and_keeps_the_rest()
    {
        var before = "DEBUG_LOG=false\r\nOPEN_DASHBOARD_ON_STARTUP=true\r\nSERVER_PORT=24050\r\n";
        var after = TosuConfig.Apply(before).Replace("\r\n", "\n");

        Assert.Equal("DEBUG_LOG=false\nOPEN_DASHBOARD_ON_STARTUP=false\nSERVER_PORT=24050\nPOLL_RATE=100\n", after);
        Assert.Equal("OPEN_DASHBOARD_ON_STARTUP=false\nPOLL_RATE=100\n", TosuConfig.Apply(null).Replace("\r\n", "\n"));
    }

    /// <summary>Test réel, seulement si ALPHA_TOSU_EXE donne le chemin de tosu.exe (et qu'il ne tourne pas déjà).</summary>
    [Fact]
    public void Launcher_starts_real_tosu_hidden_and_stops_it()
    {
        var exe = Environment.GetEnvironmentVariable("ALPHA_TOSU_EXE");
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe) || TosuLauncher.IsRunning()) return;

        var local = System.Diagnostics.Stopwatch.StartNew();
        var log = Path.Combine(Path.GetTempPath(), "alpha-tosu-test.log");
        using (var client = new TosuClient("127.0.0.1:24050", local))
        {
            client.Start();
            using (TosuLauncher.Start(exe, log))
            {
                Assert.True(client.WaitForData(TimeSpan.FromSeconds(40)), "tosu muet ; " + client.LastError);
                Assert.NotNull(client.Latest);
                Assert.Contains("OPEN_DASHBOARD_ON_STARTUP=false", File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe)!, "tosu.env")));
            }
        }
        Thread.Sleep(1000);
        Assert.False(TosuLauncher.IsRunning());
    }

    [Fact]
    public void Settings_store_saves_each_change_and_notifies()
    {
        var path = Path.Combine(Path.GetTempPath(), $"alpha-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(new AlphaSettings(), path);
            AlphaSettings? notified = null;
            store.Changed += s => notified = s;

            Assert.Null(store.Update(s => s with { OutputKey = "Z", ClockOffsetMs = 1.3 }));
            Assert.Equal('Z', store.Current.OutputChar);
            Assert.Equal(store.Current, notified);
            Assert.Equal(store.Current, SettingsLoader.Load(path));

            notified = null;
            store.Update(s => s); // rien ne change : ni écriture ni notification
            Assert.Null(notified);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Output_key_must_be_empty_or_one_letter_or_digit()
    {
        Assert.Null(SettingsLoader.Parse("""{ "OutputKey": "" }""").OutputChar);
        Assert.Equal('X', SettingsLoader.Parse("""{ "OutputKey": "x" }""").OutputChar);
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "OutputKey": "ZX" }"""));
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "OutputKey": "!" }"""));
    }

    [Fact]
    public void Old_settings_files_get_the_new_defaults()
    {
        var s = SettingsLoader.Parse("""{ "MaxEarlyMs": 50, "SyncRadiusFactor": 2 }""");
        Assert.Equal("127.0.0.1:24050", s.TosuAddress);
        Assert.True(s.AutoTune);
        Assert.Equal(0, s.ClockOffsetMs);
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "ClockOffsetMs": 500 }"""));
    }
}
