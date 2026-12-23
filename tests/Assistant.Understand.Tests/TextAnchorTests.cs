using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// OCR text pointing (17 Dec 2026): "click the word Accuracy", "put the cursor after the word
/// Costs". The vision aim missed words inside a document by about 40 px; OCR knows where each word
/// is, so <see cref="TextAnchor"/> places the point by arithmetic and the model only breaks a tie.
/// </summary>
public class TextAnchorTests
{
    // A document in Notepad as OCR reads it, physical screen pixels. Lines are 20 px tall, 30 px apart.
    //   y 300: "Quarterly report for the team."
    //   y 330: "Costs:"
    //   y 360: "Accuracy improved and the results were good."
    //   y 390: "The results are attached."
    private static SlmTextWord W(string text, int x, int y, int w) => new(text, [x, y, w, 20]);

    private static SlmTextLine L(params SlmTextWord[] words)
    {
        var left = words.Min(w => w.Rect[0]);
        var right = words.Max(w => w.Rect[0] + w.Rect[2]);
        return new(string.Join(' ', words.Select(w => w.Text)), [left, words[0].Rect[1], right - left, 20], words);
    }

    private static readonly IReadOnlyList<SlmTextLine> Doc =
    [
        L(W("Quarterly", 210, 300, 90), W("report", 308, 300, 60), W("for", 376, 300, 30), W("the", 414, 300, 30), W("team.", 452, 300, 50)),
        L(W("Costs:", 210, 330, 60)),
        L(W("Accuracy", 210, 360, 80), W("improved", 298, 360, 80), W("and", 386, 360, 35), W("the", 429, 360, 30), W("results", 467, 360, 70),
            W("were", 545, 360, 45), W("good.", 598, 360, 50)),
        L(W("The", 210, 390, 35), W("results", 253, 390, 70), W("are", 331, 390, 30), W("attached.", 369, 390, 85)),
    ];

    private static readonly int[] Area = [0, 0, 1280, 960];

    // ---- what the words ask for ----------------------------------------------------------------

    [Theory]
    [InlineData("the word Accuracy", TextRelation.On, "accuracy")]
    [InlineData("the blank space to the right of the word Costs", TextRelation.After, "costs")]
    [InlineData("after the word costs", TextRelation.After, "costs")]
    [InlineData("put the cursor after the word Costs", TextRelation.After, "costs")]
    [InlineData("the empty spot left of improved", TextRelation.Before, "improved")]
    [InlineData("the start of the word team", TextRelation.Before, "team")]
    [InlineData("in front of the phrase the team", TextRelation.Before, "team")]
    [InlineData("the line below Accuracy", TextRelation.Below, "accuracy")]
    [InlineData("under the word costs", TextRelation.Below, "costs")]
    [InlineData("the line after costs", TextRelation.Below, "costs")]
    [InlineData("the line above accuracy", TextRelation.Above, "accuracy")]
    [InlineData("the line before accuracy", TextRelation.Above, "accuracy")]
    [InlineData("next to report", TextRelation.After, "report")]
    [InlineData("the word over", TextRelation.On, "over")]
    public void The_words_give_a_relation_and_a_target(string words, TextRelation relation, string target)
    {
        var request = TextAnchor.Parse(words)!;
        Assert.Equal(relation, request.Relation);
        Assert.Equal(target, string.Join(' ', request.Target));
        Assert.True(request.Explicit);
    }

    [Fact]
    public void A_bare_name_is_not_explicit_text()
    {
        var request = TextAnchor.Parse("Accuracy")!;
        Assert.Equal(TextRelation.On, request.Relation);
        Assert.False(request.Explicit);
        Assert.Null(TextAnchor.Parse("the blank space"));
    }

    // ---- matching --------------------------------------------------------------------------------

    [Fact]
    public void The_word_is_found_and_clicked_in_its_centre()
    {
        var hit = TextAnchor.Resolve("the word Accuracy", Doc, Area)!;
        Assert.Equal((250, 370), (hit.X, hit.Y));
        Assert.Equal(1, hit.Candidates);
        Assert.Equal("Accuracy", hit.Label);
    }

    [Fact]
    public void A_quoted_phrase_is_matched_whole()
    {
        var hit = TextAnchor.Resolve("click \"improved and\"", Doc, Area)!;
        Assert.Equal((298 + 123 / 2.0, 370), ((double)hit.X, (double)hit.Y), new ToleranceComparer(1));
        Assert.Equal(1, hit.Candidates);
    }

