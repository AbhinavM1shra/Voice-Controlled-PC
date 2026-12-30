using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Voice.Tests.Support;
using VoicePc.Feedback;
using VoicePc.Routing;
using RecognitionMode = global::VoicePc.RecognitionMode;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 11 in Assistant.Voice with the partner's bar library: what its buttons send on Block 8,
/// the mode it shows, and its "what can I say" panel built from Part 2's grammar.
/// </summary>
public class Block11BarTests
{
    private static readonly TimeSpan Now = TimeSpan.FromSeconds(100);

    private static UnderstandData Data { get; } = UnderstandData.Load();

    [Theory]
    [InlineData(IntentAction.Stop, null)]
    [InlineData(IntentAction.SetMode, "command")]
    public void A_button_press_is_a_valid_pointer_intent(IntentAction action, string? mode)
    {
        var args = mode is null ? new JsonObject() : new JsonObject { ["mode"] = mode };

        var intent = VoiceSession.Pressed(action, args, lastUtteranceId: 4, snapshotId: 12, nowMs: 5000);

        Assert.Equal(IntentSource.Pointer, intent.Source);
        Assert.Equal(0, intent.IntentId); // Block 8 stamps it
        Assert.Equal(4, intent.UtteranceId);
        ContractSchema.AssertValid(intent with { IntentId = 31 });
    }

    [Fact]
    public void A_button_pressed_before_anything_was_said_is_still_valid()
    {
        var intent = VoiceSession.Pressed(IntentAction.Stop, [], lastUtteranceId: 0, snapshotId: 0, nowMs: 5000);

        Assert.Equal(1, intent.UtteranceId);
        Assert.Equal(1, intent.SnapshotId);
        ContractSchema.AssertValid(intent with { IntentId = 1 });
    }

    [Theory]
    [InlineData(ControlAction.CommandMode, "command")]
    [InlineData(ControlAction.DictationMode, "dictation")]
    [InlineData(ControlAction.AutoMode, "default")]
    [InlineData(ControlAction.Wake, "listening")]
    [InlineData(ControlAction.Stop, null)]
    [InlineData(ControlAction.SpellingMode, null)]
    public void Mode_buttons_are_the_spoken_set_mode_args(ControlAction action, string? mode) =>
        Assert.Equal(mode, VoiceSession.ModeArg(action));

    [Fact]
    public void Every_mode_button_arg_is_one_the_grammar_says()
    {
        var spoken = Data.Commands.Commands.Where(c => c.Action == IntentAction.SetMode)
            .Select(c => c.Args["mode"]?.GetValue<string>()).OfType<string>().ToHashSet();

        foreach (var action in Enum.GetValues<ControlAction>())
        {
            if (VoiceSession.ModeArg(action) is { } mode) Assert.Contains(mode, spoken);
        }
    }

    [Theory]
    [InlineData(Mode.Dictation, false, RecognitionMode.Dictation)]
    [InlineData(Mode.Command, true, RecognitionMode.Command)]
    [InlineData(Mode.Sleep, false, RecognitionMode.Sleep)]
    public void The_bar_shows_Part_2s_mode(Mode mode, bool chosen, RecognitionMode shown)
    {
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var model = new FeedbackModel();
        feed.Published += e => model.Apply(e, Now);

        feed.ModeChanged(Mode.Command, chosen: false); // the bar's first mode
        feed.ModeChanged(mode, chosen);

        Assert.Equal(shown, model.Snapshot(Now).Mode);
    }

