using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>
/// The practice run of 10 Dec 2026, the console's side: the right console guarded (gap 2), "what
/// can I say" and the other dropped commands said out loud (gaps 1 and 3), and logs a run can be
/// told apart by (gap 10).
/// </summary>
[Collection(EngineTests.LogSessionTests)]
public class PracticeRunTests
{
    private static readonly TimeSpan Now = TimeSpan.FromSeconds(100);

    // ---- Gap 2: which window is this console's ------------------------------------------------

    private static TopWindow Window(nint handle, int pid, string process) => new(handle, pid, process, process, "Chrome_WidgetWin_1");

    [Fact]
    public void In_a_vs_code_terminal_the_whole_vs_code_process_is_guarded_not_the_window_in_front()
    {
        // voice (100) <- dotnet run (90) <- pwsh (80) <- Code pty host (70, no window) <- Code (60) <- explorer (10)
        var start = new OwnConsole.Snapshot(ConsoleWindow: 0x99, ConsoleVisible: false, Ancestors: [100, 90, 80, 70, 60, 10]);
        var windows = new[] { Window(0x500, 50, "claude"), Window(0x600, 60, "Code"), Window(0x601, 60, "Code"), Window(0x10, 10, "explorer") };

        var guard = OwnConsole.Resolve(start, windows);

        Assert.Equal(60, guard.HostProcessId);
        Assert.Equal("Code (process 60)", guard.Description);
        Assert.True(guard.Owns(0x600, 60));
        Assert.True(guard.Owns(0x601, 60)); // the editor too: dictation must not land in VS Code's own window
        Assert.False(guard.Owns(0x500, 50)); // Claude in front at model-load time is not the console any more
        Assert.False(guard.Owns(0x10, 10)); // the walk stops at the first window owner
    }

    [Fact]
    public void A_classic_console_guards_its_own_window_only()
    {
        var start = new OwnConsole.Snapshot(ConsoleWindow: 0x77, ConsoleVisible: true, Ancestors: [100, 10]);

        var guard = OwnConsole.Resolve(start, [Window(0x10, 10, "explorer")]);

        Assert.Equal(0x77, guard.ConsoleWindow);
        Assert.True(guard.Owns(0x77, 123));
        Assert.False(guard.Owns(0x10, 10));
    }

    [Fact]
    public void Windows_Terminal_is_found_where_it_only_shows_a_console_that_Explorer_started()
    {
        // 28 Dec 2026: PowerShell from the Start menu: voice (100) <- dotnet run (90) <- powershell (80) <- explorer (10), shown by Windows Terminal (70).
        var windows = new[] { Window(0x600, 60, "chrome"), Window(0x700, 70, "WindowsTerminal"), Window(0x10, 10, "explorer") };

        var guard = OwnConsole.Resolve(new OwnConsole.Snapshot(0x99, false, [100, 90, 80, 10], Terminal: 0x700), windows);

        Assert.Equal("WindowsTerminal (process 70)", guard.Description);
        Assert.True(guard.Owns(0x700, 70));
        Assert.False(guard.Owns(0x10, 10));

        // A Windows that does not say whose it is: Explorer is still not it, or no folder window could be used.
        var unknown = OwnConsole.Resolve(new OwnConsole.Snapshot(0x99, false, [100, 90, 80, 10]), windows);
        Assert.StartsWith("not found", unknown.Description);
        Assert.False(unknown.Owns(0x10, 10));
    }

    [Fact]
    public void Only_a_console_leaves_the_words_to_the_window_behind_it()
    {
        Assert.True(OwnConsole.Resolve(new OwnConsole.Snapshot(0x77, true, [100]), []).IsOnlyAConsole);
        Assert.True(OwnConsole.Resolve(new OwnConsole.Snapshot(0x99, false, [100, 70]), [Window(0x700, 70, "WindowsTerminal")]).IsOnlyAConsole);
        Assert.False(OwnConsole.Resolve(new OwnConsole.Snapshot(0x99, false, [100, 60]), [Window(0x600, 60, "Code")]).IsOnlyAConsole); // the words may be for the editor
        Assert.False(OwnConsole.Resolve(new OwnConsole.Snapshot(0, false, [100]), []).IsOnlyAConsole);
    }

