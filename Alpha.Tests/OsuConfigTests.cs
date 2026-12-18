using Alpha.Core;

namespace Alpha.Tests;

public class OsuConfigTests
{
    private static string Dir(string? inputJson)
    {
        var dir = Path.Combine(Path.GetTempPath(), "alpha-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (inputJson is not null) File.WriteAllText(Path.Combine(dir, "input.json"), inputJson);
        return dir;
    }

    private static string Input(string mouse) =>
        "{\"InputHandlers\":[{\"$type\":\"osu.Framework.Input.Handlers.Keyboard.KeyboardHandler, osu.Framework\",\"Enabled\":true}," +
        "{\"$type\":\"osu.Framework.Platform.Windows.WindowsMouseHandler, osu.Framework\"," + mouse + "}]}";

    [Fact]
    public void Detects_high_precision_mouse()
    {
        Assert.True(OsuGame.UsesHighPrecisionMouse(Dir(Input("\"UseRelativeMode\":true,\"Sensitivity\":1.0,\"Enabled\":true"))));
        Assert.False(OsuGame.UsesHighPrecisionMouse(Dir(Input("\"UseRelativeMode\":false,\"Enabled\":true"))));
        Assert.False(OsuGame.UsesHighPrecisionMouse(Dir(Input("\"UseRelativeMode\":true,\"Enabled\":false"))));
    }

    [Fact]
    public void Unknown_when_the_config_is_missing_or_broken()
    {
        Assert.Null(OsuGame.UsesHighPrecisionMouse(Dir(null)));
        Assert.Null(OsuGame.UsesHighPrecisionMouse(Dir("{ pas du json")));
    }
}

public class OutputTests
{
    private sealed class FakeDevice(string name, List<string> log) : IClickDevice
    {
        public void Press(double timeMs) => log.Add(name + "+");
        public void Release(double timeMs) => log.Add(name + "-");
        public void Dispose() { }
    }

    [Fact]
    public void Alternating_sink_alternates_and_releases_the_key_it_pressed()
    {
        var log = new List<string>();
        var sink = new AlternatingClickSink(new FakeDevice("W", log), new FakeDevice("X", log));
        sink.Press(0); sink.Release(10);
        sink.Press(20); sink.Release(30);
        sink.Press(40); sink.Release(50);
        Assert.Equal(new[] { "W+", "W-", "X+", "X-", "W+", "W-" }, log);
    }

    [Fact]
    public void Settings_keep_two_keys_and_the_tap_mode()
    {
        var s = SettingsLoader.Parse("""{ "OutputKey": "w", "OutputKey2": "x", "Alternate": true }""");
        Assert.Equal('W', s.OutputChar);
        Assert.Equal('X', s.OutputChar2);
        Assert.True(s.Alternate);

        var old = SettingsLoader.Parse("""{ "OutputKey": "Z" }"""); // ancien alpha.json : une touche, sans alterner
        Assert.Equal('X', old.OutputChar2);
        Assert.False(old.Alternate);

        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "OutputKey2": "" }"""));
        Assert.Throws<InvalidDataException>(() => SettingsLoader.Parse("""{ "OutputKey2": "!" }"""));
    }
}
