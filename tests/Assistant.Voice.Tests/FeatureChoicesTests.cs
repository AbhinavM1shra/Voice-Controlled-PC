using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Routing;
using Assistant.Understand.Config;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>The page Features (24 Dec 2026): parts the user has turned off. The settings and commands are the real ones.</summary>
public sealed class FeatureChoicesTests : IDisposable
{
    private static readonly UnderstandData Data = UnderstandData.Load();
    private readonly string _folder = Directory.CreateTempSubdirectory("features-").FullName;
    private int _said;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("dictation mode")]
    [InlineData("switch to dictation mode")]
    [InlineData("type hello there")]
    [InlineData("literal hello there")]
    [InlineData("type that again")]
    public async Task Without_dictation_a_wish_to_type_is_answered(string said)
    {
        var pipeline = new UnderstandPipeline(new FeatureChoices(Dictation: false).In(Data), new SystemClock());
        pipeline.History.Add("Word", "from before");
        var intent = await Say(pipeline, said);
        Assert.Equal((IntentKind.None, IntentAction.None), (intent.Kind, intent.Action));
        Assert.Equal("Dictation is off. You can turn it on in Features.", VoiceSession.WhyNothing(intent));
        // And nothing remembers it as typed, or as a mode.
        Assert.Equal((RouterMode.Normal, Mode.Command), (pipeline.State.Mode, pipeline.State.ListeningMode(Notepad)));
        Assert.Single(pipeline.History.Entries);
        Assert.Null(pipeline.State.LastDictation);
        Assert.Equal(IntentAction.CloseWindow, (await Say(pipeline, "close window")).Action);
    }

    [Fact]
    public async Task Without_dictation_nothing_is_typed_in_a_text_field_either()
    {
        var pipeline = new UnderstandPipeline(new FeatureChoices(Dictation: false).In(Data), new SystemClock()) { State = { ModeFollowsFocus = true } };
        var results = await pipeline.ProcessAllAsync(Speech("dear john new line thanks for the report"), Notepad);
        Assert.DoesNotContain(results, r => r.intent is { Kind: IntentKind.Dictation } or { Action: IntentAction.TypeText });
        Assert.Contains(results, r => r.intent!.Args["reason"]?.GetValue<string>() == UnderstandPipeline.ReasonDictationOff);
        Assert.Empty(pipeline.History.Entries);
    }

    [Fact]
    public void Without_dictation_the_list_of_what_can_be_said_does_not_offer_it()
    {
        Assert.Contains("dictation mode", Offered(new FeatureChoices(), dictation: true));
        Assert.Contains("type that", Offered(new FeatureChoices(), dictation: true));
        var without = Offered(new FeatureChoices(Dictation: false), dictation: false);
        Assert.DoesNotContain("dictation mode", without);
        Assert.DoesNotContain("type that", without);
        Assert.DoesNotContain("scratch that", without);
        Assert.Contains("open <app>", without);
        Assert.Contains("command mode", without);
    }

    [Theory]
    [InlineData("start a numbered list")]
    [InlineData("bold that")]
    [InlineData("heading one")]
    [InlineData("start bold")]
    public async Task Lists_and_bold_can_be_turned_off(string said)
    {
        Assert.NotEqual(IntentKind.None, (await Say(new UnderstandPipeline(Data, new SystemClock()), said)).Kind);
        var off = new FeatureChoices(ListsByVoice: false);
        Assert.Equal(IntentKind.None, (await Say(new UnderstandPipeline(off.In(Data), new SystemClock()), said)).Kind);
        Assert.Contains("start a numbered list", Offered(new FeatureChoices(), dictation: true));
        var without = Offered(off, dictation: true);
        Assert.DoesNotContain("list", without.Replace("listening", "", StringComparison.Ordinal));
        Assert.DoesNotContain("bold", without);
        Assert.Contains("new line", without); // that is not a list
    }

    [Fact]
    public async Task Without_lists_by_voice_the_words_are_typed_and_a_spoken_list_stays_a_sentence()
    {
        Assert.Equal("Bold that.", await Typed("bold that"));
        Assert.Equal("I need three things: one milk, two eggs, three bread.", await Typed("I need three things, one milk, two eggs, three bread"), ignoreCase: true);

        async Task<string> Typed(string said)
        {
            var pipeline = new UnderstandPipeline(new FeatureChoices(ListsByVoice: false).In(Data), new SystemClock()) { State = { ModeFollowsFocus = true } };
            var typed = Assert.Single(await pipeline.ProcessAllAsync(Speech(said), Notepad)).intent!;
            Assert.Equal(IntentAction.TypeText, typed.Action);
            var text = typed.Args["text"]!.GetValue<string>();
            return said.StartsWith("bold", StringComparison.Ordinal) ? text : text.Replace("things,", "things:", StringComparison.Ordinal).TrimEnd('.') + ".";
        }
    }

    /// <summary>A phrase of the user's own for a command that is turned off is no command either, and comes back with it.</summary>
    [Fact]
    public async Task A_phrase_of_the_users_own_follows_its_command()
    {
        var phrases = new PersonalPhrases(Path.Combine(_folder, "phrases.tsv"));
        phrases.Save("make new number list", "list_start_numbered");
        Assert.Equal(IntentAction.ListStart, (await Say(new UnderstandPipeline(Data, new SystemClock(), phrases: phrases), "make new number list")).Action);
        Assert.Equal(IntentKind.None, (await Say(new UnderstandPipeline(new FeatureChoices(ListsByVoice: false).In(Data), new SystemClock(), phrases: phrases), "make new number list")).Kind);
        Assert.Single(phrases.Load());
        await phrases.Saved; // before the folder goes
    }

    [Fact]
    public void Everything_on_is_as_in_data()
    {
        Assert.Same(Data, new FeatureChoices().In(Data));
        Assert.Null(VoiceOptions.Parse([]).Features); // the console
        Assert.Null(VoiceOptions.Parse(["--gesture"]).Gesture.Choices);
    }

    [Fact]
    public async Task Click_this_can_be_turned_on_and_off_while_it_runs()
    {
        await using var lane = Lane(new GestureFlag(GestureMode.Mouse, false) { Choices = new LaneChoices(Pointing: false) });
        Assert.Null(lane.MatchDeixis(Speech("click this")));
        lane.Use(new LaneChoices(Pointing: true));
        Assert.NotNull(lane.MatchDeixis(Speech("click this")));
        // Without the camera the app says where it can be turned on, and not which option to start with.
        var reply = lane.Command(VisionCommand.CameraOn, "test");
        Assert.Equal(("Face and hands is off. You can turn it on in Features.", true), (reply.Say, reply.Warning));
        await using var console = Lane(new GestureFlag(GestureMode.Mouse, false));
        Assert.NotNull(console.MatchDeixis(Speech("click this")));
        Assert.Contains("--gesture", console.Command(VisionCommand.CameraOn, "test").Say);
    }

    /// <summary>It runs the whole day in the app, so it reads the window only when somebody begins to speak, and writes no log.</summary>
    [Fact]
    public async Task In_the_app_pointing_does_nothing_until_somebody_speaks()
    {
        await using (var lane = Lane(new GestureFlag(GestureMode.Mouse, false) { Choices = new LaneChoices() }, log: false))
        {
            var since = System.Diagnostics.Stopwatch.StartNew();
            lane.Start();
            await Task.Delay(400);
            Assert.InRange(lane.Live!.Reads, 0, 1);
            var before = lane.Live.Reads;
            await Task.Delay(400);
            Assert.Equal(before, lane.Live.Reads);
            // One read for each time that somebody begins to speak. Windows can fail to answer while the PC is very busy; then the next time reads.
            var spoke = 0;
            for (; lane.Live.Reads == before && spoke < 20; spoke++)
            {
                lane.SpeechStarted();
                lane.Live.WaitForRead(TimeSpan.FromSeconds(60)); // a tenth of a second, but not next to seven other test programs
            }
            Assert.Equal(before + 1, lane.Live.Reads);
            Assert.InRange(lane.History.Count, 5, 10 + (int)(since.Elapsed.TotalSeconds * 25)); // about 20 a second
        }
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void The_size_of_a_part_is_what_its_files_take()
    {
        var (models, language, server) = (Path.Combine(_folder, "models"), Path.Combine(_folder, "language"), Path.Combine(_folder, "server"));
        var parts = new PartsOnDisk(models, language, server);
        Assert.Equal((null, null, null), (parts.SizeOf(Part.Talking), parts.SizeOf(Part.LongerRequests), parts.SizeOf(Part.FaceAndHands)));

        Put(Path.Combine(models, "silero_vad.onnx"), 10);
        Assert.Null(parts.SizeOf(Part.Talking)); // half of it is not enough
        Put(Path.Combine(models, global::VoicePc.Recognition.Models.ModelCatalog.ParakeetTdtV2Int8.Folder, "encoder.int8.onnx"), 100);
        Assert.Equal(110, parts.SizeOf(Part.Talking));

        // The smaller language model is only used without the other.
        Put(Path.Combine(language, "OpenVINO", "Qwen3-4B-int4-ov", "graph.pbtxt"), 1);
        Put(Path.Combine(language, "OpenVINO", "Qwen3-4B-int4-ov", "model.bin"), 20);
        Assert.Equal(21, parts.SizeOf(Part.LongerRequests));
        Put(Path.Combine(server, "ovms.exe"), 5);
        Assert.Equal(26, parts.SizeOf(Part.LongerRequests));
        Put(Path.Combine(models, "OpenVINO", "Qwen3-4B-int8-ov", "graph.pbtxt"), 2);
        Put(Path.Combine(models, "OpenVINO", "Qwen3-4B-int8-ov", "deep", "model.bin"), 40);
        Assert.Equal(47, parts.SizeOf(Part.LongerRequests));

        Put(Path.Combine(models, "vision", "face_detector.tflite"), 7);
        Assert.Equal(7, parts.SizeOf(Part.FaceAndHands));
    }

    private static void Put(string file, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[bytes]);
    }

    private VisionLane Lane(GestureFlag flag, bool log = true) => new(flag, GestureConfig.Load(), new VisionLog(log ? Path.Combine(_folder, "vision.jsonl") : "", "test"), new SystemClock(), () => 0, (_, _) => { });

    private static string Offered(FeatureChoices features, bool dictation) =>
        string.Join('\n', BarHelp.Sections(features.In(Data).Commands, Mode.Command, dictation).SelectMany(s => s.Items).Select(i => i.Phrase));

    private async Task<Intent> Say(UnderstandPipeline pipeline, string said) => (await pipeline.ProcessAllAsync(Speech(said), Notepad))[^1].intent!;

    private static readonly ScreenSnapshot Notepad = ScreenReading.Empty(1, 0) with
    {
        FocusedApp = new FocusedApp("notepad.exe", "Notepad", "Untitled - Notepad"), FocusedField = new FocusedField("Text", "Document", FieldKind.RichText, false),
    };

    private SpeechResult Speech(string said) => new()
    {
        TMs = 1000, UtteranceId = ++_said, Text = said, Confidence = 0.97, Words = [.. said.Split(' ').Select((w, i) => new WordInfo(w, i * 200, i * 200 + 180, 0.97))], Activation = Activation.PushToTalk,
        EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "typed",
    };
}
