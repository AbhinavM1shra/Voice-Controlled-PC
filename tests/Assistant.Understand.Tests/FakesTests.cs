using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

public class FakesTests
{
    private static readonly IReadOnlyList<ExampleCase> Examples = ExampleFile.Load();

    [Theory]
    [InlineData(FakeApp.Outlook, "A")]
    [InlineData(FakeApp.Word, "C")]
    public void Fake_screens_match_the_example_snapshots(FakeApp app, string exampleId)
    {
        var expected = Examples.Single(e => e.Id == exampleId).Snapshot!;
        var fake = new FakeScreenModel(new ScriptedClock(expected.TMs), app, expected.SnapshotId).Current;

        ContractSchema.AssertValid(fake);
        Assert.Empty(JsonDiff.Compare(ContractJson.ToNode(expected), fake));
    }

    [Fact]
    public void Screen_changes_make_a_new_snapshot()
    {
        var screen = new FakeScreenModel(new ScriptedClock(1), FakeApp.Word);
        var first = screen.Current.SnapshotId;
        screen.SetListState(ListState.Numbered);
        Assert.Equal(ListState.Numbered, screen.Current.ListState);
        Assert.NotEqual(first, screen.Current.SnapshotId);

        screen.Focus(FakeApp.Outlook);
        Assert.Equal("Outlook", screen.Current.FocusedApp.Name);
        Assert.Equal(ListState.None, screen.Current.ListState);
    }

    [Fact]
    public void Speech_line_with_confidence()
    {
        var speech = new FakeSpeechSource(new ScriptedClock(5000)).Parse("click sand | 0.93");

        ContractSchema.AssertValid(speech);
        Assert.Equal("click sand", speech.Text);
        Assert.Equal(0.93, speech.Confidence);
        Assert.Equal(Activation.PushToTalk, speech.Activation);
        Assert.Equal(EndReason.KeyReleased, speech.EndReason);
        Assert.Equal(Profile.Default, speech.Profile);
        Assert.Equal(["click", "sand"], speech.Words.Select(w => w.W));
        Assert.All(speech.Words, w => Assert.Null(w.StartMs));
    }

    [Fact]
    public void Speech_line_with_flags_and_word_confidences()
    {
        var speech = new FakeSpeechSource(new ScriptedClock(5000)).Parse("c:0.62 c:0.6 close:0.86 this:0.9 | 0.81 | hands_free | stammer");

        ContractSchema.AssertValid(speech);
        Assert.Equal("c c close this", speech.Text);
        Assert.Equal(Activation.HandsFree, speech.Activation);
        Assert.Equal(EndReason.Silence, speech.EndReason);
        Assert.Equal(Profile.Stammer, speech.Profile);
        Assert.Equal([0.62, 0.6, 0.86, 0.9], speech.Words.Select(w => w.Conf!.Value));
    }

    [Fact]
    public void Speech_ids_increase_and_partials_come_first()
    {
        var source = new FakeSpeechSource(new ScriptedClock(5000), firstUtteranceId: 7);
        var events = new List<string>();
        source.OnPartial += p => events.Add($"partial {p.UtteranceId} {p.Text}");
        source.OnFinal += f => events.Add($"final {f.UtteranceId} {f.Text}");

        source.Emit("next item");
        source.Emit("undo");

        Assert.Equal(["partial 7 next", "final 7 next item", "final 8 undo"], events);
    }

    [Theory]
    [InlineData("| 0.9")]
    [InlineData("hello | loud")]
    [InlineData("hello | 1.5")]
    [InlineData("hello | 0.9 | shouting")]
    public void Bad_speech_lines_are_rejected(string line)
    {
        Assert.Throws<FormatException>(() => new FakeSpeechSource(new ScriptedClock(0)).Parse(line));
    }

    [Fact]
    public void Partials_are_never_acted_on()
    {
        var source = new FakeSpeechSource(new ScriptedClock(5000));
        var screen = new FakeScreenModel(new ScriptedClock(0));
        using var service = new UnderstandService(source, screen, new UnderstandPipeline(Run.Data, new ScriptedClock(5000)));
        var results = new List<Intent?>();
        service.OnResult += (_, intent) => results.Add(intent);

        source.Emit("click send | 0.93");

        var intent = Assert.Single(results);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Null(service.Handle(new SpeechPartial { TMs = 1, UtteranceId = 1, Text = "click" }));
    }
}