    [Fact]
    public void A_multi_word_phrase_is_matched_across_words()
    {
        var hit = TextAnchor.Resolve("the phrase results were good", Doc, Area)!;
        Assert.Equal(1, hit.Candidates);
        Assert.Equal((558, 370), (hit.X, hit.Y)); // 467 .. 648, centre 557.5
    }

    [Fact]
    public void Punctuation_at_the_edges_does_not_count()
    {
        Assert.Equal((240, 340), Point(TextAnchor.Resolve("the word costs", Doc, Area)));
        Assert.Equal((477, 310), Point(TextAnchor.Resolve("the word team", Doc, Area)));
    }

    [Fact]
    public void An_ocr_misread_still_matches_fuzzily()
    {
        string[] read = ["Accuracv"];
        var doc = Doc.Select(l => l with { Words = [.. l.Words.Select(w => w.Text == "Accuracy" ? w with { Text = read[0] } : w)] }).ToList();
        var hit = TextAnchor.Resolve("the word accuracy", doc, Area)!;
        Assert.Equal((250, 370), (hit.X, hit.Y));
        Assert.Equal("Accuracv", hit.Label);
        // Short words must match exactly.
        Assert.Null(TextAnchor.Resolve("the word fob", Doc, Area));
    }

    [Fact]
    public void Nothing_named_gives_null()
    {
        Assert.Null(TextAnchor.Resolve("the word budget", Doc, Area));
        Assert.Null(TextAnchor.Resolve("the word accuracy", [], Area));
    }

    [Fact]
    public void Two_places_give_two_candidates_in_reading_order()
    {
        var hit = TextAnchor.Resolve("the word results", Doc, Area)!;
        Assert.Equal(2, hit.Candidates);
        Assert.Equal([(502, 370), (288, 400)], hit.Points);
        Assert.Equal((502, 370), (hit.X, hit.Y));
        Assert.Equal((288, 400), hit.Nearest(300, 410));
        Assert.Equal((502, 370), hit.Nearest(500, 360));
    }

    // ---- the point for each relation -----------------------------------------------------------

    [Fact]
    public void After_is_right_of_the_words_by_half_a_line()
    {
        // "Costs:" ends at 270, nothing follows: + max(6, 20 / 2).
        Assert.Equal((280, 340), Point(TextAnchor.Resolve("the blank space to the right of the word Costs", Doc, Area)));
        // A word follows 8 px later: a third of the space, so the caret goes right after the word.
        var (x, y) = Point(TextAnchor.Resolve("after the word Accuracy", Doc, Area));
        Assert.Equal(370, y);
        Assert.InRange(x, 291, 293);
    }

    [Fact]
    public void The_end_of_the_line_is_past_the_lines_last_word()
    {
        Assert.Equal((658, 370), Point(TextAnchor.Resolve("the end of the line with improved", Doc, Area)));
    }

    [Fact]
    public void Before_is_just_left_of_the_words()
    {
        Assert.Equal((207, 370), Point(TextAnchor.Resolve("before the word accuracy", Doc, Area))); // nothing before: 3 px
        var (x, _) = Point(TextAnchor.Resolve("before the word improved", Doc, Area));         // 8 px space: a third
        Assert.InRange(x, 295, 297);
    }

    [Fact]
    public void Below_and_above_are_one_line_pitch_away()
    {
        // Lines are 30 px apart (centre to centre).
        Assert.Equal((250, 400), Point(TextAnchor.Resolve("the line below Accuracy", Doc, Area)));
        Assert.Equal((250, 340), Point(TextAnchor.Resolve("the line above Accuracy", Doc, Area)));
        // A lone line: bottom + one line height (centre + 1.5 heights).
        var lone = new[] { L(W("Alone", 100, 100, 50)) };
        Assert.Equal((125, 140), Point(TextAnchor.Resolve("below the word alone", lone, Area)));
    }

    [Fact]
    public void The_point_stays_inside_the_image()
    {
        var edge = new[] { L(W("Edge", 1240, 940, 38)) };
        var (x, y) = Point(TextAnchor.Resolve("after the word edge", edge, Area));
        Assert.Equal(1278, x);
        Assert.Equal((1259, 958), Point(TextAnchor.Resolve("below the word edge", edge, Area)));
        Assert.Equal(950, y);
    }

    private static (int X, int Y) Point(TextAnchorHit? hit)
    {
        Assert.NotNull(hit);
        return (hit.X, hit.Y);
    }

