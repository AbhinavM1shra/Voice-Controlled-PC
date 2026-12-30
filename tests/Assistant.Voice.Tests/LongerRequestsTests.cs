using System.Text.Json.Nodes;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;
using VoicePc.Speech;
using Mode = Assistant.Contracts.Mode;

namespace Assistant.Voice.Tests;

/// <summary>
/// Krish's second hand test (27 Dec 2026): longer requests had been off for three days, and nobody noticed. The log said "off" with each phrase, but not since
/// when or by what, and the bar said only that it was no command.
/// </summary>
public sealed class LongerRequestsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-longer-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task The_log_has_the_start_and_each_change_with_what_made_it()
    {
        var path = Path.Combine(_folder, "voice-log.jsonl");
        var engine = new VoiceEngine(new VoiceOptions { LogPath = path, StartSlm = false }, new EngineHost { Print = _ => { } }, (_, _, _) => Task.FromResult<EngineParts?>(null));
        engine.SetLongerRequests(false, "settings.json"); // what it begins with is said at the start
        await engine.StartAsync();
        engine.SetLongerRequests(true, "Home");
        engine.SetLongerRequests(true, "Home"); // nothing new
        engine.SetLongerRequests(false, "set-up/06-choose-features");
        await engine.DisposeAsync();
        var lines = File.ReadAllLines(path).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.All(lines, l => Assert.Equal("longer_requests", l["kind"]!.GetValue<string>()));
        Assert.Equal([(false, "the start"), (true, "Home"), (false, "set-up/06-choose-features")], lines.Select(l => (l["on"]!.GetValue<bool>(), l["by"]!.GetValue<string>())));
        Assert.All(lines, l => Assert.NotNull(l["time"]));
    }

    [Fact]
    public void It_knows_whether_they_are_off_or_still_loading()
    {
        var told = new List<LongerRequests>();
        var watch = new LongerWatch(on: false, told.Add);
        watch.Switch(false);
        watch.Loads(true); // the switch comes first
        watch.Switch(true);
        watch.Answers(true);
        watch.Answers(false); // the server is there still, but it answered before: that is not "getting ready"
        watch.Loads(true);
        watch.Loads(false); // it has ended before the model answered
        Assert.Equal([LongerRequests.Off, LongerRequests.GettingReady, LongerRequests.Work, LongerRequests.DontWork, LongerRequests.GettingReady, LongerRequests.DontWork], told);
    }

    [Fact]
    public async Task What_was_missed_for_want_of_the_model_says_so()
    {
        var got = new List<SpeechEvent>();
        var feed = new BarFeed(new Assistant.Speech.VoicePc.AppClock(TimeSpan.Zero));
        feed.Published += got.Add;
        using var bus = new IntentBus(new NotACommand(), new SystemClock());
        feed.Watch(bus);
        feed.Missed(1, LongerRequests.Off);
        await bus.Publish(None(1));
        await bus.Publish(None(2)); // that one is another utterance
        Assert.Equal([LongerRequests.Off, LongerRequests.Work], got.OfType<Did>().Select(d => d.Longer));
    }

    /// <summary>28 Dec 2026: 20 of 74 sentences were heard too unclearly for the model, and the bar said of each that it is no command.</summary>
    [Fact]
    public async Task What_was_heard_too_unclearly_says_so()
    {
        var got = new List<SpeechEvent>();
        var feed = new BarFeed(new Assistant.Speech.VoicePc.AppClock(TimeSpan.Zero));
        feed.Published += got.Add;
        using var bus = new IntentBus(new NotACommand(), new SystemClock());
        feed.Watch(bus);
        feed.Unclear(1);
        await bus.Publish(None(1));
        await bus.Publish(None(2));
        Assert.Equal([true, false], got.OfType<Did>().Select(d => d.WasUnclear));

        var pipeline = new UnderstandPipeline(UnderstandData.Load(), new SystemClock(), assist: new NullAssist());
        string? why = null;
        pipeline.Escalation.NotAsked += (_, w) => why = w;
        await pipeline.ProcessAllAsync(Fixtures.Speech("make the writing here a bit bolder please", 0.2), Fixtures.Screen());
        Assert.True(SlmEscalation.WasUnclear(why!), why);
        Assert.False(SlmEscalation.WasUnclear(SlmEscalation.NotAskedNoModel));
    }

    /// <summary>28 Dec 2026: three sentences said while the model loaded were lost, and it looked as if longer requests were off.</summary>
    [Theory]
    [InlineData("Word", 20_000, false, false, "DoIt")]
    [InlineData("word", 90_000, false, false, "DoIt")]
    [InlineData("Excel", 20_000, false, false, "SayItAgain")]
    [InlineData("Word", 90_001, false, false, "SayItAgain")]
    [InlineData("Word", 20_000, true, false, "Nothing")]
    [InlineData("Word", 20_000, false, true, "Nothing")]
    public void What_was_said_while_the_model_loaded_is_done_in_the_same_window(string front, long later, bool stopped, bool asleep, string then) =>
        Assert.Equal(then, new KeptSentence(Fixtures.Speech("make it a bit bolder please", 0.9), "Word", 5_000, 1).WhatThen(front, 5_000 + later, stopped, asleep).ToString());

    /// <summary>Unclear words, talk while typing, and what the grammar knows are not for the model, so they say nothing about it.</summary>
    [Theory]
    [InlineData("could you make the writing here a bit bolder please", 0.9, Mode.Command, true)]
    [InlineData("could you make the writing here a bit bolder please", 0.4, Mode.Command, false)]
    [InlineData("scroll down", 0.9, Mode.Command, false)]
    public async Task Only_clear_words_are_for_the_model(string said, double confidence, Mode mode, bool expected)
    {
        var data = UnderstandData.Load();
        var pipeline = new UnderstandPipeline(data, new SystemClock(), assist: new NullAssist());
        pipeline.Escalation.Enabled = false;
        string? why = null;
        pipeline.Escalation.NotAsked += (_, w) => why = w;
        var speech = Fixtures.Speech(said, confidence);
        var (decision, intent) = (await pipeline.ProcessAllAsync(speech, Fixtures.Screen()))[0];
        Assert.Equal(mode, decision.Mode);
        Assert.Equal(SlmEscalation.NotAskedOff, why);
        Assert.Equal(expected, pipeline.Escalation.IsForTheModel(decision, intent, speech));
    }

    /// <summary>
    /// The whole way but for the microphone, with longer requests on: words that no command covers go to a model over the network as the real one is asked, and
    /// its steps come back as steps for Block 9. With the switch off the same words do nothing.
    /// </summary>
    [Fact]
    public async Task A_longer_request_becomes_steps()
    {
        using var model = new StandInModel(said => said.Contains("jot down", StringComparison.Ordinal) ? "open notepad\ntype milk and eggs" : "");
        var data = UnderstandData.Load();
        data = data with { Config = data.Config with { Slm = data.Config.Slm with { OpenVinoEndpoint = model.Endpoint } } };
        using var assist = (OpenAiCompatibleAssist)LanguageAssist.Create(data.Config.Slm);
        await using var watch = new SlmWatch(assist, _ => { });
        Assert.True(await watch.FirstCheckAsync(TimeSpan.FromSeconds(20)));
        Assert.True((await watch.TestAsync(TimeSpan.FromSeconds(20))).Answered);
        var pipeline = new UnderstandPipeline(data, new SystemClock(), assist: assist);
        var speech = Fixtures.Speech("notepad is the place where you could jot down milk and eggs today", 0.93);

        pipeline.Escalation.Enabled = false;
        var off = (await pipeline.ProcessAllAsync(speech, Fixtures.Screen("explorer")))[0].intent!;
        Assert.Equal((IntentKind.None, 0), (off.Kind, model.Asked.Count));

        pipeline.Escalation.Enabled = true;
        var on = (await pipeline.ProcessAllAsync(speech, Fixtures.Screen("explorer")))[0].intent!;
        Assert.Equal((IntentKind.Command, IntentAction.OpenApp, "slm"), (on.Kind, on.Action, on.Args["source"]?.GetValue<string>()));
        Assert.Equal(2, on.Args["plan_steps"]!.GetValue<int>());
        Assert.Contains(model.Asked, a => a.Contains("jot down milk and eggs", StringComparison.Ordinal));
    }

    private static Intent None(int utterance) => new()
    {
        TMs = 1000, IntentId = utterance, UtteranceId = utterance, SnapshotId = 900, Source = IntentSource.Speech, Kind = IntentKind.None, Action = IntentAction.None, Target = null,
        Args = new JsonObject { ["reason"] = "no_match", ["heard"] = "make it bolder" }, Confidence = 0.9, TStartMs = 500, TEndMs = 900,
    };

    /// <summary>Block 10 as it answers words that are no command.</summary>
    private sealed class NotACommand : IIntentRunner
    {
        public event Action<ActionResult>? ResultReady;
        public Intent? Pending => null;
        public Task<ActionResult>? Confirm() => null;
        public ActionResult? Reject() => null;

        public Task<ActionResult> Run(Intent intent)
        {
            var result = new ActionResult
            {
                TMs = 2000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = 900, Action = intent.Action, Target = null, Status = ActionStatus.Dropped, Verified = null, Method = ExecMethod.None,
                StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = new SayMessage(SayKeys.HeardTypeThat, new JsonObject { ["heard"] = "make it bolder" }), Undo = null, ExecMs = 0, VerifyMs = 0,
            };
            ResultReady?.Invoke(result);
            return Task.FromResult(result);
        }
    }
}
