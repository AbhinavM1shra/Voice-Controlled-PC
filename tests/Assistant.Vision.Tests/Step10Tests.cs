using System.Text.Json;
using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 10: the demo script and the README's "Gesture control" say what the lane does.</summary>
public partial class Step10Tests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) return dir.FullName;
        }
        throw new InvalidOperationException("The repository's top (Assistant.slnx) was not found.");
    }

    private static readonly string Demo = File.ReadAllText(Path.Combine(Root(), "demo", "vision-demo.md"));

    private static string GestureSection()
    {
        var readme = File.ReadAllText(Path.Combine(Root(), "README.md"));
        var start = readme.IndexOf("### Gesture control", StringComparison.Ordinal);
        Assert.True(start >= 0, "README has no Gesture control section");
        var end = readme.IndexOf("\n## ", start, StringComparison.Ordinal);
        return readme[start..end];
    }

    [GeneratedRegex(@"^\| (\d+) \|(.*)\|\s*$", RegexOptions.Multiline)]
    private static partial Regex CaseRow();

    [Fact]
    public void The_demo_has_the_briefs_24_cases_in_order_each_with_app_action_expected_and_log_line()
    {
        var rows = CaseRow().Matches(Demo).Select(m => (Number: int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
            Cells: m.Groups[2].Value.Split(" | ").Select(c => c.Trim(' ', '|')).ToList())).ToList();
        Assert.Equal(Enumerable.Range(1, 24), rows.Select(r => r.Number));
        Assert.All(rows, r =>
        {
            Assert.Equal(4, r.Cells.Count);
            Assert.All(r.Cells, c => Assert.False(string.IsNullOrWhiteSpace(c), $"case {r.Number} has an empty column"));
        });
        // The brief's three groups, in order.
        var mouse = Demo.IndexOf("## Mouse (`--gesture=mouse`)", StringComparison.Ordinal);
        var face = Demo.IndexOf("## Head and face (`--gesture`)", StringComparison.Ordinal);
        var hands = Demo.IndexOf("## Hands (`--gesture=all`)", StringComparison.Ordinal);
        Assert.True(mouse >= 0 && mouse < face && face < hands);
        Assert.True(Demo.IndexOf("| 7 |", StringComparison.Ordinal) < face && Demo.IndexOf("| 8 |", StringComparison.Ordinal) > face);
        Assert.True(Demo.IndexOf("| 20 |", StringComparison.Ordinal) < hands && Demo.IndexOf("| 21 |", StringComparison.Ordinal) > hands);
    }

    [GeneratedRegex("\"(gesture|reason|action|choice|why|pointer_source)\":\"([a-z_:+ ()0-9]+)\"")]
    private static partial Regex Quoted();

    private static string Wire<T>(T value) where T : struct, Enum => JsonSerializer.Serialize(value, ContractJson.Options).Trim('"');

    [Fact]
    public void The_log_lines_the_demo_quotes_name_real_gestures_reasons_and_choices()
    {
        var faceIds = FaceGestureSet.Load(GestureConfig.Default.Face, Path.Combine(AppContext.BaseDirectory, "data", "gestures.yaml")).Select(g => g.Id);
        var gestures = faceIds.Concat(["open_palm", "thumbs_up", "thumbs_down", "pinch", DoubleBlink.Id, FingerWag.Id, PinchZoom.Id, "rock_sign", "call_sign", "two_finger_scroll"]).ToHashSet();
        var reasons = Enum.GetValues<GestureSuppressed>().Select(Wire).ToHashSet();
        var choices = Enum.GetValues<DeixisChoice>().Select(Wire).ToHashSet();
        var sources = Enum.GetValues<PointerSource>().Select(Wire).ToHashSet();
        var actions = Enum.GetValues<IntentAction>().Select(Wire)
            .Concat(Enum.GetValues<FaceAction>().Select(FaceGestureDef.Wire))
            .Concat(["stop", "yes", "no", "click", "drag_start", "drag_end"]).ToHashSet();
        var quoted = Quoted().Matches(Demo).Select(m => (Key: m.Groups[1].Value, Value: m.Groups[2].Value)).ToList();
        Assert.True(quoted.Count > 30, $"{quoted.Count} quoted fields");
        foreach (var (key, value) in quoted)
        {
            var known = key switch
            {
                "gesture" => gestures,
                "reason" => reasons,
                "action" => actions,
                "choice" => choices,
                "pointer_source" => sources,
                _ => null,
            };
            if (known is not null) Assert.True(known.Contains(value), $"\"{key}\":\"{value}\" is not one the lane writes");
        }
        Assert.Contains(("why", "nothing_named"), quoted);
        Assert.Contains(("why", "no_majority"), quoted);
        Assert.Contains(VisionState.OffNotice, Demo);
        Assert.Contains(VisionState.CameraNotice, Demo);
    }

    [Fact]
    public void A_profile_counts_as_calibrated_only_when_the_head_was_calibrated()
    {
        var config = GestureConfig.Default.Calibration;
        Assert.False(HeadProfile.Default(config).HeadCalibrated);
        // Gesture ranges saved after a head calibration that did not work: still the default head ranges.
        var gesturesOnly = HeadProfile.Default(config, 2, -1) with { Gestures = new Dictionary<string, GestureRange> { ["smile"] = new(0.05, 0.7) } };
        Assert.False(gesturesOnly.HeadCalibrated);
        Assert.True((gesturesOnly with { Made = "2026-12-18" }).HeadCalibrated);
    }

    [Fact]
    public void The_readme_says_the_flags_the_models_script_calibration_the_gestures_and_every_voice_command()
    {
        var section = GestureSection();
        foreach (var text in new[] { "`--gesture`", "`--gesture=mouse`", "`--gesture=all`", "`--gesture-record`", "get-vision-models.ps1",
                     "**Calibration.**", "\"calibrate\"", "data/gestures.yaml", "data/understand.yaml", VisionState.CameraNotice, "demo/vision-demo.md" })
            Assert.Contains(text, section);
        // Each voice command by its first phrase in gestures.yaml ("camera on", "pointer off", ...).
        foreach (var id in Enum.GetValues<VisionCommand>().Select(VisionPhrases.Wire))
            Assert.Contains($"\"{id.Replace('_', ' ')}\"", section);
        // Each face gesture's action.
        foreach (var action in Enum.GetValues<FaceAction>().Select(FaceGestureDef.Wire))
            Assert.Contains($"`{action}`", section);
    }
}
