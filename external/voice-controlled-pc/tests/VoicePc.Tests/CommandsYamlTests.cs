using NUnit.Framework;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Routing.Text;

namespace VoicePc.Tests;

/// <summary>The commands.yaml loader (CommandsYaml): the one command grammar since 9 Dec 2026.</summary>
[TestFixture]
public class CommandsYamlTests
{
    private const string Yaml = """
        - id: open_app
          patterns: ["open <app>"]
          action: open_app
          valid_states: [any]
        - id: stop
          patterns: ["stop", "cancel"]
          action: stop
        - id: pause_listening
          patterns: ["go to sleep"]
          action: pause_listening
        - id: wake_up
          patterns: ["wake up"]
          action: set_mode
          args: { mode: listening }
          only_in: sleep
        - id: command_mode
          patterns: ["command mode"]
          action: set_mode
          args: { mode: command }
        - id: list_next
          patterns: ["next item"]
          action: list_next
        - id: delete_that
          patterns: ["delete <this>"]
          action: delete
        - id: louder_short
          patterns: ["louder"]
          action: none
          args: { v2_action: volume_up }
          command_mode_only: true
        - id: spelling_mode
          patterns: ["spell that"]
          action: set_mode
          args: { mode: spelling }
        """;

    private static PhraseEntry Entry(IReadOnlyList<PhraseEntry> entries, string id) => entries.Single(e => e.Id == id);

    [Test]
    public void ActionsMapToTheRoutersTargets()
    {
        var entries = CommandsYaml.Parse(Yaml);
        Assert.That(Entry(entries, "open_app").Target, Is.EqualTo(PhraseTarget.Command));
        Assert.That(Entry(entries, "open_app").CommandAction, Is.EqualTo("open_app"));
        Assert.That(Entry(entries, "stop").Action, Is.EqualTo(ControlAction.Stop));
        Assert.That(Entry(entries, "pause_listening").Action, Is.EqualTo(ControlAction.Sleep));
        Assert.That(Entry(entries, "wake_up").Action, Is.EqualTo(ControlAction.Wake));
        Assert.That(Entry(entries, "wake_up").Modes, Is.EquivalentTo(new[] { RecognitionMode.Sleep }));
        Assert.That(Entry(entries, "command_mode").Action, Is.EqualTo(ControlAction.CommandMode));
        Assert.That(Entry(entries, "list_next").Target, Is.EqualTo(PhraseTarget.Dictation));
        Assert.That(Entry(entries, "louder_short").Modes, Is.EquivalentTo(new[] { RecognitionMode.Command }));
        Assert.That(Entry(entries, "louder_short").Args["v2_action"], Is.EqualTo("volume_up"));
    }

    [Test]
    public void SlotsBecomeTemplateSlots()
    {
        var grammar = new PhraseGrammar(CommandsYaml.Parse(Yaml));
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("open notepad"), RecognitionMode.Command)!.Match.Slot("app"), Is.EqualTo("notepad"));
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("delete that"), RecognitionMode.Command)!.Match.Id, Is.EqualTo("delete_that"));
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("delete it"), RecognitionMode.Command)!.Match.Id, Is.EqualTo("delete_that"));
    }

    [Test]
    public void SpellingIsShelvedUnlessAskedFor()
    {
        Assert.That(CommandsYaml.Parse(Yaml).Any(e => e.Id == "spelling_mode"), Is.False);
        Assert.That(Entry(CommandsYaml.Parse(Yaml, spelling: true), "spelling_mode").Action, Is.EqualTo(ControlAction.SpellingMode));
    }

    [TestCase("- patterns: [\"x\"]\n  action: stop\n", "no id")]
    [TestCase("- id: a\n  patterns: [\"x\"]\n  action: stop\n- id: a\n  patterns: [\"y\"]\n  action: stop\n", "twice")]
    [TestCase("- id: a\n  action: stop\n", "no patterns")]
    [TestCase("- id: a\n  patterns: [\"x\"]\n", "no action")]
    [TestCase("- id: a\n  patterns: [\"open <thing>\"]\n  action: open_app\n", "<thing>")]
    [TestCase("- id: a\n  patterns: [\"x\"]\n  action: stop\n  only_in: nowhere\n", "only_in")]
    [TestCase("- id: [\n", "not valid YAML")]
    public void ABadFileSaysWhatIsWrong(string yaml, string expected)
    {
        var e = Assert.Throws<InvalidDataException>(() => CommandsYaml.Parse(yaml, "test.yaml"))!;
        Assert.That(e.Message, Does.Contain("test.yaml"));
        Assert.That(e.Message, Does.Contain(expected));
    }

    [Test]
    public void AMissingFileIsAClearError()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-such-folder-voicepc", "commands.yaml");
        var e = Assert.Throws<FileNotFoundException>(() => CommandsYaml.Find(missing))!;
        Assert.That(e.Message, Does.Contain("--commands"));
        Assert.Throws<FileNotFoundException>(() => CommandsYaml.Load(missing));
        Assert.That(CommandsYaml.Find(TestGrammar.Path), Is.EqualTo(Path.GetFullPath(TestGrammar.Path)));
    }

    [Test]
    public void TheRealGrammarLoadsWhenThisRepoIsInsideVoiceControlledPc()
    {
        string? real = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && real is null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "data", "commands.yaml");
            real = File.Exists(candidate) ? candidate : null;
        }
        if (real is null)
        {
            Assert.Ignore("Not inside a Voice-Controlled-PC checkout: no data/commands.yaml above the tests.");
        }
        var grammar = CommandsYaml.CreateGrammar(real!);
        Assert.That(grammar.Entries.Any(e => e.Id == "open_app"), Is.True);
        Assert.That(grammar.Entries.Any(e => e.Id == CommandIds.WhatCanISay), Is.True);
        Assert.That(grammar.Entries.Any(e => e.Action == ControlAction.SpellingMode), Is.False);
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("go to sleep"), RecognitionMode.Command)!.Match.Id, Is.EqualTo("pause_listening"));
    }
}
