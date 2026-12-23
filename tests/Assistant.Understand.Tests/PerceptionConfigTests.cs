using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;

namespace Assistant.Understand.Tests;

/// <summary>Screen perception, Week 4: the perception settings and the OCR source factor.</summary>
public class PerceptionConfigTests
{
    [Fact]
    public void The_shipped_settings_load()
    {
        var p = UnderstandData.Load().Config.Perception;
        Assert.True(p.Enabled);
        Assert.True(p.SecondChance);
        Assert.Equal(8, p.SparseBelow);
        Assert.Equal(3, p.UnnamedAtLeast);
        Assert.Equal(0.85, p.OcrFactor, 3);
        Assert.Equal(0.95, p.UiaOcrFactor, 3);
        Assert.InRange(p.TimeoutMs, 100, 10_000);
    }

    [Fact]
    public void Factor_for_each_source()
    {
        var p = new PerceptionConfig();
        Assert.Equal(1.0, p.FactorFor(null));
        Assert.Equal(p.OcrFactor, p.FactorFor("ocr"));
        Assert.Equal(p.UiaOcrFactor, p.FactorFor("uia_ocr"));
        Assert.Equal(1.0, p.FactorFor("something_new"));
    }

    private static string WithPerception(string block)
    {
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));
        var start = yaml.IndexOf("\nperception:", StringComparison.Ordinal);
        Assert.True(start >= 0, "understand.yaml has a perception: section");
        var end = yaml.IndexOf("\n", start + 1, StringComparison.Ordinal);
        while (end >= 0 && end + 1 < yaml.Length && (yaml[end + 1] == ' ' || yaml[end + 1] == '#' || yaml[end + 1] == '\r' || yaml[end + 1] == '\n'))
            end = yaml.IndexOf("\n", end + 1, StringComparison.Ordinal);
        return yaml[..start] + "\n" + block + (end < 0 ? "" : yaml[end..]);
    }

    [Fact]
    public void Settings_are_read_and_missing_ones_keep_their_defaults()
    {
        var p = ConfigLoader.Parse(WithPerception("perception:\n  enabled: false\n  sparse_below: 4\n  always_for: [\"POWERPNT.EXE\", \" \"]\n  ocr_factor: 0.7\n")).Perception;
        Assert.False(p.Enabled);
        Assert.Equal(4, p.SparseBelow);
        Assert.Equal(0.7, p.OcrFactor, 3);
        Assert.Equal(3, p.UnnamedAtLeast);                    // default
        Assert.Equal(0.95, p.UiaOcrFactor, 3);                // default
        Assert.Contains("powerpnt.exe", p.AlwaysFor);         // case does not matter
        Assert.Single(p.AlwaysFor);                           // blanks dropped
    }

    [Theory]
    [InlineData("  ocr_factor: 1.5")]
    [InlineData("  timeout_ms: 5")]
    [InlineData("  unnamed_at_least: 0")]
    public void Settings_out_of_range_are_refused(string line)
    {
        Assert.ThrowsAny<Exception>(() => ConfigLoader.Parse(WithPerception("perception:\n" + line + "\n")));
    }

    [Fact]
    public void No_perception_section_means_the_defaults()
    {
        var yaml = WithPerception("");
        Assert.Equal(new PerceptionConfig().OcrFactor, ConfigLoader.Parse(yaml).Perception.OcrFactor);
    }

    // ---- the source factor in the matcher --------------------------------------------------------

    private static readonly LevenshteinControlMatcher Scaled = new(0.72, sourceFactor: new PerceptionConfig().FactorFor);

    private static ControlInfo Control(string name, string? source) =>
        new("c2", name, source is null ? "Button" : "Text", "", [0, 0, 10, 10], source is null ? [ControlPattern.Invoke] : [], true) { Source = source };

    [Fact]
    public void A_fuzzy_match_on_ocr_text_is_scaled_down()
    {
        Assert.Equal(0.875, Scaled.Rank("historys", [Control("History", null)])[0].Score, 3);
        Assert.Equal(0.7438, Scaled.Rank("historys", [Control("History", "ocr")])[0].Score, 3);       // x0.85
        Assert.Equal(0.8313, Scaled.Rank("historys", [Control("History", "uia_ocr")])[0].Score, 3);   // x0.95
    }

    [Fact]
    public void An_exact_match_on_ocr_text_is_not()
    {
        Assert.Equal(1.0, Scaled.Rank("blank presentation", [Control("Blank Presentation", "ocr")])[0].Score);
    }

    [Fact]
    public void With_the_same_fuzzy_score_ui_automation_ranks_first()
    {
        var ranked = Scaled.Rank("historys", [Control("History", "ocr"), Control("History", null) with { Id = "c3" }]);
        Assert.Equal("c3", ranked[0].Control.Id);
    }

    [Fact]
    public void The_calculator_screen_in_the_suite_runs_exact_ocr_names()
    {
        var screen = FakeScreenModel.Calculator(1, 0);
        var ranked = Scaled.Rank("qword", screen.Controls);
        Assert.Equal("QWORD", ranked[0].Control.Name);
        Assert.Equal(1.0, ranked[0].Score);
    }
}
