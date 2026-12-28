using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Vision;
using Assistant.Voice.Tests.Support;

namespace Assistant.Voice.Tests;

/// <summary>Fixes 1, step 2 (24 Dec 2026): "pointer off" and the other words for the camera and the pointer.</summary>
public sealed class CameraWordsTests
{
    private static readonly VisionPhrases Phrases = VisionPhrases.Load();
    private static readonly UnderstandData Data = UnderstandData.Load();

    private static CameraWords.Heard? Of(string text, bool isOn = true, Mode? mode = Mode.Command, bool isCommand = false) =>
        CameraWords.Of(text, Phrases, _ => isOn, mode, () => isCommand);

    [Theory]
    [InlineData("Pointer off.", VisionCommand.PointerOff)]
    [InlineData("Stop pointing.", VisionCommand.PointerOff)]
    [InlineData("Use the mouse, please.", VisionCommand.PointerOff)]
    [InlineData("Start pointing.", VisionCommand.PointerOn)]
    [InlineData("Camera on.", VisionCommand.CameraOn)]
    public void The_words_themselves_always_count(string said, VisionCommand command)
    {
        Assert.Equal(new CameraWords.Heard(command, false), Of(said, isOn: false));
        Assert.Equal(new CameraWords.Heard(command, false), Of(said, mode: Mode.Dictation));
        // Also without a camera: then the user is told that it is off.
        Assert.Equal(new CameraWords.Heard(command, false), CameraWords.Of(said, Phrases, null, Mode.Command, () => false));
    }

    [Theory]
    [InlineData("Pointer of.")]
    [InlineData("Point off.")]
    [InlineData("Pointed off.")]
    public void Nearly_right_words_turn_the_pointer_off_while_it_is_on(string heard)
    {
        Assert.Equal(new CameraWords.Heard(VisionCommand.PointerOff, true), Of(heard));
        // Off already: most likely it was "pointer on". It is not turned on by a guess, and the bar says the words for it (27 Dec 2026).
        Assert.Equal(new CameraWords.Heard(VisionCommand.PointerOff, true, IsOff: true), Of(heard, isOn: false));
        Assert.Null(Of(heard, isCommand: true));
        Assert.Null(Of(heard, mode: Mode.Sleep));
        Assert.Null(CameraWords.Of(heard, Phrases, null, Mode.Command, () => false));
        // Only as the whole sentence.
        Assert.Null(Of($"The {heard}"));
        Assert.Null(Of($"{heard.TrimEnd('.')} view."));
    }

    /// <summary>27 Dec 2026, 16:49:17: "camera of" at 0.36 turned the camera off, for more than six minutes.</summary>
    [Theory]
    [InlineData(VisionCommand.CameraOff, true, 0.361, "Ask")]
    [InlineData(VisionCommand.CameraOff, true, 0.847, "DoIt")]
    [InlineData(VisionCommand.CameraOff, true, 0.2, "Nothing")]
    [InlineData(VisionCommand.CameraOff, false, 0.5, "DoIt")] // in exactly these words
    [InlineData(VisionCommand.CameraOff, false, 0.4, "Ask")]
    [InlineData(VisionCommand.GesturesOff, true, 0.55, "Ask")]
    [InlineData(VisionCommand.PointerOff, true, 0.566, "DoIt")] // 16:48:23, and it was meant
    [InlineData(VisionCommand.PointerOff, true, 0.4, "Ask")]
    [InlineData(VisionCommand.PointerOff, false, 0.35, "DoIt")]
    [InlineData(VisionCommand.CameraOn, false, 0.35, "DoIt")]
    public void What_is_not_clear_asks_first(VisionCommand command, bool near, double confidence, string then) =>
        Assert.Equal(then, CameraWords.WhatThen(new CameraWords.Heard(command, near), confidence, 0.60).ToString());

    [Fact]
    public void The_question_is_one_for_block_9_in_plain_words()
    {
        var intent = CameraWords.Ask(Fixtures.Speech("Camera of.", 0.36), VisionCommand.CameraOff, 7, 900, 5000);
        ContractSchema.AssertValid(intent);
        Assert.Equal(new Assistant.Act.Safety.GateVerdict(Assistant.Act.Safety.GateDecision.Ask, Assistant.Act.Safety.GateReasons.Confidence), new Assistant.Act.Safety.SafetyGate().Judge(intent));
        foreach (var off in VisionPhrases.TurnOff)
        {
            Assert.Equal(CameraWords.Title(VisionPhrases.Wire(off)), BarFeed.Title(CameraWords.Ask(Fixtures.Speech("x", 0.4), off, 7, 900, 5000)));
            // What the bar says to say is really a command.
            var words = CameraWords.SayInstead(off);
            var say = words[(words.IndexOf('“') + 1)..words.IndexOf('”')];
            Assert.Equal(VisionPhrases.Wire(off).Replace("_off", "_on", StringComparison.Ordinal), VisionPhrases.Wire(Phrases.Match(say)!.Value));
        }
        Assert.Equal(4, VisionPhrases.TurnOff.Select(o => CameraWords.Title(VisionPhrases.Wire(o))).Distinct().Count());
        Assert.Equal(4, VisionPhrases.TurnOff.Select(o => CameraWords.Did(VisionPhrases.Wire(o))).Distinct().Count());
    }