    private sealed class ToleranceComparer(double tolerance) : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) a, (double, double) b) => Math.Abs(a.Item1 - b.Item1) <= tolerance && Math.Abs(a.Item2 - b.Item2) <= tolerance;
        public int GetHashCode((double, double) obj) => 0;
    }

    // ---- in block 6b -----------------------------------------------------------------------------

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
    }

    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    /// <summary>
    /// Outlook at [0, 0, 1280, 960] shown at half size, 0-1000 points; the document's words lie inside
    /// "Message body" (c4, a Document at [200, 300, 900, 500] with the Value pattern), which a vision
    /// point would bind to as a control.
    /// </summary>
    private static SlmImage Image(ScreenSnapshot screen, IReadOnlyList<SlmTextLine> text) =>
        new([1, 2, 3], 640, 480, [0, 0, 1280, 960], 0.5, screen.SnapshotId)
        {
            Marks = [1, 2, 3, 4],
            PointScale = Run.Data.Config.Slm.Vision.PointScale,
            Text = text,
        };

    private static UnderstandData Data(bool fast) =>
        Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Vision = Run.Data.Config.Slm.Vision with { FastClick = fast } } } };

    private static Run Rig(Seeing assist, IReadOnlyList<SlmTextLine> text, bool fast = true)
    {
        var run = new Run(assist: assist, data: Data(fast));
        run.Screen.SetFieldFocused(false);
        run.Pipeline.Escalation.Look = (screen, _) => Task.FromResult<SlmImage?>(Image(screen, text));
        return run;
    }

    private static (int X, int Y) PointOf(Intent intent)
    {
        Assert.Equal(IntentAction.ClickNumber, intent.Action);
        Assert.Null(intent.Target);
        var point = intent.Args["point"]!.AsArray();
        return (point[0]!.GetValue<int>(), point[1]!.GetValue<int>());
    }

    [Fact]
    public async Task A_unique_word_is_clicked_with_no_model_request()
    {
        var assist = new Seeing();
        var run = Rig(assist, Doc);
        var anchored = new List<(int Anchors, int Ambiguous)>();
        var fast = 0;
        run.Pipeline.Escalation.TextAnchored += (_, a, b, _) => anchored.Add((a, b));
        run.Pipeline.Escalation.FastClicked += _ => fast++;
        var (_, intent) = await run.SayAsync("click the word Accuracy | 0.95");

        Assert.Empty(assist.Requests);
        Assert.Equal((250, 370), PointOf(intent!));
        Assert.Equal("text", intent!.Args["vision"]?.GetValue<string>());
        Assert.Equal("accuracy", intent.Args["name"]?.GetValue<string>());
        Assert.Equal(4, intent.Args["window_rect"]!.AsArray().Count);
        Assert.True(intent.Args["slm_fast_click"]?.GetValue<bool>());
        Assert.Equal([(1, 0)], anchored);
        Assert.Equal(1, fast);
    }

    [Fact]
    public async Task An_anchor_inside_a_big_document_control_stays_a_point_click()
    {
        // (250, 370) is inside "Message body" (c4): an aimed point there is Invoke on c4; an anchor is not.
        var assist = new Seeing();
        var (_, intent) = await Rig(assist, Doc).SayAsync("click the word Accuracy | 0.95");
        Assert.Equal((250, 370), PointOf(intent!));

        var aimed = new Seeing([Call("click_point", """{"x":195,"y":385,"label":"Accuracy"}""")]);
        var (_, viaAim) = await Rig(aimed, []).SayAsync("click the word Accuracy | 0.95");
        Assert.Single(aimed.Requests);
        Assert.Equal("Message body", viaAim!.Target!.Name);
    }

    [Fact]
    public async Task Put_the_cursor_after_a_word_takes_the_fast_path()
    {
        var assist = new Seeing();
        var (_, intent) = await Rig(assist, Doc).SayAsync("put the cursor after the word Costs | 0.95");

        Assert.Empty(assist.Requests);
        Assert.Equal((280, 340), PointOf(intent!));
        Assert.Equal("Click just after costs", intent!.Args[SlmEscalation.ReadBackArg]?.GetValue<string>());
    }

    [Fact]
    public async Task Several_matches_ask_the_aim_and_snap_to_the_nearest()
    {
        // The aim points near the second "results" (288, 400): (230, 420) on 0-1000 = screen (294, 403).
        var assist = new Seeing([Call("click_point", """{"x":230,"y":420,"label":"results"}""")]);
        var run = Rig(assist, Doc);
        var anchored = new List<(int Anchors, int Ambiguous)>();
        run.Pipeline.Escalation.TextAnchored += (_, a, b, _) => anchored.Add((a, b));
        var (_, intent) = await run.SayAsync("click the word results | 0.95");

        Assert.False(Assert.Single(assist.Requests).Tools.Count > 1); // the aim, not the planner
        Assert.Equal((288, 400), PointOf(intent!));
        Assert.Equal([(1, 1)], anchored);
    }

    [Fact]
    public async Task Several_matches_and_a_failed_aim_take_the_first_in_reading_order()
    {
        var assist = new Seeing([]);
        var (_, intent) = await Rig(assist, Doc).SayAsync("click the word results | 0.95");
        Assert.Equal((502, 370), PointOf(intent!));
    }

    [Fact]
    public async Task No_words_on_the_image_aims_as_before()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"blue tick"}""")]);
        var (_, intent) = await Rig(assist, []).SayAsync("click the blue tick | 0.95");

        Assert.Equal("Point at what the user means: \"click the blue tick\"", Assert.Single(assist.Requests).UserPrompt);
        Assert.Equal((1199, 80), PointOf(intent!));
        Assert.Equal("point", intent!.Args["vision"]?.GetValue<string>());
    }

    [Fact]
    public async Task Words_that_name_no_text_on_screen_aim_as_before()
    {
        var assist = new Seeing([Call("click_point", """{"x":937,"y":83,"label":"blue tick"}""")]);
        var (_, intent) = await Rig(assist, Doc).SayAsync("click the blue tick | 0.95");

        Assert.Single(assist.Requests);
        Assert.Equal((1199, 80), PointOf(intent!));
    }

    [Fact]
    public async Task A_planner_click_point_whose_label_names_words_is_placed_from_ocr()
    {
        // Fast click off: the planner points 40 px off; the step is placed on the word instead, no aim.
        var assist = new Seeing([Call("click_point", """{"x":180,"y":420,"label":"the word Accuracy"}""")]);
        var (_, intent) = await Rig(assist, Doc, fast: false).SayAsync("click the word Accuracy | 0.95");

        Assert.Single(assist.Requests); // the planner only
        Assert.Equal((250, 370), PointOf(intent!));
        Assert.Equal("text", intent!.Args["vision"]?.GetValue<string>());
    }

    [Fact]
    public void Put_the_cursor_is_a_click_verb()
    {
        var escalation = new UnderstandPipeline(Run.Data, new ScriptedClock(0)).Escalation;
        Assert.Equal("after the word costs", escalation.SingleClickObject("put the cursor after the word Costs"));
        Assert.Equal("before the word team", escalation.SingleClickObject("place the cursor before the word team"));
        Assert.Equal("at the end of the line", escalation.SingleClickObject("move the cursor at the end of the line"));
    }

    // ---- ordinals, lines and anchors for a word said more than once -----------------------------

    [Theory]
    [InlineData("the first results", 502, 370)]
    [InlineData("the second results", 288, 400)]
    [InlineData("the 2nd results", 288, 400)]
    [InlineData("the second word results", 288, 400)]
    [InlineData("the second occurrence of results", 288, 400)]
    [InlineData("the last results", 288, 400)]
    [InlineData("results on line 4", 288, 400)]
    [InlineData("results on line three", 502, 370)]
    [InlineData("results on the third line", 502, 370)]
    [InlineData("results below Accuracy", 288, 400)]
    [InlineData("the word results below the word accuracy", 288, 400)]
    [InlineData("results after Accuracy", 502, 370)]
    [InlineData("results above attached", 502, 370)]
    [InlineData("results before attached", 288, 400)]
    public void The_words_pick_one_of_several_places(string words, int x, int y)
    {
        var hit = TextAnchor.Resolve(words, Doc, Area)!;
        Assert.Equal(1, hit.Candidates);
        Assert.Equal((x, y), (hit.X, hit.Y));
    }

    [Fact]
    public void A_pick_that_is_not_there_gives_null()
    {
        Assert.Null(TextAnchor.Resolve("the third results", Doc, Area));
        Assert.Null(TextAnchor.Resolve("results on line 1", Doc, Area));
        Assert.Null(TextAnchor.Resolve("results below budget", Doc, Area));
    }

    [Fact]
    public void A_relation_still_applies_to_the_picked_place()
    {
        // "results" #2 ends at 323, "are" starts at 331: a third of the space after it.
        Assert.Equal((326, 400), Point(TextAnchor.Resolve("after the second results", Doc, Area)));
        Assert.Equal((288, 430), Point(TextAnchor.Resolve("the line below the second results", Doc, Area)));
    }

    [Fact]
    public void An_anchor_or_ordinal_is_parsed_and_counts_as_explicit()
    {
        var below = TextAnchor.Parse("results below Accuracy")!;
        Assert.Equal(TextRelation.On, below.Relation);
        Assert.Equal(["results"], below.Target);
        Assert.Equal(["accuracy"], below.Anchor);
        Assert.Equal(TextRelation.Below, below.AnchorRelation);
        Assert.True(below.Explicit);
        Assert.False(below.NamesText);

        var second = TextAnchor.Parse("the second results")!;
        Assert.Equal(2, second.Ordinal);
        Assert.True(second.Explicit);
        Assert.Equal(4, TextAnchor.Parse("results on line four")!.LineNumber);
        // Not an anchor: nothing but "blank space" before the relation.
        Assert.Null(TextAnchor.Parse("the blank space right of costs")!.Anchor);
    }

    [Fact]
    public async Task The_second_of_a_repeated_word_needs_no_aim()
    {
        var assist = new Seeing();
        var (_, intent) = await Rig(assist, Doc).SayAsync("click the second results | 0.95");
        Assert.Empty(assist.Requests);
        Assert.Equal((288, 400), PointOf(intent!));
    }

    // ---- while dictating: pointing at text is a command ------------------------------------------

    private static ModeDecision InField(string words, IReadOnlyList<SlmTextLine>? onScreen = null)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(true);
        if (onScreen is not null) run.Pipeline.ScreenText = _ => onScreen;
        return run.Say($"{words} | 0.95").Decision;
    }

    [Theory]
    [InlineData("click the word Accuracy")]
    [InlineData("put the cursor after the word Costs")]
    [InlineData("place the cursor before the word team")]
    [InlineData("please click on the word results")]
    [InlineData("could you click the line below the word accuracy")]
    public void Pointing_at_named_text_is_a_command_even_with_no_ocr_read(string words) =>
        Assert.Equal(Mode.Command, InField(words).Mode);

    [Theory]
    [InlineData("click the second results")]
    [InlineData("click results below Accuracy")]
    [InlineData("click the word Accuracy")]
    [InlineData("click the blank space to the right of costs")]
    public void Pointing_at_words_that_are_on_screen_is_a_command(string words) =>
        Assert.Equal(Mode.Command, InField(words, Doc).Mode);

    [Theory]
    [InlineData("I clicked the word button yesterday")]
    [InlineData("click the word")]
    [InlineData("click accuracy")]
    [InlineData("click the second results")]
    [InlineData("please click the link in the email to confirm your account")]
    [InlineData("click the link below to confirm")]
    public void Text_that_starts_with_click_is_still_typed(string words) => Assert.Equal(Mode.Dictation, InField(words).Mode);

    [Theory]
    [InlineData("select the word carefully")]
    [InlineData("tap the word twice")]
    [InlineData("choose the word that fits")]
    public void Everyday_verbs_before_the_word_stay_dictation(string words) =>
        // 17 Dec 2026 (review): these were typed as commands with no OCR read at all.
        Assert.Equal(Mode.Dictation, InField(words).Mode);

    [Theory]
    [InlineData("choose the first report")]
    [InlineData("press the second results")]
    public void Everyday_verbs_at_words_on_screen_are_asked_about_first(string words)
    {
        // 17 Dec 2026 (review): with the words on screen it may be either; Block 9 asks "Do that, or type it?".
        var run = new Run();
        run.Screen.SetFieldFocused(true);
        run.Pipeline.ScreenText = _ => Doc;
        var (decision, intent) = run.Say($"{words} | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.True(intent?.Args[UnderstandPipeline.TypeOrDoArg]?.GetValue<bool>() == true);
    }

    [Theory]
    [InlineData("click the word budget")]
    [InlineData("click the second results", true)]
    [InlineData("click the link below to confirm")]
    public void With_an_ocr_read_the_words_must_be_on_screen(string words, bool withoutResults = false)
    {
        IReadOnlyList<SlmTextLine> screen = withoutResults ? [Doc[0], Doc[1]] : Doc;
        Assert.Equal(Mode.Dictation, InField(words, screen).Mode);
    }
}
