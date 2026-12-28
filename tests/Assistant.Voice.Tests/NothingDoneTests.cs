using System.Text.Json.Nodes;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using VoicePc.Execution;
using VoicePc.Speech;
using Why = Assistant.Voice.NothingDone.Reason;

namespace Assistant.Voice.Tests;

/// <summary>28 Dec 2026, 17:15 to 17:53: "yes" after its question was over, a button that was not there, and a window that did not answer were all "not a command".</summary>
public class NothingDoneTests
{
    private static Intent None(string reason, string? kind = null, int id = 1, string heard = "Click bookmarks.")
    {
        var args = new JsonObject { ["reason"] = reason, ["heard"] = heard };
        if (kind is not null) args[SlmEscalation.RejectedKindArg] = kind;
        return new Intent
        {
            TMs = 1000, IntentId = id, UtteranceId = id, SnapshotId = 900, Source = IntentSource.Speech, Kind = IntentKind.None, Action = IntentAction.None, Target = null,
            Args = args, Confidence = 0.9, TStartMs = 500, TEndMs = 900,
        };
    }

    [Theory]
    [InlineData("no_match", null, false, true, null)] // it is no command, and that is what the bar says
    [InlineData("slm_not_a_command", null, false, true, null)]
    [InlineData("unsure", null, true, false, null)] // a dictation has its own words
    [InlineData("no_match", null, true, true, nameof(Why.NoQuestion))]
    [InlineData("slm_not_a_command", null, true, true, nameof(Why.NoQuestion))]
    [InlineData("no_control_match", null, false, true, nameof(Why.NotOnScreen))]
    [InlineData("slm_invalid", "not_on_screen", false, true, nameof(Why.NotOnScreen))]
    [InlineData("slm_invalid", "not_said", false, true, nameof(Why.NoSteps))]
    [InlineData("not_valid_in_state", null, false, true, nameof(Why.NotHere))]
    [InlineData("slm_unavailable", "timeout", false, true, nameof(Why.NoAnswer))]
    [InlineData("slm_unavailable", "error", false, true, nameof(Why.WentWrong))]
    // Nobody knows what is in a window that doesn't answer; a yes and the model have nothing to do with it.
    [InlineData("no_match", null, false, false, nameof(Why.WindowNotRead))]
    [InlineData("no_control_match", null, false, false, nameof(Why.WindowNotRead))]
    [InlineData("slm_invalid", "not_on_screen", false, false, nameof(Why.WindowNotRead))]
    [InlineData("no_match", null, true, false, nameof(Why.NoQuestion))]
    [InlineData("slm_unavailable", "timeout", false, false, nameof(Why.NoAnswer))]
    public void The_reason_is_the_true_one(string reason, string? kind, bool answers, bool windowRead, string? expected) =>
        Assert.Equal(expected, NothingDone.Of(None(reason, kind), answers, windowRead)?.ToString());

    [Fact]
    public void A_command_has_no_reason() =>
        Assert.Null(NothingDone.Of(None("slm_invalid") with { Kind = IntentKind.Command, Action = IntentAction.OpenApp }, answers: true, windowRead: false));

    [Fact]
    public void Each_reason_says_what_was_heard_and_never_that_it_is_no_command()
    {
        foreach (var reason in Enum.GetValues<Why>())
        {
            var (words, why) = NothingDone.Say(reason, "Click bookmarks. ");
            Assert.Contains("“Click bookmarks”", why);
            Assert.DoesNotContain("not a command", words + why);
            Assert.DoesNotContain("bookmarks", string.Concat(NothingDone.Say(reason, "").ToTuple())); // a password box has the keyboard
            Assert.InRange(NothingDone.Say(reason, new string('a', 300)).Why.Length, 10, 100);
        }
    }

    private static async Task<List<SpeechEvent>> Told(Action<BarFeed> before, params Intent[] intents)
    {
        var got = new List<SpeechEvent>();
        var feed = new BarFeed(new Assistant.Speech.VoicePc.AppClock(TimeSpan.Zero));
        feed.Published += got.Add;
        using var bus = new IntentBus(new Drops(), new SystemClock());
        feed.Watch(bus);
        before(feed);
        foreach (var intent in intents) await bus.Publish(intent);
        return got;
    }