    /// <summary>Without "Start by itself in a text box" only the user changes the mode, so the bar's tip must not say that it follows focus.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_bar_says_that_the_mode_follows_focus_only_when_it_does(bool follows)
    {
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50))) { FollowsFocus = follows };
        var model = new FeedbackModel(followsFocus: follows);
        var said = new List<string?>();
        feed.Published += e => said.AddRange(model.Apply(e, Now).Select(c => c.Announcement));

        feed.ModeChanged(Mode.Command, chosen: false);
        Assert.Equal((RecognitionMode.Command, follows), (model.Snapshot(Now).Mode, model.Snapshot(Now).FollowsFocus));
        feed.ModeChanged(Mode.Dictation, chosen: true); // "dictation mode": it stays, either way
        Assert.False(model.Snapshot(Now).FollowsFocus);
        Assert.Equal(["Dictation mode"], said);
        // "Default mode", or a click on the bar's mode. It is news for a screen reader when it was the user, and not a text box.
        feed.ModeChanged(Mode.Command, chosen: false);
        Assert.Equal((RecognitionMode.Command, follows), (model.Snapshot(Now).Mode, model.Snapshot(Now).FollowsFocus));
        Assert.Equal(follows ? ["Dictation mode"] : ["Dictation mode", "Command mode"], said);
    }

    [Fact]
    public void Only_the_app_tells_the_bar_that_the_mode_is_fixed()
    {
        Assert.True(Follows(null, null)); // the console, as always
        Assert.False(Follows(false, null));
        Assert.True(Follows(true, null));
        Assert.False(Follows(true, new FeatureChoices(Dictation: false))); // then no text box starts it

        static bool Follows(bool? startsInTextBoxes, FeatureChoices? features)
        {
            var options = VoiceOptions.Parse([]) with { Dictation = startsInTextBoxes is { } starts ? new DictationChoices(true, false, false, true) { StartsInTextBoxes = starts } : null, Features = features };
            var data = options.Dictation?.In(Data) ?? Data;
            return BarFeed.SaysItFollows(options, features?.In(data) ?? data);
        }
    }

    [Fact]
    public void A_refused_action_is_a_warning_on_the_bar()
    {
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var model = new FeedbackModel();
        feed.Published += e => model.Apply(e, Now);

        feed.Warn(3, "Not run: it would act on the voice console. Switch to the app first.");

        var hint = model.Snapshot(Now).Hint;
        Assert.NotNull(hint);
        Assert.Equal(VoicePc.Execution.NoticeKind.Warning, hint.Kind);
    }

    [Fact]
    public void Help_in_command_mode_lists_the_grammar_by_group()
    {
        var sections = BarHelp.Sections(Data.Commands, Mode.Command);

        Assert.Equal("Apps and windows", sections[0].Title);
        Assert.Contains(sections[0].Items, i => i.Phrase == "open <app>  ·  launch <app>");
        Assert.Contains(sections.SelectMany(s => s.Items), i => i.Phrase == "back"); // a short form: command mode only
        Assert.Equal("Tips", sections[^1].Title);
    }

    [Fact]
    public void Help_groups_the_issue_5_commands()
    {
        var sections = BarHelp.Sections(Data.Commands, Mode.Command);
        string[] Phrases(string title) => [.. sections.Single(s => s.Title == title).Items.Select(i => i.Phrase)];

        Assert.Contains(Phrases("Numbers and keys"), p => p.StartsWith("press <keys>", StringComparison.Ordinal)); // and "hit <keys>" since 9 Dec
        Assert.Contains("<number>", Phrases("Numbers and keys")); // a bare number runs now
        Assert.Contains(Phrases("Apps and windows"), p => p.StartsWith("maximise", StringComparison.Ordinal));
        Assert.Contains(Phrases("Editing"), p => p.StartsWith("redo", StringComparison.Ordinal));
        Assert.Contains(Phrases("Formatting"), p => p.StartsWith("bold that", StringComparison.Ordinal));
        Assert.DoesNotContain(sections, s => s.Title == "More");
    }

    [Fact]
    public void Help_lists_the_grid_and_says_how_numbers_and_the_grid_work()
    {
        var sections = BarHelp.Sections(Data.Commands, Mode.Command);
        var numbers = sections.Single(s => s.Title == "Numbers and keys").Items.Select(i => i.Phrase).ToList();

        Assert.Contains(numbers, p => p.StartsWith("show grid", StringComparison.Ordinal));
        Assert.Contains(numbers, p => p.StartsWith("hide grid", StringComparison.Ordinal));
        var tips = sections[^1].Items.Select(i => i.Phrase).ToList();
        Assert.Contains(tips, p => p.StartsWith("show numbers", StringComparison.Ordinal));
        Assert.Contains(tips, p => p.StartsWith("show grid", StringComparison.Ordinal));
        Assert.Contains(tips, p => p.StartsWith("google", StringComparison.Ordinal));
    }

    [Fact]
    public void Help_lists_each_runnable_command_once()
    {
        var phrases = BarHelp.Sections(Data.Commands, Mode.Command).SkipLast(1).SelectMany(s => s.Items).Select(i => i.Phrase).ToList();
        var runnable = Data.Commands.LiveIn(Understand.Config.RouterMode.Normal).Where(c => !c.Hidden && c.Action is not (IntentAction.None or IntentAction.ShowChanges or IntentAction.CaptionsToggle or IntentAction.Restore)).ToList(); // the last three do nothing yet

        Assert.Equal(runnable.Count, phrases.Count);
        Assert.Equal(phrases.Count, phrases.Distinct().Count());
        Assert.Contains("louder", phrases);
        Assert.DoesNotContain(phrases, p => p.Contains("two numbers", StringComparison.Ordinal)); // understood, not taught
        Assert.DoesNotContain(phrases, p => p.StartsWith("click that", StringComparison.Ordinal) || p.EndsWith("click here", StringComparison.Ordinal)); // nothing runs yet
    }

    [Fact]
    public void Help_while_dictating_leaves_out_the_short_forms_and_says_how_to_be_heard()
    {
        var sections = BarHelp.Sections(Data.Commands, RecognitionMode.Dictation);
        var phrases = sections.SelectMany(s => s.Items).Select(i => i.Phrase).ToList();

        Assert.DoesNotContain("back", phrases);
        Assert.Contains("open <app>  ·  launch <app>", phrases);
        Assert.Contains("A command on its own", phrases);
    }

    /// <summary>The app's switch "Start by itself in a text box": the tips say what is true for it. The console has no such switch, and its tips stay.</summary>
    [Theory]
    [InlineData(null, false, "Type what you say, even outside a text field.", "Dictation mode: you are in a text field.", "Every phrase is a command until focus moves.")]
    [InlineData(true, true, "Type what you say, even outside a text field.", "Dictation mode: you are in a text field.", "Every phrase is a command until focus moves.")]
    [InlineData(false, false, "Types what you say, until you say “command mode”.", "Dictation mode: until you say “command mode”.", "Every phrase is a command again.")]
    public void Help_says_how_dictation_starts(bool? startsInTextBoxes, bool offersTextBox, string start, string typing, string back)
    {
        var commands = Tips(Mode.Command);
        Assert.Equal(start, commands["dictation mode"]);
        Assert.Equal(offersTextBox, commands.ContainsKey("Talk in a text box"));
        var dictating = Tips(Mode.Dictation);
        Assert.Equal((typing, back), (dictating["Anything else is typed"], dictating["command mode"]));
        // Dictation is off in Features: neither is offered.
        Assert.DoesNotContain(Tips(Mode.Command, dictation: false).Keys, p => p is "dictation mode" or "Talk in a text box");

        Dictionary<string, string?> Tips(Mode mode, bool dictation = true) =>
            BarHelp.Sections(Data.Commands, mode, dictation, startsInTextBoxes).Single(s => s.Title == "Tips").Items.ToDictionary(i => i.Phrase, i => i.Note);
    }

    /// <summary>27 Dec 2026: the pointer was at the edge, and nobody knew "recenter".</summary>
    [Fact]
    public void The_camera_s_words_are_in_the_list_when_it_is_used()
    {
        string All(bool camera, bool points) => string.Join('\n', BarHelp.Sections(Data.Commands, Mode.Command, camera: camera, points: points).SelectMany(s => s.Items).Select(i => i.Phrase));
        Assert.DoesNotContain("recenter", All(false, false));
        Assert.DoesNotContain("recenter", All(true, false));
        Assert.Contains("recenter", All(true, true));
        // All of them are really understood.
        var phrases = Assistant.Vision.VisionPhrases.Load();
        var listed = BarHelp.Sections(Data.Commands, Mode.Command, camera: true, points: true).Single(s => s.Title == "Camera and pointer").Items.SelectMany(i => i.Phrase.Split("  ·  "));
        Assert.All(listed, p => Assert.NotNull(phrases.Match(p)));
    }

    [Fact]
    public void Help_while_asleep_is_how_to_wake()
    {
        var phrases = BarHelp.Sections(Data.Commands, Mode.Sleep).SelectMany(s => s.Items).Select(i => i.Phrase).ToList();

        Assert.Contains(phrases, p => p.Contains("wake up", StringComparison.Ordinal));
        Assert.DoesNotContain(phrases, p => p.StartsWith("open", StringComparison.Ordinal));
    }
}