    [Fact]
    public void Nothing_is_ever_turned_on_by_words_that_are_nearly_right()
    {
        Assert.All(Phrases.NearMatches, near => Assert.EndsWith("_off", VisionPhrases.Wire(near.Value)));
        Assert.All(VisionPhrases.TurnOff, off => Assert.Contains(off, Phrases.NearMatches.Values));
        Assert.Null(Of("Camera own."));
        const string all = "voice_commands:\n  camera_on: [a]\n  camera_off: [b]\n  gestures_on: [c]\n  gestures_off: [d]\n  pointer_on: [e]\n  pointer_off: [f]\n  recenter: [g]\n  calibrate: [h]\n  dwell_on: [i]\n  dwell_off: [j]\n";
        Assert.Equal(VisionCommand.PointerOff, VisionPhrases.Parse(all + "near_matches:\n  pointer_off: [x]\n").MatchNear("X."));
        foreach (var wrong in (string[])["camera_on: [x]", "calibrate: [x]", "pointer_off: [e]", "pointer_off: [x, x]", "pointer_of: [x]", "pointer_off: [\"\"]"])
            Assert.Throws<InvalidDataException>(() => VisionPhrases.Parse(all + "near_matches:\n  " + wrong + "\n"));
    }

    [Fact]
    public void No_near_match_is_a_command_or_the_beginning_of_one()
    {
        var commands = Data.Commands.Commands.SelectMany(c => c.Patterns).Select(p => VisionPhrases.Normalize(p.Text)).ToHashSet();
        Assert.All(Phrases.NearMatches.Keys, near => Assert.DoesNotContain(near, commands));
        Assert.Empty(Phrases.NearMatches.Keys.Intersect(DeixisGrammar.Load().Phrases()));
    }

    /// <summary>What the speech model is given: until now it was never told these words.</summary>
    [Fact]
    public void The_speech_model_gets_the_words_only_for_commands_and_only_when_they_are_on()
    {
        string[] gestures = ["pointer off", "click this"];
        List<string> before = [.. CommandPhrases.Hotwords(Data.Commands, Mode.Command), .. Block4Phrases.Folders];
        Assert.Equal(before, Block4Phrases.For(Data, Mode.Command));
        Assert.Equal([.. before, "pointer off", "click this"], Block4Phrases.For(Data, Mode.Command, gestures: gestures));
        foreach (var mode in (Mode[])[Mode.Dictation, Mode.Sleep, Mode.Spelling])
            Assert.Equal(Block4Phrases.For(Data, mode), Block4Phrases.For(Data, mode, gestures: gestures));
    }

    [Theory]
    [InlineData(GestureMode.All, true, true, true)]
    [InlineData(GestureMode.All, false, true, false)]
    [InlineData(GestureMode.Mouse, true, false, true)]
    [InlineData(GestureMode.Mouse, false, false, false)]
    public async Task The_camera_s_words_go_with_the_camera_and_the_pointing_ones_with_pointing(GestureMode mode, bool pointing, bool camera, bool click)
    {
        await using var lane = new VisionLane(new GestureFlag(mode, false) { Choices = new LaneChoices(pointing) }, GestureConfig.Default, new VisionLog("", "test"),
            new SystemClock(), () => 0, (_, _) => { }) { NoCamera = true };
        var words = lane.PhrasesToHear(Phrases).ToList();
        Assert.Equal(camera, words.Contains("pointer off") && words.Contains("stop pointing"));
        Assert.Equal(click, words.Contains("click this") && words.Contains("scroll here"));
        Assert.DoesNotContain("pointer of", words);
        // Given "pointer on", the speech model hears that for "pointer off", too.
        Assert.DoesNotContain(words, w => w.Split(' ').Contains("on"));
        // The switch counts at once.
        lane.Use(new LaneChoices(!pointing));
        Assert.Equal(!click, lane.PhrasesToHear(Phrases).Contains("click this"));
    }

    [Fact]
    public void On_is_what_does_something_now()
    {
        var state = new VisionState(new GestureFlag(GestureMode.All, false), GestureConfig.Default);
        Assert.Equal((true, true, true, false), Now());
        state.Apply(VisionCommand.PointerOff);
        state.Apply(VisionCommand.DwellOn);
        Assert.Equal((true, true, false, true), Now());
        state.Apply(VisionCommand.CameraOff);
        Assert.Equal((false, false, false, false), Now());
        Assert.False(state.IsOn(VisionCommand.CameraOn));

        (bool Camera, bool Gestures, bool Pointer, bool Dwell) Now() =>
            (state.IsOn(VisionCommand.CameraOff), state.IsOn(VisionCommand.GesturesOff), state.IsOn(VisionCommand.PointerOff), state.IsOn(VisionCommand.DwellOff));
    }
}