    [Theory]
    [InlineData(IntentAction.Scroll, null, true)]
    [InlineData(IntentAction.Invoke, null, true)]
    [InlineData(IntentAction.TypeText, null, true)]
    [InlineData(IntentAction.CloseWindow, null, true)]
    [InlineData(IntentAction.PressKeys, "ctrl+s", true)]
    [InlineData(IntentAction.PressKeys, "win+d", false)]
    [InlineData(IntentAction.PressKeys, "alt+tab", false)]
    [InlineData(IntentAction.SystemSet, null, false)]
    [InlineData(IntentAction.SystemGet, null, false)]
    [InlineData(IntentAction.Open, null, false)] // a settings page
    [InlineData(IntentAction.OpenApp, null, false)]
    [InlineData(IntentAction.Stop, null, false)]
    [InlineData(IntentAction.SetMode, null, false)]
    public void Only_what_acts_on_the_window_in_front_is_refused_on_the_console(IntentAction action, string? keys, bool acts)
    {
        var args = new JsonObject();
        if (keys is not null) args["keys"] = new JsonArray([.. keys.Split('+').Select(k => (JsonNode)k)]);
        Assert.Equal(acts, VoiceSession.ActsOnForeground(action, args));
    }

    [Theory]
    // In VS Code, where most of what is said is for the editor around the terminal.
    [InlineData(IntentAction.MinimizeWindow, null, false, true, null)]
    [InlineData(IntentAction.ShowNumbers, null, false, true, null)]
    [InlineData(IntentAction.Invoke, null, false, true, null)]
    [InlineData(IntentAction.Scroll, null, false, true, null)]
    [InlineData(IntentAction.TypeText, null, false, false, null)]
    [InlineData(IntentAction.TypeText, null, false, true, "the cursor is in the terminal")]
    [InlineData(IntentAction.PressKeys, "ctrl+c", false, true, "the cursor is in the terminal")] // would end this app
    [InlineData(IntentAction.PressKeys, "ctrl+s", false, false, null)]
    [InlineData(IntentAction.CloseWindow, null, false, false, "voice control runs in that window")]
    [InlineData(IntentAction.PressKeys, "alt+f4", false, false, "voice control runs in that window")]
    // In a console of its own.
    [InlineData(IntentAction.MinimizeWindow, null, true, true, null)]
    [InlineData(IntentAction.CloseWindow, null, true, true, "voice control runs in that window")]
    [InlineData(IntentAction.TypeText, null, true, false, "Switch to the app first")]
    [InlineData(IntentAction.ShowNumbers, null, true, true, "Switch to the app first")]
    [InlineData(IntentAction.SystemSet, null, true, true, null)]
    public void What_would_end_the_app_or_type_into_it_is_refused_and_nothing_else(IntentAction action, string? keys, bool onlyAConsole, bool cursorInTerminal, string? why)
    {
        var args = new JsonObject();
        if (keys is not null) args["keys"] = new JsonArray([.. keys.Split('+').Select(k => (JsonNode)k)]);
        var line = VoiceSession.WhyNotOnConsole(Make(IntentKind.Command, action, args), onlyAConsole, () => cursorInTerminal);
        if (why is null) Assert.Null(line);
        else Assert.Contains(why, line);
    }

    [Theory]
    [InlineData("Terminal 1, powershell", FieldKind.Code, true)]
    [InlineData("Program.cs, Editor Group 1", FieldKind.Code, false)]
    [InlineData("Message input", FieldKind.Code, false)]
    [InlineData("", FieldKind.Code, true)]                  // no telling
    [InlineData("Command", FieldKind.Terminal, true)]
    [InlineData(null, FieldKind.Code, true)]
    public void The_terminal_is_told_from_the_editor_by_its_name(string? name, FieldKind kind, bool terminal) =>
        Assert.Equal(terminal, OwnConsole.CursorInTerminal(name is null ? null : new FocusedField(name, "Edit", kind, false)));

