using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Files;

namespace Assistant.Voice.Tests;

/// <summary>Stage 4, step 7: the list of what was said and done, its file, and what never gets into it.</summary>
public sealed class ActivityTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;
    private readonly Clock _clock = new();

    private string File_ => Path.Combine(_folder, "activity.jsonl");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // ---- The list -----------------------------------------------------------------------------------

    [Fact]
    public async Task Without_keeping_it_is_the_last_200_in_memory_and_no_file()
    {
        using var list = new ActivityList(File_, _clock);
        list.Keep(false, 30);
        for (var i = 1; i <= 250; i++) list.Put(Entry($"{i}"));
        Assert.Equal((200, "250", "51"), (list.All.Count, list.All[0].Id, list.All[^1].Id));
        list.Put(Entry("250", "Opened Word")); // more got known
        Assert.Equal((200, "Opened Word"), (list.All.Count, list.All[0].Did));
        await list.Saved;
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Kept_it_is_there_the_next_time_and_goes_when_it_is_too_old()
    {
        using (var list = new ActivityList(File_, _clock))
        {
            list.Put(Entry("a")); // before it was turned on: that comes with it
            list.Keep(true, 7);
            list.Put(Entry("b", text: "₹1,500 राहुल\nnext"));
            list.Put(Entry("b", "Typed 3 words", text: "₹1,500 राहुल\nnext"));
            await list.Saved;
            Assert.InRange(Lines().Length, 2, 3); // what comes while it is written is written once
            Assert.Contains("₹1,500 राहुल", Text()); // readable, not \\u20b9
        }
        _clock.Now += TimeSpan.FromDays(5);
        using (var list = new ActivityList(File_, _clock))
        {
            list.Keep(true, 7);
            list.Put(Entry("c"));
            await list.Saved;
            Assert.Equal(["c", "b", "a"], list.All.Select(e => e.Id));
            Assert.Equal("Typed 3 words", list.All[1].Did);
            Assert.Equal(3, Lines().Length); // the line that was changed is there once
            _clock.Now += TimeSpan.FromDays(3); // the PC stays on
            _clock.Tick();
            await list.Saved;
            Assert.Equal(["c"], list.All.Select(e => e.Id));
            Assert.Single(Lines());
            _clock.Now += TimeSpan.FromDays(3);
            list.Keep(true, 30);
            await list.Saved;
            Assert.Single(list.All);
        }
        _clock.Now += TimeSpan.FromDays(30);
        using var later = new ActivityList(File_, _clock);
        later.Keep(true, 30);
        await later.Saved;
        Assert.Empty(later.All);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Turning_it_off_deletes_the_file_and_keeps_this_run()
    {
        File.WriteAllText(File_, """{"id":"old","at":"2026-12-24T09:00:00+05:30","did":"Opened Word","heard":"open word"}""" + "\n");
        using var list = new ActivityList(File_, _clock);
        list.Keep(true, 30);
        list.Put(Entry("new"));
        await list.Saved;
        Assert.Equal(["new", "old"], list.All.Select(e => e.Id));
        list.Keep(false, 30);
        await list.Saved;
        Assert.Equal(["new"], list.All.Select(e => e.Id));
        Assert.False(File.Exists(File_));
        list.Put(Entry("newer"));
        await list.Saved;
        Assert.False(File.Exists(File_));
        // One that was left behind goes at the next start, too.
        File.WriteAllText(File_, "x");
        using var next = new ActivityList(File_, _clock);
        next.Keep(false, 30);
        await next.Saved;
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task Delete_all_empties_the_list_the_file_and_the_last_dictation()
    {
        var files = new UserFiles(_folder);
        files.Activity.Keep(true, 30);
        files.Activity.Put(Entry("a"));
        files.HistoryFor(new DictationConfig()).Add("Notepad", "secret");
        files.ForgetActivity();
        files.Activity.Put(Entry("a", "Opened Word")); // the rest of what was deleted comes late
        files.Activity.Put(Entry("b"));
        await files.Saved;
        Assert.Equal(["b"], files.Activity.All.Select(e => e.Id));
        Assert.Single(Lines());
        Assert.Null(files.HistoryFor(new DictationConfig()).Last);
    }

    /// <summary>Read again on 24 Dec 2026: deleted while the file of the last days was still being read, or could not be read, all of it came back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_deleted_does_not_come_back_from_a_file_that_is_read_later(bool isHeld)
    {
        File.WriteAllText(File_, "{\"id\":\"old\",\"at\":\"2026-12-24T09:00:00+05:30\",\"did\":\"Opened Word\",\"heard\":\"open word\"}\n");
        using var list = new ActivityList(File_, _clock);
        using (isHeld ? new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            list.Keep(true, 30);
            list.Clear();
            if (isHeld) await list.Saved;
        }
        list.Put(Entry("new"));
        await list.Saved;
        Assert.Equal(["new"], list.All.Select(e => e.Id));
        Assert.DoesNotContain("open word", File.ReadAllText(File_));
        Assert.Contains("new", File.ReadAllText(File_));
    }

    [Fact]
    public async Task A_broken_file_is_kept_aside_and_a_line_cut_short_is_left_out()
    {
        File.WriteAllText(File_, "{\"id\":\"a\",\"at\":\"2026-12-24T09:00:00+05:30\",\"did\":\"Opened Word\",\"heard\":\"open word\"}\n{\"id\":\"b\",\"at\":\"20");
        using (var list = new ActivityList(File_, _clock))
        {
            list.Keep(true, 30);
            list.Put(Entry("c"));
            await list.Saved;
            Assert.Equal((null, "c,a"), (list.Problem, string.Join(',', list.All.Select(e => e.Id))));
            Assert.Equal(2, Lines().Length); // the new line is a line of its own
        }
        File.WriteAllText(File_, "not json\n");
        using var broken = new ActivityList(File_, _clock);
        broken.Keep(true, 30);
        broken.Put(Entry("d"));
        await broken.Saved;
        Assert.Contains("activity.jsonl.bad", broken.Problem);
        Assert.Equal("not json\n", File.ReadAllText(File_ + ".bad"));
        Assert.Equal(["d"], broken.All.Select(e => e.Id));
    }

    /// <summary>At the start another program had the file for a while. What was in it must not be written over by the first new line.</summary>
    [Fact]
    public async Task Old_lines_that_could_not_be_read_at_the_start_are_read_later()
    {
        using (var before = new ActivityList(File_, _clock))
        {
            before.Keep(true, 30);
            before.Put(Entry("old"));
            await before.Saved;
        }
        using var list = new ActivityList(File_, _clock);
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            list.Keep(true, 30);
            await list.Saved;
            Assert.NotNull(list.Problem);
            list.Put(Entry("a"));
            await list.Saved;
        }
        list.Put(Entry("b"));
        await list.Saved;
        Assert.Null(list.Problem);
        Assert.Equal(["b", "a", "old"], list.All.Select(e => e.Id));
        Assert.Equal(3, Lines().Length);
    }

    [Fact]
    public async Task What_could_not_be_saved_is_saved_with_the_next_line()
    {
        using var list = new ActivityList(File_, _clock);
        list.Keep(true, 30);
        await list.Saved;
        using (new FileStream(File_, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            list.Put(Entry("a"));
            await list.Saved;
            Assert.StartsWith("Your list could not be saved.", list.Problem);
        }
        list.Put(Entry("b"));
        await list.Saved;
        Assert.Null(list.Problem);
        using var again = new ActivityList(File_, _clock);
        again.Keep(true, 30);
        await again.Saved;
        Assert.Equal(["b", "a"], again.All.Select(e => e.Id));
    }

    [Fact]
    public void The_table_is_right_in_Excel_and_runs_nothing()
    {
        using var list = new ActivityList(null, _clock);
        list.Put(Entry("a", "Typed 2 words", "=1+1", "=1+1, ₹5"));
        list.Put(Entry("b", "Did nothing", "राहुल"));
        var path = Path.Combine(_folder, "a.csv");
        list.SaveTo(path);
        var lines = File.ReadAllLines(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path)[..3]);
        Assert.Equal("Date,Time,What it did,What it heard,Your answer,Dictated text", lines[0]);
        Assert.EndsWith(",Did nothing,राहुल,,", lines[1]);
        Assert.EndsWith(",Typed 2 words,\"'=1+1\",,\"'=1+1, ₹5\"", lines[2]);
    }

    // ---- What gets into it ----------------------------------------------------------------------------

    [Fact]
    public void Several_steps_of_one_request_are_one_line_also_when_some_come_later()
    {
        var (feed, list) = Feed();
        var open = Intent(1, IntentAction.OpenApp, new() { ["app"] = "notepad" });
        feed.Started(open);
        feed.Finished(Result(open));
        feed.Heard(Speech(7, "open notepad and type hello there"), [], "Word", acts: true);
        Assert.Equal("Opened Notepad", Assert.Single(list.All).Did);
        var type = Intent(2, IntentAction.TypeText, new() { ["text"] = "Hello there." });
        feed.Started(type);
        feed.Finished(Result(type));
        var line = Assert.Single(list.All);
        Assert.Equal(("Opened Notepad, typed 2 words", "open notepad and type hello there", "Hello there."), (line.Did, line.Heard, line.Text));
    }

    [Theory]
    [InlineData(true, ActionStatus.Done, "Closed Word", "yes")]
    [InlineData(false, ActionStatus.Dropped, "Didn’t close Word", "no")]
    public void A_question_and_its_answer_are_one_line(bool yes, ActionStatus status, string did, string answer)
    {
        var (feed, list) = Feed();
        var close = Intent(1, IntentAction.CloseWindow, [], new IntentTarget(null, "Letter", "Window", "Word"));
        feed.Started(close);
        feed.Finished(Result(close, ActionStatus.NeedsConfirm));
        feed.Heard(Speech(7, "close this window"), [], "Word", acts: true);
        Assert.Equal(("Asked first: close Word", null), (list.All[0].Did, list.All[0].Answer));
        feed.Finished(Result(close, status));
        feed.Answered(7, yes);
        var line = Assert.Single(list.All);
        Assert.Equal((did, answer), (line.Did, line.Answer));
    }

    [Fact]
    public void What_is_private_never_gets_in_not_even_later()
    {
        var (feed, list) = Feed();
        var type = Intent(1, IntentAction.TypeText, new() { ["text"] = "my password" });
        feed.Started(type);
        feed.Finished(Result(type));
        feed.Leave(7);
        feed.Heard(Speech(7, "my password"), [], "Chrome", acts: true);
        var enter = Intent(2, IntentAction.PressKeys, new() { ["keys"] = new JsonArray("enter") });
        feed.Started(enter);
        feed.Finished(Result(enter));
        feed.Answered(7, true);
        Assert.Empty(list.All);
    }

    /// <summary>They carry the last utterance's id, but nobody said them.</summary>
    [Fact]
    public void Buttons_keys_and_gestures_are_not_what_was_said()
    {
        var (feed, list) = Feed();
        feed.Heard(Speech(7, "um"), [], "Word", acts: true);
        foreach (var source in (IntentSource[])[IntentSource.Pointer, IntentSource.Key, IntentSource.VisionGesture])
        {
            var click = Intent(10 + (int)source, IntentAction.Invoke, [], new IntentTarget("c1", "Send", "Button", "Mail")) with { Source = source };
            feed.Started(click);
            feed.Finished(Result(click));
        }
        Assert.Equal("Did nothing", Assert.Single(list.All).Did);
    }

    [Fact]
    public void Without_acting_it_says_what_it_would_have_done()
    {
        var (feed, list) = Feed();
        feed.Heard(Speech(7, "open word"), [(null!, Intent(1, IntentAction.OpenApp, new() { ["app"] = "word" }))], "Word", acts: false);
        Assert.Equal("Would open Word", Assert.Single(list.All).Did);
    }

    [Fact]
    public void Not_sure_is_said()
    {
        var (feed, list) = Feed();
        var open = Intent(1, IntentAction.OpenApp, new() { ["app"] = "word" });
        feed.Started(open);
        feed.Finished(Result(open, ActionStatus.Dropped) with { Say = new SayMessage(SayKeys.FailedNotCaught, []) });
        feed.Heard(Speech(7, "open no bad"), [], "Word", acts: true);
        Assert.Equal(("Did nothing", true), (list.All[0].Did, list.All[0].Unsure));
    }

    public static TheoryData<IntentAction, string, string?, string> Actions => new()
    {
        { IntentAction.OpenApp, """{"app":"visual studio code"}""", null, "Opened Visual studio code" },
        { IntentAction.SwitchApp, """{"app":"Outlook"}""", null, "Switched to Outlook" },
        { IntentAction.Open, """{"web":"cheap flights to delhi","new_tab":true,"app":"chrome"}""", null, "Searched the web" },
        { IntentAction.Open, """{"web":"github.com","new_tab":false}""", null, "Went to github.com" },
        { IntentAction.Invoke, "{}", "Send", "Clicked Send" },
        { IntentAction.ClickNumber, """{"number":5}""", null, "Clicked number 5" },
        { IntentAction.PressKeys, """{"keys":["ctrl","s"]}""", null, "Pressed Ctrl+S" },
        { IntentAction.Scroll, """{"direction":"down"}""", null, "Scrolled down" },
        { IntentAction.TypeText, """{"text":"One."}""", null, "Typed 1 word in Notepad" },
        { IntentAction.TypeText, """{"text":"- a b\nc"}""", null, "Typed 3 words in Notepad" },
        { IntentAction.Format, """{"style":"bold","scope":"that"}""", null, "Made it bold" },
        { IntentAction.Format, """{"style":"italic","scope":"off"}""", null, "Turned italic off" },
        { IntentAction.Format, """{"style":"heading_2","scope":"paragraph"}""", null, "Made it a heading 2" },
        { IntentAction.ShowNumbers, """{"state":"off"}""", null, "Took the numbers away" },
        { IntentAction.SetMode, """{"mode":"sleep"}""", null, "Paused" },
        { IntentAction.SystemSet, """{"property":"dark_mode","value":true}""", null, "Changed the dark mode" },
        { IntentAction.Undo, "{}", null, "Undid the last change" },
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public void Each_action_is_said_in_plain_words(IntentAction action, string args, string? target, string words)
    {
        var intent = Intent(1, action, JsonNode.Parse(args)!.AsObject(), target is null ? null : new IntentTarget("c1", target, "Button", "Mail"));
        Assert.Equal(words, ActivityWords.Of([(intent, Result(intent))], "Notepad"));
    }

    /// <summary>No action falls back to the contract's own word, such as "Close_window".</summary>
    [Fact]
    public void Every_action_has_words()
    {
        foreach (var action in Enum.GetValues<IntentAction>().Where(a => a != IntentAction.None))
        {
            var intent = Intent(1, action, new() { ["app"] = "word", ["text"] = "a", ["number"] = 1, ["keys"] = new JsonArray("enter"), ["style"] = "bold", ["scope"] = "that", ["property"] = "volume" }, new IntentTarget("c1", "Send", "Button", "Mail"));
            var did = ActivityWords.Of([(intent, Result(intent))], "Notepad");
            Assert.DoesNotContain('_', did);
            Assert.NotEqual(BarFeed.Title(intent), action is IntentAction.Cut ? "" : did); // it is over
            Assert.StartsWith("Couldn’t ", ActivityWords.Of([(intent, Result(intent, ActionStatus.Failed))], "Notepad"));
        }
    }

    [Fact]
    public void Many_steps_are_counted()
    {
        var steps = Enumerable.Range(1, 5).Select(i => Intent(i, IntentAction.Invoke, [], new IntentTarget("c1", $"B{i}", "Button", "Mail"))).Select(i => (i, Result(i))).ToList();
        Assert.Equal("Clicked B1, clicked B2, clicked B3, and 2 more", ActivityWords.Of(steps, "Mail"));
    }

    // ---- made up --------------------------------------------------------------------------------------

    // Something that looks for viruses can have a new file open for a moment.
    private string[] Lines() => UserFile.Patiently(() => File.ReadAllLines(File_));

    private string Text() => UserFile.Patiently(() => File.ReadAllText(File_));

    private (ActivityFeed, ActivityList) Feed()
    {
        var list = new ActivityList(null, _clock);
        return (new ActivityFeed(list, _clock), list);
    }

    private ActivityEntry Entry(string id, string did = "Did nothing", string heard = "um", string? text = null) => new(id, _clock.GetLocalNow(), did, heard, Text: text);

    private static SpeechResult Speech(int id, string text) => new()
    {
        TMs = 1000, UtteranceId = id, Text = text, Confidence = 0.97, Words = [], Activation = Activation.PushToTalk, EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "typed",
    };

    private static Intent Intent(int id, IntentAction action, JsonObject args, IntentTarget? target = null) => new()
    {
        TMs = 0, IntentId = id, UtteranceId = 7, SnapshotId = 1, Source = IntentSource.Speech, Kind = IntentKind.Command, Action = action, Target = target, Args = args, Confidence = 1, TStartMs = 0, TEndMs = 0,
    };

    private static ActionResult Result(Intent intent, ActionStatus status = ActionStatus.Done) => new()
    {
        TMs = 0, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = 1, Action = intent.Action, Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 0, VerifyMs = 0,
    };

    /// <summary>A clock that is moved by hand, with the one timer that the list has.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly List<Action> _timers = [];

        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Tick() => _timers.ToList().ForEach(t => t());

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var tick = () => callback(state);
            _timers.Add(tick);
            return new Timer(() => _timers.Remove(tick));
        }

        /// <summary>It really ends: a list that was closed must not go on deleting old lines from the file of the next one.</summary>
        private sealed class Timer(Action end) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => end();

            public ValueTask DisposeAsync()
            {
                end();
                return ValueTask.CompletedTask;
            }
        }
    }
}
