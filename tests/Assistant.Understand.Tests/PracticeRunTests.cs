using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The practice run of 10 Dec 2026, Part 2's side: noise typed as one- or two-word dictations
/// (gap 4), "vs code" not opening anything (gap 6), and the one-line switch to Ollama.
/// </summary>
public class PracticeRunTests
{
    [Theory]
    [InlineData("bus | 0.2")]
    [InlineData("the end | 0.29")]
    public void One_or_two_faint_words_are_dropped_as_noise(string line)
    {
        var (decision, intent) = new Run(FakeApp.Word).Say(line);

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal(DictationEngine.ReasonNoise, intent.Args["reason"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("hello | 0.30")]                     // at the threshold: typed
    [InlineData("see you there | 0.2")]              // three words: typed, however faint
    [InlineData("literal bus | 0.2")]                // "literal" always types
    public void Longer_or_clearer_dictation_is_still_typed(string line)
    {
        var (_, intent) = new Run(FakeApp.Word).Say(line);

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Null(intent.Args["reason"]);
    }

    [Fact]
    public void The_noise_thresholds_come_from_understand_yaml()
    {
        Assert.Equal(0.30, Run.Data.Config.Thresholds.NoiseBelow);
        Assert.Equal(2, Run.Data.Config.Thresholds.NoiseMaxWords);
        var off = Run.Data with { Config = Run.Data.Config with { Thresholds = Run.Data.Config.Thresholds with { NoiseMaxWords = 0 } } };
        var (_, intent) = new Run(FakeApp.Word, data: off).Say("bus | 0.1");
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Theory]
    [InlineData("open vs code | 0.9", IntentAction.OpenApp)]
    [InlineData("open code | 0.9", IntentAction.OpenApp)]
    [InlineData("switch to vs code | 0.9", IntentAction.SwitchApp)]
    public void Vs_code_and_code_name_visual_studio_code(string line, IntentAction action)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (_, intent) = run.Say(line);

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(action, intent.Action);
        Assert.Equal("Visual Studio Code", intent.Args["app"]!.GetValue<string>());
        Assert.Null(intent.Args["heard_app"]); // an exact name: Block 9 does not ask in the 0.60-0.85 band
    }

    [Fact]
    public void App_aliases_are_data_and_not_known_apps()
    {
        Assert.Equal("Visual Studio Code", Run.Data.Config.AppAliases["vs code"]);
        Assert.Equal("Visual Studio Code", Run.Data.Config.AppAliases["code"]);
        Assert.DoesNotContain("code", Run.Data.Config.KnownApps); // 6b's other-app check is unchanged
    }

    [Fact]
    public void Ovms_is_the_default_and_one_variable_switches_to_ollama()
    {
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));

        var file = ConfigLoader.Parse(yaml);
        Assert.Equal(SlmRuntimes.OpenVino, file.Slm.Runtime);
        Assert.Equal("qwen3-4b", file.Slm.ToolModel);

        var ollama = ConfigLoader.Parse(yaml, "ollama");
        Assert.Equal(SlmRuntimes.Ollama, ollama.Slm.Runtime);
        Assert.Equal("qwen3.5:4b", ollama.Slm.ToolModel); // ollama_tool_model
        Assert.Equal("http://127.0.0.1:11434/v1", ollama.Slm.OllamaEndpoint);
        Assert.Equal(SlmRuntimes.OpenVino, ConfigLoader.Parse(yaml, " ").Slm.Runtime);
        Assert.Throws<InvalidDataException>(() => ConfigLoader.Parse(yaml, "llama"));
    }
}