    [Fact]
    public async Task The_bar_and_its_list_get_the_reason_once()
    {
        var (first, second) = (None("slm_invalid", "not_on_screen"), None("no_match", id: 2));
        var got = await Told(feed => Assert.True(feed.Nothing(first, Why.NotOnScreen)), first, second);
        var dids = got.OfType<Did>().ToList();
        Assert.Equal([DidKind.NothingDone, DidKind.NotACommand], dids.Select(d => d.Kind));
        Assert.Equal(("Couldn’t find that on the screen", "Heard “Click bookmarks”. Try “show numbers”"), (dids[0].Words, dids[0].Why));
        var notice = Assert.Single(got.OfType<UserNotice>(), n => n.UtteranceId == 1); // the console's bar, and a screen reader
        Assert.Equal("Couldn’t find that on the screen. Heard “Click bookmarks”. Try “show numbers”.", notice.Text);
        Assert.IsType<Did>(got.Last(e => e is Did { UtteranceId: 1 } or UserNotice { UtteranceId: 1 })); // the last one is what our bar shows
    }

    /// <summary>Words that are in doubt were perhaps never said; and what waits for the model is done later.</summary>
    [Fact]
    public async Task Unclear_words_and_a_model_that_loads_come_first()
    {
        var (unclear, early) = (None("no_match"), None("no_match", id: 2));
        var got = await Told(feed =>
        {
            feed.Unclear(1);
            Assert.False(feed.Nothing(unclear, Why.NoQuestion));
            feed.Missed(2, LongerRequests.GettingReady);
            Assert.False(feed.Nothing(early, Why.WindowNotRead));
        }, unclear, early);
        Assert.Equal([(true, LongerRequests.Work), (false, LongerRequests.GettingReady)], got.OfType<Did>().Select(d => (d.WasUnclear, d.Longer)));
        Assert.All(got.OfType<Did>(), d => Assert.Equal(DidKind.NotACommand, d.Kind));
    }

    [Fact]
    public async Task In_a_password_box_nothing_that_was_heard_is_shown()
    {
        var intent = None("no_match");
        var got = await Told(feed =>
        {
            feed.Front("Browser", secret: true);
            feed.Nothing(intent, Why.WindowNotRead);
        }, intent);
        Assert.DoesNotContain(got, e => e is Did d && (d.Words + d.Why + d.Name).Contains("bookmarks") || e is UserNotice n && n.Text.Contains("bookmarks"));
        Assert.Single(got.OfType<Did>());
    }

    [Fact]
    public void An_app_that_still_opens_is_not_called_open()
    {
        var intent = None("") with { Kind = IntentKind.Command, Action = IntentAction.OpenApp, Args = new JsonObject { ["app"] = "Wispr Flow" } };
        Assert.Equal("Opening Wispr Flow", ActivityWords.Of([(intent, Result(SayKeys.AppOpening))], ""));
        Assert.Equal("Opened Wispr Flow", ActivityWords.Of([(intent, Result(SayKeys.AppOpened))], ""));

        ActionResult Result(string key) => Drops.Of(intent) with { Status = ActionStatus.Done, Say = new SayMessage(key, new JsonObject { ["app"] = "Wispr Flow" }) };
    }

    /// <summary>Block 10 as it answers words that nothing can be done with.</summary>
    private sealed class Drops : IIntentRunner
    {
        public event Action<ActionResult>? ResultReady;
        public Intent? Pending => null;
        public Task<ActionResult>? Confirm() => null;
        public ActionResult? Reject() => null;

        public static ActionResult Of(Intent intent) => new()
        {
            TMs = 2000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = 900, Action = intent.Action, Target = null, Status = ActionStatus.Dropped, Verified = null, Method = ExecMethod.None,
            StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = new SayMessage(SayKeys.HeardTypeThat, new JsonObject { ["heard"] = intent.Args["heard"]?.GetValue<string>() }), Undo = null, ExecMs = 0, VerifyMs = 0,
        };

        public Task<ActionResult> Run(Intent intent)
        {
            var result = Of(intent);
            ResultReady?.Invoke(result);
            return Task.FromResult(result);
        }
    }
}
