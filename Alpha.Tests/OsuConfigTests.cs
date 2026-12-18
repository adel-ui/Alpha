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
