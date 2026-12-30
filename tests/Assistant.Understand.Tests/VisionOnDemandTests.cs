using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Vision on demand (17 Dec 2026): with slm.vision.mode on_demand (the default) block 6b plans from
/// text, and the window goes as an image only when the words need eyes (a visual cue, a click on
/// something that is no control, a question about the screen), when the model calls look, or once
/// to retry a plan whose control is not on screen. A click on OCR words needs neither.
/// </summary>
public class VisionOnDemandTests
{
    /// <summary>A tool model that reads images; answers each request in turn and keeps what it was sent.</summary>
    private sealed class Seeing(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "OpenVINO/Qwen3.5-4B-int4-ov";
        public bool SupportsTools => true;
        public bool SupportsVision => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(null);

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }

        public bool AnyImage => Requests.Any(r => r.Image is not null);
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static UnderstandData With(VisionMode mode) =>
        Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Vision = Run.Data.Config.Slm.Vision with { Mode = mode } } } };

    /// <summary>A pipeline whose capture counts its calls; OCR words when <paramref name="ocr"/> is given.</summary>
    private sealed class Rig
    {
        public Run Run { get; }
        public int Captures { get; private set; }
        public List<SlmEscalation.VisionDecision> Decisions { get; } = [];

        public Rig(Seeing assist, UnderstandData? data = null, IReadOnlyList<SlmTextLine>? ocr = null)
        {
            Run = new Run(assist: assist, data: data ?? Run.Data);
            Run.Screen.SetFieldFocused(false);
            Run.Pipeline.Escalation.Look = (screen, _) =>
            {
                Captures++;
                return Task.FromResult<SlmImage?>(new SlmImage([1, 2, 3], 640, 480, [0, 0, 1280, 960], 0.5, screen.SnapshotId)
                    { Marks = [1, 2, 3, 4], PointScale = 1000 });
            };
            if (ocr is not null)
                Run.Pipeline.Escalation.ReadText = (screen, _) => Task.FromResult<SlmImage?>(
                    new SlmImage([], 1280, 960, [0, 0, 1280, 960], 1, screen.SnapshotId) { Text = ocr, PointScale = 1000 });
            Run.Pipeline.Escalation.VisionDecided += (_, d) => Decisions.Add(d);
        }

        public Task<(ModeDecision Decision, Intent? Intent)> SayAsync(string line) => Run.SayAsync(line);
    }

    private static readonly SlmToolCall[] OpenNotepadAndType =
        [Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hello world"}""")];

    // ---- config ------------------------------------------------------------------------------

    [Fact]
    public void The_shipped_mode_is_on_demand_with_the_cue_words()
    {
        var vision = Run.Data.Config.Slm.Vision;
        Assert.Equal(VisionMode.OnDemand, vision.Mode);
        Assert.Contains("gear", vision.VisualCues);
        Assert.Contains("top right", vision.VisualCues);
        Assert.Contains("what does it say", vision.ScreenQuestions);
    }

    [Theory]
    [InlineData("mode: on_demand", VisionMode.OnDemand)]
    [InlineData("mode: always", VisionMode.Always)]
    [InlineData("mode: off", VisionMode.Off)]
    [InlineData("mode: On-Demand", VisionMode.OnDemand)]
    public void The_mode_is_read_from_the_config(string line, VisionMode expected)
    {
        var shipped = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));
        Assert.Contains("mode: on_demand", shipped);
        Assert.Equal(expected, ConfigLoader.Parse(shipped.Replace("mode: on_demand", line)).Slm.Vision.Mode);
        var bad = Assert.Throws<InvalidDataException>(() => ConfigLoader.Parse(shipped.Replace("mode: on_demand", "mode: sometimes")));
        Assert.Contains("slm.vision.mode", bad.Message);
    }

    [Theory]
    [InlineData("open notepad and type hello world", SlmEscalation.EyesReason.None)]
    [InlineData("turn the volume up a bit", SlmEscalation.EyesReason.None)]
    [InlineData("make the text bigger", SlmEscalation.EyesReason.None)]
    [InlineData("click the gear icon", SlmEscalation.EyesReason.Cue)]
    [InlineData("click the blue tick", SlmEscalation.EyesReason.Cue)]
    [InlineData("press the button in the top right", SlmEscalation.EyesReason.Cue)]
    [InlineData("can you click the avatar", SlmEscalation.EyesReason.Cue)]
    [InlineData("what does it say", SlmEscalation.EyesReason.Question)]
    [InlineData("can you read the error message", SlmEscalation.EyesReason.Question)]
    [InlineData("what's on the screen?", SlmEscalation.EyesReason.Question)]
    [InlineData("click send", SlmEscalation.EyesReason.None)]
    [InlineData("click the send button", SlmEscalation.EyesReason.None)]
    [InlineData("click the attach file", SlmEscalation.EyesReason.None)]
    [InlineData("click the paperclip", SlmEscalation.EyesReason.UnmatchedClick)]
    public void Needs_eyes_is_a_cheap_check_of_the_words_and_the_controls(string heard, string expected)
    {
        var escalation = new UnderstandPipeline(Run.Data, new Contracts.Examples.ScriptedClock(0)).Escalation;
        var outlook = Harness.FakeScreenModel.Outlook(1, 0);
        Assert.Equal(expected, escalation.NeedsEyes(heard, outlook));
    }

    [Fact]
    public void A_click_on_words_the_ocr_read_needs_no_eyes()
    {
        var escalation = new UnderstandPipeline(Run.Data, new Contracts.Examples.ScriptedClock(0)).Escalation;
        var outlook = Harness.FakeScreenModel.Outlook(1, 0);
        Assert.Equal(SlmEscalation.EyesReason.UnmatchedClick, escalation.NeedsEyes("click accuracy", outlook));
        Assert.Equal(SlmEscalation.EyesReason.None, escalation.NeedsEyes("click accuracy", outlook, Ocr, [0, 0, 1280, 960]));
    }

    // ---- on_demand -----------------------------------------------------------------------------

    [Fact]
    public async Task Open_notepad_and_type_sends_no_image()
    {
        var assist = new Seeing(OpenNotepadAndType);
        var rig = new Rig(assist);
        var (_, intent) = await rig.SayAsync("bring notepad up and type hello world | 0.95");

        var request = Assert.Single(assist.Requests);
        Assert.Null(request.Image);
        Assert.DoesNotContain("MARKS", request.UserPrompt);
        Assert.DoesNotContain("Vision:", request.SystemPrompt);
        Assert.DoesNotContain(request.Tools, t => t?["function"]?["name"]?.GetValue<string>() is "click_mark" or "click_point" or "say");
        Assert.Contains(request.Tools, t => t?["function"]?["name"]?.GetValue<string>() == "look");
        Assert.Equal(0, rig.Captures);
        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        var decision = Assert.Single(rig.Decisions);
        Assert.Equal(new SlmEscalation.VisionDecision(VisionMode.OnDemand, "none", false, 0), decision);
    }

    [Fact]
    public async Task Open_notepad_alone_sends_no_image()
    {
        var assist = new Seeing([Call("open_app", """{"app":"notepad"}""")]);
        var rig = new Rig(assist);
        await rig.SayAsync("open notepad | 0.95");

        Assert.False(assist.AnyImage);
        Assert.Equal(0, rig.Captures);
    }

    [Fact]
    public async Task Turn_the_volume_up_sends_no_image()
    {
        var assist = new Seeing([Call("system_set", """{"property":"volume","change":"up"}""")]);
        var rig = new Rig(assist);
        await rig.SayAsync("turn the volume up a bit | 0.95");

        Assert.False(assist.AnyImage);
        Assert.Equal(0, rig.Captures);
        Assert.All(rig.Decisions, d => Assert.False(d.ImageSent));
    }

    [Fact]
    public async Task Click_the_gear_icon_sends_the_image()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"gear"}""")]);
        var rig = new Rig(assist);
        var (_, intent) = await rig.SayAsync("click the gear icon | 0.95");

        var aim = Assert.Single(assist.Requests);
        Assert.NotNull(aim.Image);
        Assert.Equal(1, rig.Captures);
        Assert.True(intent!.Args["slm_fast_click"]?.GetValue<bool>());
        Assert.Equal(new SlmEscalation.VisionDecision(VisionMode.OnDemand, "cue", true, 0), Assert.Single(rig.Decisions));
    }

    [Fact]
    public async Task Click_the_blue_tick_sends_the_image()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"blue tick"}""")]);
        var rig = new Rig(assist);
        await rig.SayAsync("click the blue tick | 0.95");

        Assert.NotNull(Assert.Single(assist.Requests).Image);
        Assert.Equal("cue", Assert.Single(rig.Decisions).NeedsEyesReason);
    }

    [Fact]
    public async Task Click_send_on_a_send_control_sends_no_image()
    {
        var assist = new Seeing([Call("ui_invoke", """{"target":"Send"}""")]);
        var rig = new Rig(assist);
        var (_, intent) = await rig.SayAsync("click send | 0.95");

        Assert.False(assist.AnyImage);
        Assert.Equal(0, rig.Captures);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Fact]
    public async Task The_look_tool_asks_again_with_the_image()
    {
        var assist = new Seeing(
            [Call("look", """{"reason":"which options"}""")],
            [Call("click_mark", """{"number":2,"label":"the options"}""")]);
        var rig = new Rig(assist);
        var (_, intent) = await rig.SayAsync("show me the hidden options please | 0.95");

        Assert.Equal(2, assist.Requests.Count);
        Assert.Null(assist.Requests[0].Image);
        Assert.Contains(assist.Requests[0].Tools, t => t?["function"]?["name"]?.GetValue<string>() == "look");
        Assert.NotNull(assist.Requests[1].Image);
        Assert.DoesNotContain(assist.Requests[1].Tools, t => t?["function"]?["name"]?.GetValue<string>() == "look");
        Assert.Equal("Attach File", intent!.Target!.Name);
        Assert.Equal(new SlmEscalation.VisionDecision(VisionMode.OnDemand, "look_tool", true, 1), Assert.Single(rig.Decisions));
    }

    [Fact]
    public async Task A_control_that_is_not_on_screen_is_retried_once_with_the_image()
    {
        var assist = new Seeing(
            [Call("ui_invoke", """{"target":"Archive folder"}""")],
            [Call("click_mark", """{"number":3,"label":"the folder"}""")]);
        var rig = new Rig(assist);
        var (_, intent) = await rig.SayAsync("expand the archive folder | 0.95");

        Assert.Equal(2, assist.Requests.Count);
        Assert.Null(assist.Requests[0].Image);
        Assert.NotNull(assist.Requests[1].Image);
        Assert.Equal("Sent Items", intent!.Target!.Name);
        Assert.Equal("bind_retry", Assert.Single(rig.Decisions).NeedsEyesReason);
    }

    /// <summary>OCR lines in the message body: "Accuracy is 92 percent" once.</summary>
    private static readonly IReadOnlyList<SlmTextLine> Ocr =
    [
        new("Accuracy is 92 percent", [220, 320, 300, 24],
            [new("Accuracy", [220, 320, 90, 24]), new("is", [316, 320, 20, 24]), new("92", [342, 320, 30, 24]), new("percent", [378, 320, 80, 24])]),
    ];

    [Fact]
    public async Task A_click_on_ocr_text_sends_no_image_and_asks_no_model()
    {
        var assist = new Seeing();
        var rig = new Rig(assist, ocr: Ocr);
        var (_, intent) = await rig.SayAsync("click the word accuracy | 0.95");

        Assert.Empty(assist.Requests);
        Assert.Equal(0, rig.Captures);
        Assert.NotNull(intent);
        Assert.Equal(SlmPlanner.TextVision, intent!.Args["vision"]?.GetValue<string>());
        Assert.Equal(IntentAction.ClickNumber, intent.Action);
        var point = intent.Args["point"]!.AsArray();
        Assert.Equal((265, 332), (point[0]!.GetValue<int>(), point[1]!.GetValue<int>())); // the middle of "Accuracy"
        Assert.Equal(new SlmEscalation.VisionDecision(VisionMode.OnDemand, "none", false, 0), Assert.Single(rig.Decisions));
    }

    // ---- always and off ------------------------------------------------------------------------

    [Fact]
    public async Task Mode_always_sends_the_image_with_every_request_as_before()
    {
        var assist = new Seeing(OpenNotepadAndType);
        var rig = new Rig(assist, With(VisionMode.Always));
        await rig.SayAsync("bring notepad up and type hello world | 0.95");

        var request = Assert.Single(assist.Requests);
        Assert.NotNull(request.Image);
        Assert.Contains("MARKS", request.UserPrompt);
        Assert.DoesNotContain(request.Tools, t => t?["function"]?["name"]?.GetValue<string>() == "look");
        Assert.Equal(new SlmEscalation.VisionDecision(VisionMode.Always, "none", true, 0), Assert.Single(rig.Decisions));
    }

    [Theory]
    [InlineData("click the gear icon")]
    [InlineData("open notepad and type hello world")]
    [InlineData("what does it say")]
    public async Task Mode_off_never_sends_an_image(string heard)
    {
        var assist = new Seeing([Call("look")], OpenNotepadAndType);
        var rig = new Rig(assist, With(VisionMode.Off));
        await rig.SayAsync(heard + " | 0.95");

        Assert.False(assist.AnyImage);
        Assert.Equal(0, rig.Captures);
        Assert.All(assist.Requests, r => Assert.DoesNotContain(r.Tools, t => t?["function"]?["name"]?.GetValue<string>() == "look"));
    }
}