    [Fact]
    public void A_search_is_for_the_window_in_front_unless_it_opens_the_browser_itself()
    {
        Assert.True(VoiceSession.ActsOnForeground(IntentAction.Open, new JsonObject { ["web"] = "weather in pune" }));
        // "Open youtube" right after the start, with the app's own console in front.
        var opens = Make(IntentKind.Command, IntentAction.Open, new JsonObject { ["web"] = "youtube.com", ["app"] = "Google Chrome" });
        Assert.False(VoiceSession.ActsOnForeground(opens.Action, opens.Args));
        foreach (var onlyAConsole in new[] { true, false }) Assert.Null(VoiceSession.WhyNotOnConsole(opens, onlyAConsole, () => true));
    }

    [Fact]
    public void Nothing_found_guards_nothing_and_says_so()
    {
        var guard = OwnConsole.Resolve(new OwnConsole.Snapshot(0, false, [100]), [Window(0x10, 10, "explorer")]);

        Assert.False(guard.Owns(0x10, 10));
        Assert.StartsWith("not found", guard.Description);
    }

    [Fact]
    public void Without_a_console_nothing_is_guarded()
    {
        // An app opened from the Start menu or a folder (23 Dec 2026): app (100) <- explorer (10), which has the folder windows.
        var windows = new[] { Window(0x1000, 100, "Assistant.App"), Window(0x10, 10, "explorer") };
        // With a snapshot, too: Explorer is never taken for the window it runs in (28 Dec 2026).
        Assert.False(OwnConsole.Resolve(new OwnConsole.Snapshot(0, false, [100, 10]), windows, pid => pid == 10 ? "explorer" : "Assistant.App").Owns(0x10, 10));

        var guard = OwnConsole.Resolve(null, windows);

        Assert.All(windows, w => Assert.False(guard.Owns(w.Handle, w.ProcessId)));
        Assert.Equal("nothing: this program has no console", guard.Description);
    }

    [Fact]
    public void Capture_reads_this_process_first()
    {
        var start = OwnConsole.Capture();
        Assert.Equal(Environment.ProcessId, start.Ancestors[0]);
    }

    // ---- Gaps 1 and 3: nothing dropped without a word -----------------------------------------

    private static Intent Make(IntentKind kind, IntentAction action, JsonObject args, double confidence = 0.9) => new()
    {
        TMs = 1000, IntentId = 7, UtteranceId = 3, SnapshotId = 900, Source = IntentSource.Speech, Kind = kind, Action = action,
        Target = null, Args = args, Confidence = confidence, TStartMs = 500, TEndMs = 900,
    };

    private static ModeDecision Decision(string words) => new()
    {
        TMs = 1000, UtteranceId = 3, SnapshotId = 900, Mode = Mode.Command, NormalizedText = words,
        Checks = new ModeChecks(true, ValidInState: true, true, true), DictationStyle = DictationStyle.Clean,
    };

    private static ActionResult Dropped(Intent intent, SayMessage? say) => new()
    {
        TMs = 2000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action,
        Target = null, Status = ActionStatus.Dropped, Verified = null, Method = ExecMethod.None, StateBefore = null, StateAfter = null,
        Error = null, Sensitive = false, Say = say, Undo = null, ExecMs = 0, VerifyMs = 0,
    };

    private static Intent V2(string action) => Make(IntentKind.None, IntentAction.None, new JsonObject
    {
        ["heard"] = "what can i say", ["matched_phrase"] = "what can i say", ["reason"] = "needs_v2_action", ["v2_action"] = action,
    });

    [Fact]
    public void What_can_i_say_opens_his_help_panel()
    {
        var route = Assert.IsType<CommandRoute>(BarFeed.Route(Now, 3, Decision("what can i say"), V2("show_help")));
        Assert.Equal(CommandIds.WhatCanISay, route.Match!.Id);

        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var model = new FeedbackModel();
        feed.Published += e => model.Apply(e, Now);
        feed.Routed(Heard("What can I say?"), [(Decision("what can i say"), V2("show_help"))]);

        Assert.True(model.Snapshot(Now).HelpVisible);
    }

    [Fact]
    public async Task A_command_v1_lacks_says_not_supported_yet_on_the_bar_and_in_the_console()
    {
        var louder = V2("volume_up");
        var say = HeardHint.For(louder);
        Assert.Equal(SayKeys.FailedNotSupportedYet, say!.Key);

        var events = new List<SpeechEvent>();
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        feed.Published += events.Add;
        using var bus = new IntentBus(new Answers(i => Dropped(i, HeardHint.For(i))), new SystemClock());
        feed.Watch(bus);
        await bus.Publish(louder);

        var notice = Assert.Single(events.OfType<UserNotice>());
        Assert.Equal("Not supported yet: volume up.", notice.Text);
        Assert.Contains("Not supported yet: volume up.", BlockLines.Block9And10(Dropped(louder, say)));
    }

