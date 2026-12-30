using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Vision, Week 2 (17 Dec 2026): block 6b is shown the window with each control numbered, and may
/// click by number (click_mark), at a point (click_point), or answer in words (say).
/// </summary>
public class VisionTests
{
    /// <summary>A tool model that reads images; answers each request in turn and keeps what it was sent.</summary>
    private sealed class Seeing(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "OpenVINO/Qwen3.5-4B-int4-ov";
        public bool SupportsTools => true;
        public bool SupportsVision { get; init; } = true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(null);

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    /// <summary>
    /// The Outlook window at [0, 0, 1280, 960] shown at half size; every control with a rect is marked.
    /// click_point is on the shipped scale (0-1000 across the image), as VoiceSession builds it.
    /// </summary>
    private static SlmImage Image(ScreenSnapshot screen, params int[] marks) =>
        new([1, 2, 3], 640, 480, [0, 0, 1280, 960], 0.5, screen.SnapshotId) { Marks = marks, PointScale = Run.Data.Config.Slm.Vision.PointScale };

    /// <summary>The shipped config with slm.vision.fast_click off, so "click ..." goes to the planner (the planner tests).</summary>
    private static readonly UnderstandData NoFast = With(v => v with { FastClick = false });

    private static UnderstandData With(Func<VisionConfig, VisionConfig> change) =>
        Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Vision = change(Run.Data.Config.Slm.Vision) } } };

    private static Run Rig(Seeing assist, Func<ScreenSnapshot, SlmImage?>? look = null, UnderstandData? data = null)
    {
        var run = new Run(assist: assist, data: data ?? NoFast);
        run.Screen.SetFieldFocused(false);
        run.Pipeline.Escalation.Look = (screen, _) => Task.FromResult(look is null ? Image(screen, 1, 2, 3, 4) : look(screen));
        return run;
    }

    // ---- config -------------------------------------------------------------------------------

    [Fact]
    public void The_shipped_config_tries_qwen35_first_and_knows_which_models_read_images()
    {
        var slm = Run.Data.Config.Slm;
        Assert.Equal(["qwen3.5-4b", "qwen3-4b"], slm.ToolModels); // one model by default (17 Dec 2026: two models measured mixed)
        Assert.Equal("qwen3.5-4b", slm.Vision.Model);
        Assert.True(slm.Vision.Enabled);
        Assert.True(slm.Vision.Reads("OpenVINO/Qwen3.5-4B-int4-ov"));
        Assert.True(slm.Vision.Reads("OpenVINO/Qwen3-VL-4B-Instruct-int4-ov"));
        Assert.False(slm.Vision.Reads("OpenVINO/Qwen3-4B-int4-ov"));
        Assert.False(slm.Vision.Reads(null));
        Assert.Equal(1280, slm.Vision.MaxImageWidth);
    }

    [Fact]
    public void The_tool_model_picked_is_the_first_one_served()
    {
        string[] served = ["OpenVINO/Qwen3-4B-int4-ov", "OpenVINO/Qwen3.5-4B-int4-ov"];
        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", OpenAiCompatibleAssist.PickModel(served, "qwen3.5-4b"));
        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", OpenAiCompatibleAssist.PickModel(served, "qwen3-4b"));
        Assert.Null(OpenAiCompatibleAssist.PickModel(["OpenVINO/Qwen3-4B-int4-ov"], "qwen3.5-4b")); // 3-4b is not 3.5-4b
    }

    // ---- the image's coordinates ---------------------------------------------------------------

    [Fact]
    public void A_point_in_image_pixels_maps_back_to_the_screen_with_point_scale_0()
    {
        var image = new SlmImage([], 640, 480, [100, 50, 1280, 960], 0.5, 1);
        Assert.Equal(0, image.PointScale);
        Assert.Equal((300, 250), image.ToScreen(100, 100));          // image pixels
        Assert.Equal((600, 300), image.ToScreen(250, 125));
        Assert.Equal((1124, 530), image.ToScreen(800, 1000 / 2.0));   // past the image's pixels: read as 0-1000 (Qwen3-VL's habit)
        Assert.Null(image.ToScreen(-1, 10));
        Assert.Null(image.ToScreen(1200, 10));
    }

    [Fact]
    public void A_point_on_the_0_1000_scale_maps_across_the_whole_image()
    {
        var image = new SlmImage([], 640, 480, [100, 50, 1280, 960], 0.5, 1) { PointScale = 1000 };
        Assert.Equal((100, 50), image.ToScreen(0, 0));               // top left
        Assert.Equal((1380, 1010), image.ToScreen(1000, 1000));      // bottom right
        Assert.Equal((740, 530), image.ToScreen(500, 500));          // middle
        Assert.Equal((228, 146), image.ToScreen(100, 100));          // inside the image's pixels, still 0-1000
        Assert.Null(image.ToScreen(-1, 10));
        Assert.Null(image.ToScreen(1001, 10));
        Assert.Null(image.ToScreen(10, 1001));

        var other = new SlmImage([], 640, 480, [0, 0, 1280, 960], 0.5, 1) { PointScale = 100 };
        Assert.Equal((640, 480), other.ToScreen(50, 50));
    }

    [Fact]
    public void A_qwen35_point_inside_the_images_pixels_is_still_read_as_0_1000()
    {
        // 17 Dec 2026, Notepad at 1280x1702: Qwen3.5-4B answered "click the Edit menu" with (165, 96).
        // Read as pixels that is the tab strip; read as 0-1000 it is (211, 163), on Edit.
        var notepad = new SlmImage([], 1280, 1702, [0, 0, 1280, 1702], 1, 1) { PointScale = Run.Data.Config.Slm.Vision.PointScale };
        Assert.Equal(1000, notepad.PointScale);
        Assert.Equal((211, 163), notepad.ToScreen(165, 96));
        Assert.Equal((1210, 157), notepad.ToScreen(945, 92));        // the settings gear
        Assert.Equal((165, 96), (notepad with { PointScale = 0 }).ToScreen(165, 96)); // what it was before
    }

    [Fact]
    public void Point_scale_is_read_from_the_config_and_checked()
    {
        var shipped = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));
        Assert.Contains("point_scale: 1000", shipped);
        Assert.Equal(0, Load(shipped.Replace("point_scale: 1000", "point_scale: 0")).Slm.Vision.PointScale);
        Assert.Equal(100, Load(shipped.Replace("point_scale: 1000", "point_scale: 100")).Slm.Vision.PointScale);
        Assert.Equal(1000, Load(shipped.Replace("point_scale: 1000", "")).Slm.Vision.PointScale); // default
        var bad = Assert.Throws<InvalidDataException>(() => Load(shipped.Replace("point_scale: 1000", "point_scale: 50")));
        Assert.Contains("slm.vision.point_scale must be 0", bad.Message);
        Assert.Throws<InvalidDataException>(() => Load(shipped.Replace("point_scale: 1000", "point_scale: 20000")));
    }

    [Fact]
    public void The_prompt_and_the_click_point_tool_say_0_to_1000()
    {
        var planner = Planner();
        Assert.Contains("x and y run from 0 to 1000 across the image's width and height", planner.SystemFor(vision: true));
        Assert.DoesNotContain("pixel", planner.SystemFor(vision: true));
        var point = planner.Tools(vision: true).Single(t => t?["function"]?["name"]?.GetValue<string>() == "click_point")!;
        Assert.Contains("0 to 1000", point["function"]!["description"]!.GetValue<string>());
        Assert.DoesNotContain("pixel", point.ToJsonString());
    }

    private static UnderstandConfig Load(string yaml) => ConfigLoader.Parse(yaml);

    // ---- planning with the image -------------------------------------------------------------

    [Fact]
    public async Task The_image_and_the_marks_go_with_the_request_and_click_mark_clicks_that_control()
    {
        var assist = new Seeing([Call("click_mark", """{"number":3,"label":"the folder on the left"}""")]);
        var run = Rig(assist);
        var (_, intent) = await run.SayAsync("open the folder on the left with the arrow | 0.95");

        var request = Assert.Single(assist.Requests);
        Assert.NotNull(request.Image);
        Assert.Contains("MARKS (numbers on the image): 1 button \"Send\"; 2 button \"Attach File\"; 3 tree item \"Sent Items\"", request.UserPrompt);
        Assert.True(request.UserPrompt.IndexOf("MARKS", StringComparison.Ordinal) < request.UserPrompt.IndexOf("HEARD:", StringComparison.Ordinal));
        Assert.Contains(request.Tools, t => t?["function"]?["name"]?.GetValue<string>() == "click_mark");
        Assert.Contains("Vision:", request.SystemPrompt);

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Sent Items", intent.Target!.Name);
        Assert.Equal("mark", intent.Args["vision"]?.GetValue<string>());
        Assert.Equal("Click the folder on the left", intent.Args[SlmEscalation.ReadBackArg]?.GetValue<string>());
    }

    [Fact]
    public async Task Without_an_image_the_request_is_text_only_as_before()
    {
        var assist = new Seeing([Call("click", """{"name":"Send"}""")]) { SupportsVision = false };
        var run = Rig(assist);
        await run.SayAsync("please send this on its way | 0.95");

        var request = Assert.Single(assist.Requests);
        Assert.Null(request.Image);
        Assert.DoesNotContain("MARKS", request.UserPrompt);
        Assert.DoesNotContain(request.Tools, t => t?["function"]?["name"]?.GetValue<string>() == "click_mark");
    }

    [Fact]
    public async Task A_number_that_is_not_on_the_image_is_refused()
    {
        var assist = new Seeing([Call("click_mark", """{"number":9}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the green thing in the corner | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, intent.Args["reason"]?.GetValue<string>());
    }

    [Fact]
    public async Task Click_point_inside_a_control_clicks_that_control()
    {
        // 0-1000 (31, 175) on the 640x480 image = image (20, 84) at half size = screen (40, 168): inside Send [12, 140, 64, 56].
        var assist = new Seeing([Call("click_point", """{"x":31,"y":175,"label":"paper plane icon"}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the paper plane icon at the top | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
        Assert.Equal("point", intent.Args["vision"]?.GetValue<string>());
    }

    [Fact]
    public async Task Click_point_where_no_control_is_is_a_click_at_that_point()
    {
        // 0-1000 (937, 83) = image (599.7, 39.8) = screen (1199, 80): no control there.
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"the avatar"}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal(IntentAction.ClickNumber, intent!.Action);
        Assert.Null(intent.Target);
        var point = intent.Args["point"]!.AsArray();
        Assert.Equal(1199, point[0]!.GetValue<int>());
        Assert.Equal(80, point[1]!.GetValue<int>());
        Assert.Equal("the avatar", intent.Args["name"]?.GetValue<string>());
        Assert.Equal(4, intent.Args["window_rect"]!.AsArray().Count);
    }

    // ---- the aim request -----------------------------------------------------------------------

    /// <summary>A click at screen (1199, 80) (no control there) as the intent gives it.</summary>
    private static (int X, int Y) PointOf(Intent intent)
    {
        Assert.Equal(IntentAction.ClickNumber, intent.Action);
        var point = intent.Args["point"]!.AsArray();
        return (point[0]!.GetValue<int>(), point[1]!.GetValue<int>());
    }

    [Fact]
    public async Task The_aim_replaces_a_click_point_steps_point()
    {
        // The planner points at Send (31, 175); the aim says the avatar (937, 83) = screen (1199, 80).
        var assist = new Seeing(
            [Call("click_point", """{"x":31,"y":175,"label":"the avatar"}""")],
            [Call("click_point", """{"x":937,"y":83}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal(2, assist.Requests.Count);
        Assert.Equal("Point at: the avatar. The user said: \"click the little avatar at the top right\"", assist.Requests[1].UserPrompt);
        Assert.Equal((1199, 80), PointOf(intent!));
        // The aim gave no label: the object of the words heard, not the planner's.
        Assert.Equal("the little avatar at the top right", intent!.Args["name"]?.GetValue<string>());
    }

    [Fact]
    public async Task An_invented_mark_is_aimed_at_the_words_heard_and_takes_the_aims_label()
    {
        // 17 Dec 2026, Notepad: the planner said click_mark(1, "File menu") for "click the word Accuracy".
        var assist = new Seeing(
            [Call("click_mark", """{"number":9,"label":"File menu"}""")],
            [Call("click_point", """{"x":937,"y":83,"label":"user avatar"}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal("Point at what the user means: \"click the little avatar at the top right\"", assist.Requests[1].UserPrompt);
        Assert.DoesNotContain("File menu", assist.Requests[1].UserPrompt);
        Assert.Equal((1199, 80), PointOf(intent!));
        Assert.Equal("user avatar", intent!.Args["name"]?.GetValue<string>());
        var readBack = intent.Args[SlmEscalation.ReadBackArg]!.GetValue<string>();
        Assert.Contains("user avatar", readBack);
        Assert.DoesNotContain("File menu", readBack);
    }

    [Fact]
    public async Task An_aim_that_fails_keeps_the_planners_point()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"the avatar"}""")]); // the aim gets no call
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal(2, assist.Requests.Count);
        Assert.Equal((1199, 80), PointOf(intent!));
    }

    [Fact]
    public async Task An_aim_outside_the_image_fails_and_keeps_the_planners_point()
    {
        var assist = new Seeing(
            [Call("click_point", """{"x":937,"y":83,"label":"the avatar"}""")],
            [Call("click_point", """{"x":1500,"y":83}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal((1199, 80), PointOf(intent!));
    }

    [Fact]
    public async Task A_mark_number_not_on_the_image_with_a_label_becomes_a_point_from_the_aim()
    {
        var assist = new Seeing(
            [Call("click_mark", """{"number":9,"label":"the avatar"}""")],
            [Call("click_point", """{"x":937,"y":83}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal(2, assist.Requests.Count);
        Assert.Equal("Point at what the user means: \"click the little avatar at the top right\"", assist.Requests[1].UserPrompt);
        Assert.Equal((1199, 80), PointOf(intent!));
        Assert.Equal("point", intent!.Args["vision"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_mark_number_not_on_the_image_with_a_label_is_refused_when_the_aim_fails()
    {
        var assist = new Seeing([Call("click_mark", """{"number":9,"label":"the avatar"}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal(2, assist.Requests.Count);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, intent.Args["reason"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_mark_number_not_on_the_image_with_no_label_is_refused_without_an_aim()
    {
        var assist = new Seeing([Call("click_mark", """{"number":9}""")]);
        var (_, intent) = await Rig(assist).SayAsync("click the green thing in the corner | 0.95");

        Assert.Single(assist.Requests);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, intent.Args["reason"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_mark_on_the_image_is_not_aimed()
    {
        var assist = new Seeing([Call("click_mark", """{"number":3,"label":"the folder on the left"}""")]);
        var (_, intent) = await Rig(assist).SayAsync("open the folder on the left with the arrow | 0.95");

        Assert.Single(assist.Requests);
        Assert.Equal("Sent Items", intent!.Target!.Name);
    }

    [Fact]
    public async Task With_aim_off_there_is_no_second_request()
    {
        var off = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Vision = Run.Data.Config.Slm.Vision with { Aim = false } } } };
        var assist = new Seeing(
            [Call("click_point", """{"x":937,"y":83,"label":"the avatar"}""")],
            [Call("click_point", """{"x":31,"y":175}""")]);
        var (_, intent) = await Rig(assist, data: off).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Single(assist.Requests);
        Assert.Equal((1199, 80), PointOf(intent!));
    }

    [Fact]
    public async Task The_aim_request_has_only_click_point_forced_the_image_and_no_screen_text()
    {
        var assist = new Seeing(
            [Call("click_point", """{"x":31,"y":175,"label":"the avatar"}""")],
            [Call("click_point", """{"x":937,"y":83}""")]);
        var run = Rig(assist);
        var aims = new List<(int Aims, long Ms, int Failed)>();
        run.Pipeline.Escalation.Aimed += (_, n, ms, failed) => aims.Add((n, ms, failed));
        await run.SayAsync("click the little avatar at the top right | 0.95");

        var aim = assist.Requests[1];
        var tool = Assert.Single(aim.Tools);
        Assert.Equal("click_point", tool!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("click_point", aim.ToolChoice);
        Assert.NotNull(aim.Image);
        Assert.Equal(SlmEscalation.AimTokens, aim.MaxTokens);
        Assert.True(aim.Stream);
        Assert.Contains("0 to 1000", aim.SystemPrompt);
        Assert.True(aim.SystemPrompt.Length <= 300, $"aim system text is {aim.SystemPrompt.Length} chars");
        foreach (var part in new[] { "CONTROLS", "MARKS", "SCREEN", "HEARD:" })
        {
            Assert.DoesNotContain(part, aim.UserPrompt);
            Assert.DoesNotContain(part, aim.SystemPrompt);
        }
        Assert.Equal((1, 0), (Assert.Single(aims).Aims, aims[0].Failed));
    }

    // ---- the fast click -------------------------------------------------------------------------

    private static bool IsPlanner(SlmToolRequest request) => request.Tools.Count > 1;

    [Theory]
    [InlineData("click the blue tick", "the blue tick")]
    [InlineData("can you click the blue tick", "the blue tick")]
    [InlineData("please press save", "save")]
    [InlineData("double-click the report file", "the report file")]
    [InlineData("Tap the gear icon.", "the gear icon")]
    [InlineData("click save and close it", null)]
    [InlineData("click save, then close it", null)]
    [InlineData("click the tick then scroll down", null)]
    [InlineData("click", null)]
    [InlineData("open the settings gear", null)]
    [InlineData("type click the button", null)]
    public void A_single_click_is_one_click_verb_then_an_object(string heard, string? expected)
    {
        var escalation = new UnderstandPipeline(Run.Data, new ScriptedClock(0)).Escalation;
        Assert.Equal(expected, escalation.SingleClickObject(heard));
    }

    [Fact]
    public async Task A_plain_single_click_skips_the_planner_and_clicks_where_the_aim_points()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"blue tick"}""")]);
        var run = Rig(assist, data: Run.Data);
        var fast = 0;
        run.Pipeline.Escalation.FastClicked += _ => fast++;
        var (_, intent) = await run.SayAsync("click the blue tick | 0.95");

        var aim = Assert.Single(assist.Requests);
        Assert.Equal("click_point", Assert.Single(aim.Tools)!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("click_point", aim.ToolChoice);
        Assert.Equal("Point at what the user means: \"click the blue tick\"", aim.UserPrompt);
        Assert.Equal((1199, 80), PointOf(intent!));
        Assert.Equal("blue tick", intent!.Args["name"]?.GetValue<string>());
        Assert.True(intent.Args["slm_fast_click"]?.GetValue<bool>());
        Assert.Equal(1, fast);
    }

    [Fact]
    public async Task A_numbered_control_named_in_the_words_goes_to_the_planner_not_the_fast_click()
    {
        // "Sent Items" is numbered (3) on the image: the planner's click_mark binds to it.
        var assist = new Seeing([Call("click_mark", """{"number":3,"label":"Sent Items"}""")]);
        var (_, intent) = await Rig(assist, data: Run.Data).SayAsync("click sent items in the folder list | 0.95");

        Assert.True(IsPlanner(Assert.Single(assist.Requests)));
        Assert.Equal("Sent Items", intent!.Target!.Name);
        Assert.Null(intent.Args["slm_fast_click"]);
    }

    [Fact]
    public async Task The_aim_is_streamed_and_ends_at_its_first_call()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"blue tick"}""")]);
        await Rig(assist, data: Run.Data).SayAsync("click the blue tick | 0.95");

        var aim = Assert.Single(assist.Requests);
        Assert.True(aim.Stream);
        Assert.Equal(1, aim.StepBudgetMs);
    }

    [Fact]
    public async Task An_aim_coordinate_written_as_text_is_still_read()
    {
        // 17 Dec 2026, Qwen3.5-4B on "open the settings gear": {"x":"950,","y":95}.
        var assist = new Seeing([Call("click_point", """{"x":"937,","y":83,"label":"blue tick"}""")]);
        var (_, intent) = await Rig(assist, data: Run.Data).SayAsync("click the blue tick | 0.95");

        Assert.Equal((1199, 80), PointOf(intent!));
    }

    [Fact]
    public async Task An_aim_with_x_and_y_joined_in_x_is_a_click_on_that_point()
    {
        // 25 Dec 2026, Qwen3.5-4B: the end of the x parameter left out, so y came inside x.
        var assist = new Seeing([Call("click_point", """{"x":"937\n<parameter=y>\n83","label":"blue tick"}""")]);
        var (_, intent) = await Rig(assist, data: Run.Data).SayAsync("click the blue tick | 0.95");

        Assert.Single(assist.Requests);
        Assert.Equal((1199, 80), PointOf(intent!));
    }

    [Theory]
    [InlineData("""{"x":"234\n<parameter=y>\n536","label":"a button"}""", 234, 536)]
    [InlineData("""{"x":"234\n<parameter=y>\n536"}""", 234, 536)]
    [InlineData("""{"x":" 0<parameter=y>1000\n"}""", 0, 1000)]
    // As before: numbers, and a number with stray text behind it.
    [InlineData("""{"x":234,"y":536,"label":"a button"}""", 234, 536)]
    [InlineData("""{"x":"666,","y":392}""", 666, 392)]
    [InlineData("""{"x":468,"y":"560\n</"}""", 468, 560)]
    public async Task An_aim_is_read(string arguments, int x, int y)
    {
        var at = await AimAtAsync(arguments);

        Assert.Equal((x, y), (at!.Value.X, at.Value.Y));
    }

    [Theory]
    [InlineData("""{"x":"234\n<parameter=y>\n536\n<parameter=y>\n700"}""")]   // three numbers
    [InlineData("""{"x":"234\n<parameter=y>\n536 700"}""")]
    [InlineData("""{"x":"234 100\n<parameter=y>\n536"}""")]
    [InlineData("""{"x":"234\n<parameter=y>\n"}""")]                          // one number
    [InlineData("""{"x":"\n<parameter=y>\n536"}""")]
    [InlineData("""{"x":"234"}""")]
    [InlineData("""{"x":"234\n<parameter=y>\n1001"}""")]                      // outside 0 to point_scale
    [InlineData("""{"x":"1001\n<parameter=y>\n536"}""")]
    [InlineData("""{"x":"234\n<parameter=y>\n99999999999"}""")]
    [InlineData("""{"x":"-234\n<parameter=y>\n536"}""")]                      // negative
    [InlineData("""{"x":"234\n<parameter=y>\n-536"}""")]
    [InlineData("""{"x":"23.4\n<parameter=y>\n536"}""")]                      // not whole
    [InlineData("""{"x":"left\n<parameter=y>\ntop"}""")]                      // words
    [InlineData("""{"x":"about 234\n<parameter=y>\n536"}""")]
    [InlineData("""{"x":"234\n<parameter=y>\n536 or so"}""")]
    [InlineData("""{"x":"234\n<parameter=label>\n536"}""")]                   // not the tag for y
    [InlineData("""{"x":"234, 536"}""")]
    [InlineData("""{"y":"536\n<parameter=x>\n234"}""")]                       // y before x
    [InlineData("""{"x":"<parameter=y>\n536\n<parameter=x>\n234"}""")]
    public async Task An_aim_that_is_not_plainly_one_point_is_no_answer(string arguments) =>
        Assert.Null(await AimAtAsync(arguments));

    private static Task<SlmEscalation.AimPoint?> AimAtAsync(string arguments)
    {
        var image = new SlmImage([1], 1280, 800, [0, 0, 1280, 800], 1, 1) { PointScale = 1000 };
        return Rig(new Seeing([Call("click_point", arguments)]), data: Run.Data).Pipeline.Escalation.AimAsync(image, null, "click the blue tick", CancellationToken.None);
    }

    [Fact]
    public async Task Two_actions_joined_by_and_go_to_the_planner()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"the avatar"}""")], []);
        await Rig(assist, data: Run.Data).SayAsync("click the little avatar and then close it | 0.95");

        Assert.True(IsPlanner(assist.Requests[0]));
    }

    [Fact]
    public async Task A_fast_click_whose_aim_fails_falls_back_to_the_planner()
    {
        var assist = new Seeing(
            [],                                                                     // the fast aim: no call
            [Call("click_point", """{"x":937,"y":83,"label":"the avatar"}""")],    // the planner
            []);                                                                    // the planner's aim: no call
        var (_, intent) = await Rig(assist, data: Run.Data).SayAsync("click the little avatar at the top right | 0.95");

        Assert.Equal(3, assist.Requests.Count);
        Assert.False(IsPlanner(assist.Requests[0]));
        Assert.True(IsPlanner(assist.Requests[1]));
        Assert.Equal((1199, 80), PointOf(intent!));
        Assert.Null(intent!.Args["slm_fast_click"]);
    }

    [Fact]
    public async Task With_fast_click_off_a_single_click_goes_to_the_planner()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"blue tick"}""")], []);
        await Rig(assist, data: NoFast).SayAsync("click the blue tick | 0.95");

        Assert.True(IsPlanner(assist.Requests[0]));
    }

    [Fact]
    public async Task A_fast_click_on_a_control_is_a_click_on_that_control()
    {
        // (31, 175) = screen (40, 168): inside Send.
        var assist = new Seeing([Call("click_point", """{"x":31,"y":175,"label":"paper plane"}""")]);
        var (_, intent) = await Rig(assist, data: Run.Data).SayAsync("click the paper plane icon at the top | 0.95");

        Assert.Single(assist.Requests);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
        Assert.True(intent.Args["slm_fast_click"]?.GetValue<bool>());
    }

    [Fact]
    public void The_vision_prompt_says_to_click_what_is_named_by_how_it_looks()
    {
        var system = Planner().SystemFor(vision: true);
        Assert.Contains("never opened with open()", system);
        Assert.Contains("\"open the settings gear\" -> click_point(", system);
    }

    [Fact]
    public void Aim_settings_are_read_from_the_config_and_checked()
    {
        var vision = Run.Data.Config.Slm.Vision;
        Assert.True(vision.Aim);
        Assert.Equal(6000, vision.AimTimeoutMs);
        Assert.True(vision.FastClick);
        Assert.Equal(["click", "tap", "press", "hit", "select", "choose", "double click", "put the cursor", "place the cursor", "move the cursor", "put the caret"], vision.ClickVerbs);
        var shipped = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));
        Assert.False(Load(shipped.Replace("aim: true", "aim: false")).Slm.Vision.Aim);
        var bad = Assert.Throws<InvalidDataException>(() => Load(shipped.Replace("aim_timeout_ms: 6000", "aim_timeout_ms: 100")));
        Assert.Contains("slm.vision.aim_timeout_ms must be 500 to 30000", bad.Message);
    }

    [Fact]
    public async Task Say_answers_on_the_bar_and_runs_nothing()
    {
        var assist = new Seeing([Call("say", """{"text":"Outlook, with a reply to the quarterly review open."}""")]);
        var run = Rig(assist);
        string? told = null;
        run.Pipeline.Escalation.Said += (_, text) => told = text;
        var (_, intent) = await run.SayAsync("what's on my screen right now | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonSays, intent.Args["reason"]?.GetValue<string>());
        Assert.Equal("Outlook, with a reply to the quarterly review open.", told);
    }

    [Fact]
    public async Task A_capture_that_fails_falls_back_to_text()
    {
        var assist = new Seeing([Call("click", """{"name":"Send"}""")]);
        var run = Rig(assist, _ => null);
        var (_, intent) = await run.SayAsync("please send this on its way | 0.95");

        Assert.Null(Assert.Single(assist.Requests).Image);
        Assert.Equal("Send", intent!.Target!.Name);
    }

    // ---- a later step on a newer screen --------------------------------------------------------

    [Fact]
    public void A_pinned_mark_finds_its_control_again_on_a_newer_screen()
    {
        var seen = FakeScreenModel.Outlook(900, 0);
        var steps = SlmPlanner.Pin([new PlannedStep("click_mark", new JsonObject { ["number"] = 3 })], seen, Image(seen, 3), out var problem);
        Assert.Null(problem);
        var step = Assert.Single(steps!);

        // Same controls under new ids (another control came first).
        var later = seen with
        {
            SnapshotId = 905,
            Controls = [new ControlInfo("c1", "New mail", "Button", "", [300, 10, 60, 20], [ControlPattern.Invoke], true),
                .. seen.Controls.Select(c => c with { Id = $"c{int.Parse(c.Id[1..]) + 1}" })],
        };
        var bound = Planner().Bind(step, later, out problem);
        Assert.Null(problem);
        Assert.Equal("Sent Items", bound!.Target!.Name);
        Assert.Equal("c4", bound.Target.ControlId);

        // Gone: refused, not guessed.
        Assert.Null(Planner().Bind(step, later with { Controls = [.. later.Controls.Where(c => c.Name != "Sent Items")] }, out problem));
        Assert.Contains("no longer on screen", problem);
    }

    private static SlmPlanner Planner()
    {
        var d = Run.Data;
        return new UnderstandPipeline(d, new ScriptedClock(0)).Escalation.PlannerForTests;
    }

    // ---- reading Qwen3.5's calls ---------------------------------------------------------------

    [Fact]
    public void Calls_in_the_qwen3_coder_form_are_read_from_the_text()
    {
        var reply = new SlmToolReply([], "<tool_call>\n<function=click_mark>\n<parameter=number>\n23\n</parameter>\n<parameter=label>\nblue Save button\n</parameter>\n</function>\n</tool_call>");
        var call = Assert.Single(SlmTools.Calls(reply));
        Assert.Equal("click_mark", call.Name);
        Assert.Equal(23, call.Arguments!["number"]!.GetValue<long>());
        Assert.Equal("blue Save button", call.Arguments["label"]!.GetValue<string>());

        var bare = SlmTools.Calls(new SlmToolReply([], "<function=say><parameter=text>Word is open.</parameter></function>"));
        Assert.Equal("say", Assert.Single(bare).Name);
    }

    [Fact]
    public void The_image_goes_as_a_content_part_only_to_a_model_that_reads_images()
    {
        var config = Run.Data.Config.Slm;
        Assert.True(config.Vision.Reads("OpenVINO/Qwen3.5-4B-int4-ov"));
        var off = config.Vision with { Enabled = false };
        Assert.False(off.Reads("OpenVINO/Qwen3.5-4B-int4-ov"));
    }
}