    [Fact]
    public async Task A_command_below_the_ask_band_fails_with_didnt_catch_that_and_the_error_earcon()
    {
        var open = Make(IntentKind.Command, IntentAction.OpenApp, new JsonObject { ["matched_phrase"] = "open <app>", ["app"] = "notepad" }, 0.4);
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var model = new FeedbackModel();
        var cues = new List<FeedbackCue>();
        feed.Published += e => cues.AddRange(model.Apply(e, Now));
        using var bus = new IntentBus(new Answers(i => Dropped(i, HeardHint.ForDrop(i, GateReasons.LowConfidence))), new SystemClock());
        feed.Watch(bus);

        await bus.Publish(open);

        Assert.Equal(new ResultView(ResultKind.Failure, BarFeed.NotCaught), model.Snapshot(Now).Result);
        Assert.Contains(cues, c => c.Earcon == Earcon.Error);
    }

    private static SpeechResult Heard(string text) => new()
    {
        TMs = 1000, UtteranceId = 3, Text = text, Confidence = 0.9, Words = [], Activation = Activation.PushToTalk,
        EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "parakeet",
    };

    /// <summary>Blocks 9 and 10 answering with whatever the test says.</summary>
    private sealed class Answers(Func<Intent, ActionResult> answer) : IIntentRunner
    {
        public event Action<ActionResult>? ResultReady;

        public Intent? Pending => null;

        public Task<ActionResult> Run(Intent intent)
        {
            var result = answer(intent);
            ResultReady?.Invoke(result);
            return Task.FromResult(result);
        }

        public Task<ActionResult>? Confirm() => null;

        public ActionResult? Reject() => null;
    }

    // ---- Gap 10: time and session on every line -------------------------------------------------

    [Fact]
    public void Both_logs_carry_the_wall_clock_time_and_this_runs_session()
    {
        var entry = VoiceLog.Entry(Heard("open notepad"), [], [], new UtteranceTimes(), logWords: false, refused: ["close_window: would act on this console (Code (process 60))"]);

        Assert.Equal(LogSession.Id, entry["session"]!.GetValue<string>());
        var time = DateTimeOffset.Parse(entry["time"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True((DateTimeOffset.Now - time).Duration() < TimeSpan.FromMinutes(1));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}[+-]\d\d:\d\d$", entry["time"]!.GetValue<string>());
        Assert.Matches(@"^\d{8}-\d{6}-[0-9a-f]{4}$", LogSession.Id);
        Assert.Equal("close_window: would act on this console (Code (process 60))", entry["refused"]![0]!.GetValue<string>());
        Assert.Null(entry["text"]); // still no words

        var path = Path.Combine(Path.GetTempPath(), $"act-log-{Guid.NewGuid():N}.jsonl");
        try
        {
            new ActLog(path).Write(Dropped(Make(IntentKind.Command, IntentAction.OpenApp, []), null), null, []);
            var line = JsonNode.Parse(File.ReadAllLines(path).Single())!;
            Assert.Equal(LogSession.Id, line["session"]!.GetValue<string>());
            Assert.NotNull(line["time"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Every_start_of_the_engine_is_a_run_of_its_own()
    {
        // 23 Dec 2026: the engine can start again in the same program, and then t_ms and the ids start at the beginning too.
        string Session() => VoiceLog.Entry(Heard("open notepad"), [], [], new UtteranceTimes(), logWords: false)["session"]!.GetValue<string>();
        var first = Session();
        Assert.Equal(first, Session());
        LogSession.Begin();
        Assert.NotEqual(first, Session());
        Assert.Matches(@"^\d{8}-\d{6}-[0-9a-f]{4}$", Session());
    }

    [Fact]
    public void The_time_keeps_its_offset()
    {
        var time = new DateTimeOffset(2026, 12, 10, 10, 38, 12, 345, TimeSpan.FromHours(5.5));
        Assert.Equal("2026-12-10T10:38:12.345+05:30", LogSession.Format(time));
    }
}
