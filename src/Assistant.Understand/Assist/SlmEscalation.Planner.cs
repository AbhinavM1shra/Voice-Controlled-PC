using System.Diagnostics;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// What <see cref="SlmEscalation.CheckPlanAsync"/> found for some words: the model's answer as it came, the steps the
/// code reads from it, and what an escalation would do with them (<see cref="Verdict"/>). Nothing is run.
/// </summary>
/// <param name="Verdict">One of the PlanCheck.* constants.</param>
/// <param name="Problem">Why it is not a plan (or what the model asked, for <see cref="Asks"/>); null for a plan.</param>
/// <param name="Route">The tool the words were routed to (Phase 4 tool_choice), or null.</param>
/// <param name="UserPrompt">The live part of the prompt as sent; the fixed part is <see cref="SlmPlanner.System"/> and the tools.</param>
/// <param name="Reply">The model's answer, null when there was none.</param>
/// <param name="Calls">The tool calls read from the answer, before any checking.</param>
/// <param name="Steps">The steps the code made of them (after the checks that passed).</param>
/// <param name="LeftOut">type_text steps dropped because their words were never said.</param>
/// <param name="FirstStep">Step 1 bound to this screen: what Block 10 would be sent first.</param>
public sealed record PlanCheck(string Heard, string Verdict, string? Problem, long LatencyMs, string Model, string? Route, string UserPrompt,
    SlmToolReply? Reply, IReadOnlyList<SlmToolCall> Calls, IReadOnlyList<PlannedStep> Steps, IReadOnlyList<string> LeftOut, string? ReadBack,
    BoundStep? FirstStep)
{
    /// <summary>A plan the app would run (step 1 now, the rest one at a time).</summary>
    public const string Plan = "plan";

    /// <summary>Step 1 is ui_find, or names a control not on this screen: the app would search the window and plan again.</summary>
    public const string Searches = "searches";

    /// <summary>The model made no tool call: the words are not a command.</summary>
    public const string NotACommand = "not_a_command";

    /// <summary>The model asked the person something (ask_user).</summary>
    public const string Asks = "asks";

    /// <summary>The calls were read, but a check refused them: an unknown tool, a bad argument, too many steps.</summary>
    public const string Rejected = "rejected";

    /// <summary>No answer in time, or the server failed.</summary>
    public const string NoAnswer = "no_answer";

    /// <summary>The server has no tool model (slm.tool_model), so the app would use the menu instead.</summary>
    public const string NoToolModel = "no_tool_model";
}

/// <summary>What comes after a step of a queued plan: the next intent (or none), and a line for the person.</summary>
/// <param name="Notice">"Stopped at step 2 of 3: ..." when the plan ended early, else null.</param>
public sealed record PlanNext(IReadOnlyList<Intent> Intents, string? Notice = null)
{
    public static readonly PlanNext Nothing = new([]);

    /// <summary>
    /// Phase 4 (11 Dec 2026): what to say about the plan as a whole when it ends here: plan.done
    /// {steps} after the last step, plan.stopped {step, of, what, why} when it stopped. Null while
    /// it goes on, or when it ended without a result (a no, a stop).
    /// </summary>
    public SayMessage? Say { get; init; }

    /// <summary>17 Dec 2026: the plan ended here without another step: where and why, as codes for the field log.</summary>
    public PlanStop? Stop { get; init; }
}

/// <summary>
/// Where a plan stopped and why (17 Dec 2026, for the field log): the step, the step tool, and a code such as
/// "after_check:not_changed" or "repair_found_nothing:not_found". Tool names and codes only, never the words.
/// </summary>
public sealed record PlanStop(int PlanId, int Step, int Steps, string Tool, string Why);

/// <summary>
/// Block 6b as a planner with a FIFO queue (the redesign of 10 Dec
/// 2026). The model breaks the request into steps once; the first step goes to Block 9 with the
/// whole plan read back in one question. Each later step waits in the queue until the step
/// before it has run, then is bound to a fresh screen and sent. A step that fails gets one
/// repair: the model is asked again on the screen as it is now, for what is left. If that
/// fails too, the plan stops and says where.
/// </summary>
public sealed partial class SlmEscalation
{
    /// <summary>The arg on a plan's first intent: the whole plan in words, for the one question.</summary>
    public const string ReadBackArg = "plan_readback";

    /// <summary>On a step planned after the plan was read out (SafetyGate.AddedStepArg): an earlier yes does not cover it.</summary>
    public const string AddedArg = "plan_added";

    /// <summary>The reason on a kind none intent when the model asked the person something instead (ask_user).</summary>
    public const string ReasonAsks = "slm_asks";

    /// <summary>Vision, Week 2: the model answered a question about the screen (say): kind none, args.slm_say.</summary>
    public const string ReasonSays = "slm_says";

    /// <summary>Vision, Week 2: the model's answer to a question about the screen, for the bar (utterance id, text).</summary>
    public event Action<int, string>? Said;

    /// <summary>Vision, Week 2: an image went with a planner request (utterance id, the image), for the log (sizes and times only).</summary>
    public event Action<int, SlmImage>? Looked;

    /// <summary>
    /// Vision, Week 2: the host's capture of the window in front for <paramref name="screen"/>, with
    /// its controls numbered. Null: 6b plans from text, as before.
    /// </summary>
    public Func<ScreenSnapshot, CancellationToken, Task<SlmImage?>>? Look { get; set; }

    /// <summary>Vision, Week 2: images can go with planner requests (a capture is wired, the served model reads images, slm.vision.mode is not off).</summary>
    public bool Sees => Look is not null && _assist.SupportsVision && _config.Vision.Enabled && _config.Vision.Mode != VisionMode.Off;

    /// <summary>Vision on demand: slm.vision.mode as it applies now; off when nothing can see.</summary>
    public VisionMode VisionMode => Sees ? _config.Vision.Mode : VisionMode.Off;

    /// <summary>
    /// Vision on demand (17 Dec 2026): the host's OCR read of the snapshot's window with no picture
    /// (an <see cref="SlmImage"/> whose Jpeg is empty and whose Text is the words, in screen pixels),
    /// the last read when it is fresh. Null: no OCR; a click on words then needs the image.
    /// </summary>
    public Func<ScreenSnapshot, CancellationToken, Task<SlmImage?>>? ReadText { get; set; }

    /// <summary>needs_eyes_reason values for the log.</summary>
    public static class EyesReason
    {
        public const string None = "none";
        public const string Cue = "cue";
        public const string UnmatchedClick = "unmatched_click";
        public const string Question = "question";
        public const string LookTool = "look_tool";
        public const string BindRetry = "bind_retry";
    }

    /// <summary>Whether and why one utterance's 6b requests carried the image, for the log (counts and names only).</summary>
    public sealed record VisionDecision(VisionMode Mode, string NeedsEyesReason, bool ImageSent, int LooksRequested);

    /// <summary>Vision on demand: how one utterance's planning used the image (utterance id, decision), for the log.</summary>
    public event Action<int, VisionDecision>? VisionDecided;

    /// <summary>The tools of a text-only planner request: with the look tool when slm.vision.mode is on_demand.</summary>
    private JsonArray TextTools() => _planner.Tools(vision: false, look: VisionMode == VisionMode.OnDemand);

    /// <summary>The OCR read with no picture for <paramref name="screen"/>, or null (no OCR, too slow, or it failed).</summary>
    private async Task<SlmImage?> ReadTextAsync(ScreenSnapshot screen, CancellationToken ct)
    {
        if (ReadText is null) return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(_config.Vision.CaptureTimeoutMs);
            return await ReadText(screen, limit.Token).WaitAsync(TimeSpan.FromMilliseconds(_config.Vision.CaptureTimeoutMs), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Vision on demand (17 Dec 2026): whether the words need the image, and why. A question about the
    /// screen (slm.vision.screen_questions, at the start after a request opener); a visual_cues word
    /// anywhere ("the gear icon", "the blue tick", "top right"); a single click whose object matches no
    /// control (the grammar's matcher, at slm.vision.click_match or better) and names no OCR text in
    /// one place. Else <see cref="EyesReason.None"/>: the planner gets text only.
    /// </summary>
    public string NeedsEyes(string heard, ScreenSnapshot screen, IReadOnlyList<SlmTextLine>? text = null, IReadOnlyList<int>? area = null)
    {
        var words = Words(heard);
        var said = " " + string.Join(' ', words) + " ";
        var rest = " " + string.Join(' ', words.Skip(OpenerLength(words))) + " ";
        if (_config.Vision.ScreenQuestions.Any(q => rest.StartsWith(" " + q + " ", StringComparison.Ordinal))) return EyesReason.Question;
        if (_config.Vision.VisualCues.Any(c => said.Contains(" " + c + " ", StringComparison.Ordinal))) return EyesReason.Cue;
        if (SingleClickObject(heard) is { } what && !NamesControl(what, screen)
            && !(text is { Count: > 0 } && TextAnchor.Parse(what) is { } request && TextAnchor.Resolve(request, text, area, ContentOf(screen)) is { Candidates: 1 }))
            return EyesReason.UnmatchedClick;
        return EyesReason.None;
    }

    /// <summary>Control types said after a name ("the Send button"), tried without when nothing matches with them.</summary>
    private static readonly string[] TypeWords = ["button", "link", "tab", "menu", "item", "field", "box", "option", "icon", "entry"];

    /// <summary>The object of a click names a control on <paramref name="screen"/>: the grammar's matcher scores it slm.vision.click_match or better.</summary>
    private bool NamesControl(string what, ScreenSnapshot screen)
    {
        var words = Words(what);
        while (words.Count > 1 && words[0] is "the" or "a" or "an" or "on" or "at") words.RemoveAt(0);
        var tries = new List<string> { string.Join(' ', words) };
        if (words.Count > 1 && TypeWords.Contains(words[^1])) tries.Add(string.Join(' ', words.Take(words.Count - 1)));
        return tries.Any(t => t.Length > 0 && _matcher.Rank(t, screen.Controls).FirstOrDefault() is { } best && best.Score >= _config.Vision.ClickMatch);
    }

    /// <summary>The window as an image for the planner, or null (no vision, too slow, or the capture failed).</summary>
    private async Task<SlmImage?> LookAsync(ScreenSnapshot screen, int utteranceId, CancellationToken ct)
    {
        if (!Sees) return null;
        var watch = Stopwatch.StartNew();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(_config.Vision.CaptureTimeoutMs);
            var image = await Look!(screen, limit.Token).WaitAsync(TimeSpan.FromMilliseconds(_config.Vision.CaptureTimeoutMs), ct).ConfigureAwait(false);
            if (image is not null) Looked?.Invoke(utteranceId, image);
            return image;
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or InvalidOperationException)
        {
            Log?.Invoke($"slm vision: no image ({e.GetType().Name}: {e.Message}) after {watch.ElapsedMilliseconds} ms; planning from text");
            return null;
        }
    }

    /// <summary>The user part with MARKS just before HEARD, when an image goes with it.</summary>
    private static string WithMarks(string user, ScreenSnapshot screen, SlmImage? image)
    {
        if (image is null) return user;
        var marks = SlmPlanner.MarksPart(screen, image);
        var at = user.LastIndexOf("HEARD: ", StringComparison.Ordinal);
        return at < 0 ? user + marks : user[..at] + marks + user[at..];
    }

    /// <summary>
    /// Vision, Week 2: click_mark and click_point pinned to the screen the image showed; without an
    /// image they cannot be read (null, with the problem). say steps among others are dropped.
    /// </summary>
    private static List<PlannedStep>? Seen(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen, SlmImage? image, out string? problem)
    {
        problem = null;
        var kept = steps.Where(s => s.Tool != SlmPlanner.Say).ToList();
        if (!kept.Any(s => s.Tool is SlmPlanner.ClickMark or SlmPlanner.ClickPoint)) return kept;
        if (image is null)
        {
            problem = "a click by number or point with no image";
            return null;
        }
        return SlmPlanner.Pin(kept, screen, image, out problem)?.ToList();
    }

    /// <summary>
    /// Vision aim: tokens for the one click_point call. 60 was cut short ("length") on Qwen3.5-4B even
    /// for a good call (its Qwen3-Coder call form is wordy, and the label comes last).
    /// </summary>
    public const int AimTokens = 100;

    /// <summary>
    /// Vision aim: the aims made for one utterance's steps (utterance id, aims, total ms, failed), for
    /// the log. Counts and times only: never the words or the points.
    /// </summary>
    public event Action<int, int, long, int>? Aimed;

    /// <summary>Vision fast click: a plain single click skipped the planner (utterance id), for the log's fast_clicks count.</summary>
    public event Action<int>? FastClicked;

    /// <summary>Where the aim pointed (on the image's scale) and the aim's own label for it, if it gave one.</summary>
    public readonly record struct AimPoint(int X, int Y, string? Label);

    /// <summary>
    /// Vision aim (17 Dec 2026): a short second request that only points. The image, what to point at
    /// and what was said, the click_point tool forced, thinking off; no MARKS, SCREEN, CONTROLS or
    /// catalog. Qwen3.5-4B put 2 of 4 points on target with the planner's whole prompt and 4 of 4 asked
    /// this way. With <paramref name="label"/> null it points at what the words mean (the planner's
    /// label is not used: it named the wrong thing more than once). Returns the point on the image's
    /// scale (<see cref="SlmImage.PointScale"/>) with the aim's label, or null (no answer, a timeout,
    /// or a point outside the image).
    /// </summary>
    public async Task<AimPoint?> AimAsync(SlmImage image, string? label, string heard, CancellationToken ct)
    {
        var system = image.PointScale > 0
            ? $"You point at things on a screenshot. Answer with one click_point call. x and y run from 0 to {image.PointScale} across the image's width and height; (0,0) is the top left."
            : $"You point at things on a screenshot. Answer with one click_point call. x and y are pixels on the {image.Width}x{image.Height} image; (0,0) is the top left.";
        var user = label is null ? $"Point at what the user means: \"{heard}\"" : $"Point at: {label}. The user said: \"{heard}\"";
        var request = new SlmToolRequest(system, user, [_planner.ClickPointTool()], AimTokens, heard)
        {
            ToolChoice = SlmPlanner.ClickPoint,
            Image = image,
            // Streamed, and done at the first complete call: Qwen3.5-4B writes the call twice when it
            // has the tokens (17 Dec 2026: 5.8 s instead of 4.6 s for the same point).
            Stream = true,
            StepBudgetMs = 1,
        };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_config.Vision.AimTimeoutMs);
            var reply = await _assist.CallToolsAsync(request, timeout.Token)
                .WaitAsync(TimeSpan.FromMilliseconds(_config.Vision.AimTimeoutMs), ct).ConfigureAwait(false);
            if (reply is null) return null;
            var call = SlmTools.Calls(reply).FirstOrDefault(c => c.Name == SlmPlanner.ClickPoint && c.Arguments is not null);
            if (call is null) return null;
            var point = new PlannedStep(SlmPlanner.ClickPoint, call.Arguments!);
            if (Coordinate(point, "x") is not { } x || Coordinate(point, "y") is not { } y || image.ToScreen(x, y) is null) return null;
            return new AimPoint(x, y, point.Text("label"));
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is TimeoutException or OperationCanceledException or HttpRequestException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// An aim's x or y: a number, or a number written as text with stray punctuation (17 Dec 2026,
    /// Qwen3.5-4B on "open the settings gear": "x":"950,"). Null when there is no number.
    /// </summary>
    private static int? Coordinate(PlannedStep point, string key)
    {
        if (point.Number(key) is { } n) return n;
        if (point.Args[key] is not JsonValue v || !v.TryGetValue<string>(out var s)) return null;
        var digits = new string([.. s.Trim().TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]);
        return double.TryParse(digits, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            ? (int)Math.Round(d) : null;
    }

    /// <summary>
    /// Vision aim: with an image and slm.vision.aim on, each click_point step gets its x and y from
    /// <see cref="AimAsync"/> (a failed aim keeps the planner's point), and a click_mark whose number
    /// is not on the image but has a label becomes a click_point at the aim's answer, aimed at the
    /// words heard, not the planner's label (a failed aim leaves it as it was, and
    /// <see cref="SlmPlanner.Pin"/> refuses it as before). An aimed step's label is the aim's own, else
    /// the object of the words heard: never a planner label the aim did not confirm. One after another.
    /// </summary>
    private async Task<List<PlannedStep>> AimStepsAsync(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen, SlmImage? image,
        string heard, int utteranceId, CancellationToken ct)
    {
        if (image is null || !_config.Vision.Aim) return [.. steps];
        var result = new List<PlannedStep>(steps.Count);
        int aims = 0, failed = 0, anchors = 0, ambiguous = 0;
        long anchorMs = 0;
        var watch = Stopwatch.StartNew();
        bool Aimable(PlannedStep step) => step.Tool == SlmPlanner.ClickPoint
            || (step.Tool == SlmPlanner.ClickMark && step.Text("label") is not null && step.Number("number") is { } n
                && !(image.Marks.Contains(n) && screen.Controls.Any(c => c.Id == $"c{n}")));
        // The words heard name one place only when one step is aimed.
        var single = steps.Count(Aimable) == 1;
        foreach (var step in steps)
        {
            var isPoint = step.Tool == SlmPlanner.ClickPoint;
            if (!Aimable(step))
            {
                result.Add(step);
                continue;
            }
            // OCR text pointing: words on screen are placed from OCR, the model only breaks a tie.
            var anchoring = Stopwatch.StartNew();
            var anchor = Anchor(image, screen, single ? ClickObject(heard) : null, isPoint ? step.Text("label") : null);
            anchorMs += anchoring.ElapsedMilliseconds;
            if (anchor is { Hit.Candidates: 1 } unique)
            {
                anchors++;
                result.Add(TextStep(unique.Hit, unique.Request, image, unique.Hit.X, unique.Hit.Y));
                continue;
            }
            aims++;
            var at = await AimAsync(image, isPoint ? step.Text("label") : null, heard, ct).ConfigureAwait(false);
            if (anchor is { } several)
            {
                anchors++;
                ambiguous++;
                var snapped = Snap(several.Hit, at, image, out var note);
                if (at is null) failed++;
                Log?.Invoke($"slm vision: {several.Hit.Candidates} places fit the words; {note}");
                result.Add(TextStep(several.Hit, several.Request, image, snapped.X, snapped.Y));
                continue;
            }
            if (at is null)
            {
                failed++;
                result.Add(step);
                continue;
            }
            var args = isPoint ? (JsonObject)step.Args.DeepClone() : [];
            args["x"] = at.Value.X;
            args["y"] = at.Value.Y;
            args["label"] = at.Value.Label ?? ClickObject(heard);
            result.Add(new PlannedStep(SlmPlanner.ClickPoint, args));
        }
        if (aims > 0)
        {
            Log?.Invoke($"slm vision: {aims} aim{(aims == 1 ? "" : "s")} in {watch.ElapsedMilliseconds} ms, {failed} failed");
            Aimed?.Invoke(utteranceId, aims, watch.ElapsedMilliseconds, failed);
        }
        if (anchors > 0)
        {
            Log?.Invoke($"slm vision: {anchors} text anchor{(anchors == 1 ? "" : "s")} ({ambiguous} ambiguous) in {anchorMs} ms");
            TextAnchored?.Invoke(utteranceId, anchors, ambiguous, anchorMs);
        }
        return result;
    }

    /// <summary>
    /// OCR text pointing: text anchors placed for one utterance (utterance id, anchors, of them
    /// ambiguous, ms spent placing them), for the log. Counts and time only, never the words.
    /// </summary>
    public event Action<int, int, int, long>? TextAnchored;

    /// <summary>
    /// The OCR words on the image that <paramref name="heard"/> (the object of what was said), else
    /// <paramref name="label"/> (a planner step's label), names; null when the image has no words or
    /// neither names any.
    /// </summary>
    private static (TextAnchorHit Hit, TextAnchor.Request Request)? Anchor(SlmImage image, ScreenSnapshot screen, string? heard, string? label)
    {
        if (image.Text.Count == 0) return null;
        foreach (var words in new[] { heard, label })
        {
            if (words is null || TextAnchor.Parse(words) is not { } request) continue;
            if (TextAnchor.Resolve(request, image.Text, image.Area, ContentOf(screen)) is { } hit) return (hit, request);
        }
        return null;
    }

    /// <summary>The focused text field's rect, which "X on line N" counts lines in; null when there is none.</summary>
    private static IReadOnlyList<int>? ContentOf(ScreenSnapshot screen) => TextAnchor.ContentOf(screen);

    /// <summary>
    /// Several places fit the words: the one nearest the aim's point, or, when the aim failed, the
    /// first in reading order.
    /// </summary>
    private static (int X, int Y) Snap(TextAnchorHit hit, AimPoint? at, SlmImage image, out string note)
    {
        if (at is { } a && image.ToScreen(a.X, a.Y) is { } aimed)
        {
            note = "snapped to the one nearest the aim";
            return hit.Nearest(aimed.X, aimed.Y);
        }
        note = "the aim failed: took the first in reading order";
        return (hit.X, hit.Y);
    }

    /// <summary>
    /// A click_point placed from OCR (args.vision "text"): the screen point is kept as is (Pin
    /// does not re-read it from x and y) and it is always a click at the point, never a click on
    /// the control that holds it (a document is one big control). Its label is the words spoken,
    /// never the OCR text.
    /// </summary>
    private static PlannedStep TextStep(TextAnchorHit hit, TextAnchor.Request request, SlmImage image, int screenX, int screenY)
    {
        var target = string.Join(' ', request.Target);
        var label = hit.Relation switch
        {
            TextRelation.After => request.LineEdge ? $"the end of the line with {target}" : $"just after {target}",
            TextRelation.Before => request.LineEdge ? $"the start of the line with {target}" : $"just before {target}",
            TextRelation.Below => $"the line below {target}",
            TextRelation.Above => $"the line above {target}",
            _ => target,
        };
        // x and y on the image's scale too, as a click_point has them (the read-back, the tool's schema).
        double ix = (screenX - image.Area[0]) * image.Scale, iy = (screenY - image.Area[1]) * image.Scale;
        if (image.PointScale > 0)
        {
            ix = ix / image.Width * image.PointScale;
            iy = iy / image.Height * image.PointScale;
        }
        return new PlannedStep(SlmPlanner.ClickPoint, new JsonObject
        {
            ["x"] = (int)Math.Round(ix),
            ["y"] = (int)Math.Round(iy),
            ["label"] = label,
            ["screen_x"] = screenX,
            ["screen_y"] = screenY,
            ["vision"] = SlmPlanner.TextVision,
        });
    }

    /// <summary>
    /// Vision fast click: the object of a plain single click ("the blue tick" in "can you click the
    /// blue tick"), or null when <paramref name="heard"/> is not one. A single click is an optional
    /// routing.request_openers, then one slm.vision.click_verbs verb, then at least one word, with no
    /// comma and no "and" or "then" joining another action.
    /// </summary>
    public string? SingleClickObject(string heard)
    {
        if (heard.Contains(',') || heard.Contains(';')) return null;
        var words = Words(heard);
        var at = OpenerLength(words);
        var verb = _config.Vision.ClickVerbs
            .Select(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .OrderByDescending(v => v.Length)
            .FirstOrDefault(v => at + v.Length < words.Count && v.Select((p, i) => words[at + i] == p).All(x => x));
        if (verb is null) return null;
        var rest = words.Skip(at + verb.Length).ToList();
        if (rest.Any(w => w is "and" or "then")) return null;
        return string.Join(' ', rest);
    }

    /// <summary>How many of <paramref name="words"/> are a routing.request_openers at the start ("can you"), else 0.</summary>
    private int OpenerLength(IReadOnlyList<string> words)
    {
        foreach (var opener in _requestOpeners.OrderByDescending(o => o.Length))
        {
            var parts = opener.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= words.Count && parts.Select((p, i) => words[i] == p).All(x => x)) return parts.Length;
        }
        return 0;
    }

    /// <summary>The words heard, lower case, "double-click" as "double click", without end punctuation.</summary>
    private static List<string> Words(string heard) =>
        [.. heard.ToLowerInvariant().Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', '!', '?', '"', '\'', ':'))
            .Where(w => w.Length > 0)];

    /// <summary>The id of a control numbered on the image whose whole name is among <paramref name="what"/>'s words, or null.</summary>
    private static string? NamedMark(string what, ScreenSnapshot screen, SlmImage image)
    {
        var words = Words(what).ToHashSet(StringComparer.Ordinal);
        foreach (var number in image.Marks)
        {
            if (screen.Controls.FirstOrDefault(c => c.Id == $"c{number}") is not { } control) continue;
            var name = Words(control.Name);
            if (name.Count > 0 && name.All(words.Contains)) return control.Id;
        }
        return null;
    }

    /// <summary>A label from the words heard: the object of a single click, else the words themselves.</summary>
    private string ClickObject(string heard) => SingleClickObject(heard) ?? heard;

    /// <summary>
    /// Vision fast click: a plain single click skips the planner. The aim points at what the words
    /// mean, and that one click_point is pinned and bound as any planned step (a point on a control
    /// is a click on that control). Null when it is not a single click, the aim fails, or the step
    /// does not pin or bind: the planner is asked as before.
    /// </summary>
    private async Task<Intent?> FastClickAsync(Intent grammar, double heardConfidence, string heard, ScreenSnapshot screen, SlmImage? image,
        Stopwatch watch, IClock clock, CancellationToken ct)
    {
        if (image is null || !_config.Vision.Aim || !_config.Vision.FastClick || SingleClickObject(heard) is not { } what) return null;
        // OCR text pointing (17 Dec 2026): words that say they mean text ("the word Accuracy", "after
        // Costs") are placed from OCR before anything else; a bare name ("click Accuracy") only when
        // no numbered control has that name.
        var anchoring = Stopwatch.StartNew();
        var request = image.Text.Count > 0 ? TextAnchor.Parse(what) : null;
        var hit = request is { Explicit: true } ? TextAnchor.Resolve(request, image.Text, image.Area, ContentOf(screen)) : null;
        // A numbered control named in the words ("click the Edit menu" with Edit numbered): the planner
        // picks the number, which binds to the control itself; a point can land beside it (17 Dec
        // 2026: (163, 162), left of Edit at [178, 128, 80, 70]).
        if (hit is null && NamedMark(what, screen, image) is { } named)
        {
            Log?.Invoke($"slm vision: no fast click, a numbered control is named ({named}); asking the planner");
            return null;
        }
        if (hit is null && request is { Explicit: false }) hit = TextAnchor.Resolve(request, image.Text, image.Area, ContentOf(screen));
        var anchorMs = anchoring.ElapsedMilliseconds;
        PlannedStep step;
        var aiming = Stopwatch.StartNew();
        var aimed = hit is not { Candidates: 1 };
        if (hit is { Candidates: 1 })
        {
            // One place fits: no model call at all.
            step = TextStep(hit, request!, image, hit.X, hit.Y);
            TextAnchored?.Invoke(grammar.UtteranceId, 1, 0, anchorMs);
            Log?.Invoke($"slm vision: text anchor ({hit.Relation.ToString().ToLowerInvariant()}) in {anchorMs} ms, no aim");
        }
        else
        {
            var at = await AimAsync(image, null, heard, ct).ConfigureAwait(false);
            Aimed?.Invoke(grammar.UtteranceId, 1, aiming.ElapsedMilliseconds, at is null ? 1 : 0);
            if (hit is not null)
            {
                // Several places fit: the aim only says which.
                var snapped = Snap(hit, at, image, out var note);
                TextAnchored?.Invoke(grammar.UtteranceId, 1, 1, anchorMs);
                Log?.Invoke($"slm vision: {hit.Candidates} places fit the words; {note}");
                step = TextStep(hit, request!, image, snapped.X, snapped.Y);
            }
            else if (at is null)
            {
                Log?.Invoke($"slm vision: fast click aim failed in {aiming.ElapsedMilliseconds} ms; asking the planner");
                return null;
            }
            else
            {
                step = new PlannedStep(SlmPlanner.ClickPoint, new JsonObject { ["x"] = at.Value.X, ["y"] = at.Value.Y, ["label"] = at.Value.Label ?? what });
            }
        }
        var how = aimed ? $"aim {aiming.ElapsedMilliseconds} ms" : $"text anchor {anchorMs} ms";
        return ClickIntent(grammar, heardConfidence, step, screen, image, watch, clock, how);
    }

    /// <summary>One click step pinned and bound as a plan of one (a fast click); null when it does not pin or bind.</summary>
    private Intent? ClickIntent(Intent grammar, double heardConfidence, PlannedStep step, ScreenSnapshot screen, SlmImage image,
        Stopwatch watch, IClock clock, string how)
    {
        if (SlmPlanner.Pin([step], screen, image, out var problem) is not [var pinned] || _planner.Bind(pinned, screen, out problem) is not { } bound)
        {
            Log?.Invoke($"slm vision: fast click did not bind ({problem}); asking the planner");
            return null;
        }
        var latency = watch.ElapsedMilliseconds;
        var readBack = SlmPlanner.ReadBack([pinned]);
        Log?.Invoke($"slm vision: fast click in {latency} ms ({how}): {readBack}");
        FastClicked?.Invoke(grammar.UtteranceId);
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, [pinned]) { Out = grammar.IntentId, Saw = image.HasPicture };
        var intent = StepIntent(run, bound, grammar.IntentId, grammar.SnapshotId, latency, image.HasPicture ? _assist.VisionModel ?? _assist.Model : "ocr", clock, screen);
        intent.Args[ReadBackArg] = readBack;
        intent.Args["slm_fast_click"] = true;
        lock (_runs) _runs[intent.IntentId] = run;
        return intent;
    }

    /// <summary>
    /// Vision on demand (17 Dec 2026): a single click on words the OCR read places in one place
    /// ("click the word Accuracy", "click Costs", "click the second results", "click after Costs"),
    /// built with no image and no model. A bare name a control has ("click Edit") is left to the
    /// planner, as the fast click leaves it. Null when it is not such a click.
    /// </summary>
    private Intent? TextClick(Intent grammar, double heardConfidence, string heard, ScreenSnapshot screen, SlmImage? text,
        Stopwatch watch, IClock clock)
    {
        if (text is not { Text.Count: > 0 } || SingleClickObject(heard) is not { } what || TextAnchor.Parse(what) is not { } request) return null;
        var anchoring = Stopwatch.StartNew();
        if (!request.Explicit && NamedControl(what, screen) is not null) return null;
        if (TextAnchor.Resolve(request, text.Text, text.Area, ContentOf(screen)) is not { Candidates: 1 } hit) return null;
        var anchorMs = anchoring.ElapsedMilliseconds + text.TextMs;
        TextAnchored?.Invoke(grammar.UtteranceId, 1, 0, anchorMs);
        return ClickIntent(grammar, heardConfidence, TextStep(hit, request, text, hit.X, hit.Y), screen, text, watch, clock, $"text anchor {anchorMs} ms, no image");
    }

    /// <summary>The id of a control on screen whose whole name is among <paramref name="what"/>'s words, or null.</summary>
    private static string? NamedControl(string what, ScreenSnapshot screen)
    {
        var words = Words(what).ToHashSet(StringComparer.Ordinal);
        foreach (var control in screen.Controls)
        {
            var name = Words(control.Name);
            if (name.Count > 0 && name.All(words.Contains)) return control.Id;
        }
        return null;
    }

    /// <summary>The model asked the person something (ask_user): the utterance and the question.</summary>
    public event Action<int, string>? Asked;

    /// <summary>
    /// Each planner request that got an answer: the words, the live part of the prompt exactly as
    /// sent (the fixed part is <see cref="SlmPlanner.System"/> and the tools), and the whole
    /// prompt's size in tokens when the server said (10 Dec 2026).
    /// </summary>
    public event Action<string, string, int?>? Prompted;

    /// <summary>Whether this escalation plans with step tools: the server has the tool model; else the menu.</summary>
    public bool UsesPlanner => _assist.SupportsTools;

    /// <summary>On a step (29 Dec 2026): it runs when what it names is on the screen, and is passed over when it is not ("Don't save", after a window was closed).</summary>
    public const string IfThereArg = "if_there";

    /// <summary>On a click in a list (29 Dec 2026): the name was typed into the list's search box already.</summary>
    internal const string LookedUpArg = "looked_up";

    /// <summary>A plan being run: its steps, the next to send, the intent now out, and whether it was repaired.</summary>
    private sealed class PlanRun(int id, Intent grammar, double confidence, List<PlannedStep> steps)
    {
        public int Id { get; } = id;
        public Intent Grammar { get; } = grammar;
        public double Confidence { get; } = confidence;
        public List<PlannedStep> Steps { get; set; } = steps;
        /// <summary>Index into <see cref="Steps"/> of the step now out.</summary>
        public int Current { get; set; }
        public int Out { get; set; }
        public bool Repaired { get; set; }
        /// <summary>Phase 3: re-planned once already (after ui_find, or a window change).</summary>
        public bool Replanned { get; set; }
        /// <summary>Phase 4: the rest of the plan, still decoding after step 1 started early; NextAsync waits for it.</summary>
        public Task? Rest { get; set; }
        public List<string> Done { get; } = [];
        /// <summary>17 Dec 2026: what sent the plan to a repair, as a code ("not_found", "blocked:focus_changed"), for <see cref="PlanStop"/>.</summary>
        public string Cause { get; set; } = "";
        /// <summary>17 Dec 2026: the rest of an early-started plan could not follow step 1 ("rest_unusable", "rest_other_start").</summary>
        public string? RestLost { get; set; }
        /// <summary>17 Dec 2026: reads the screen again, for a step whose control is not there yet (a page still loading); null: no waiting.</summary>
        public Func<CancellationToken, Task<ScreenSnapshot>>? Recapture { get; set; }
        /// <summary>17 Dec 2026: the window's title when the step now out was sent.</summary>
        public string? TitleAtSend { get; set; }
        /// <summary>Vision on demand: the plan was made with the image, so a repair is shown it too.</summary>
        public bool Saw { get; set; }
        /// <summary>Phase 1 (slm.plan_cache): the cache key of the words and screen, set when the cache is on.</summary>
        public string? CacheKey { get; set; }
        /// <summary>Phase 1: the plan came from the cache, not the model.</summary>
        public bool FromCache { get; set; }
        /// <summary>slm.goal_agent: how many times the model was asked, after the plan ran, whether the goal is reached.</summary>
        public int GoalRounds { get; set; }
        /// <summary>slm.goal_agent: the goal check was asked again once after it said done too early (a half-done step, a part left).</summary>
        public bool PushedOnce { get; set; }
        /// <summary>act.check_picture (23 Dec 2026): the model was asked to look again after a last click that changed nothing.</summary>
        public bool LookedAgain { get; set; }
        /// <summary>The state ("on", "off") the step now out sets its control to, or null.</summary>
        public string? Sets { get; set; }
        /// <summary>slm.goal_lane: the plan came down the goal path; repairs and second looks ask with the goal page and keep to its rules.</summary>
        public bool Goal { get; init; }
        /// <summary>28 Dec 2026: read from the words themselves (<see cref="WebWords"/>, <see cref="PlainWords"/>), not planned by the model, which is not asked whether it is done.</summary>
        public bool AsSaid { get; init; }
        /// <summary>When a step does not work the model is not asked for another way (<see cref="WebPlan.Final"/>).</summary>
        public bool Final { get; init; }
        /// <summary>The name on the screen of the control the last step picked: what a Delete after it deletes.</summary>
        public string? Picked { get; set; }
        /// <summary>Index of the first step planned after the plan was first read out (a repair, a second look): no yes has covered it.</summary>
        public int AddedFrom { get; set; } = int.MaxValue;
        /// <summary>act.check_field (23 Dec 2026): the text field the plan clicked last, while the cursor should still be in it (args.into).</summary>
        public JsonObject? Field { get; set; }
        /// <summary>act.one_step_search (23 Dec 2026): how many steps the intent now out does.</summary>
        public int Together { get; set; } = 1;
        /// <summary>29 Dec 2026: the page's own search box could not be used, and the web was searched on that site.</summary>
        public bool SearchedElsewhere { get; set; }
        /// <summary>act.one_step_search: the search in one step did not work; the plan's own steps are used.</summary>
        public bool OneByOne { get; set; }
        /// <summary>act.pause_plans (23 Dec 2026): the app that was in front when the step now out was bound.</summary>
        public FocusedApp? On { get; set; }
        /// <summary>29 Dec 2026: the title of the window then. While it is the same, the page is still the old one.</summary>
        public string? Title { get; set; }
        /// <summary>act.pause_plans: the intent now out only goes back to the plan's app; then the plan goes on from this.</summary>
        public PausedAt? GoingBack { get; set; }
    }

    /// <summary>Phase 1 (slm.plan_cache): plans that ran to the end, used again for the same words on the same kind of screen.</summary>
    public PlanCache Plans { get; set; } = new();

    /// <summary>Phase 1: the cached plan for these words on this screen, its first step bound and sent; null when there is none or it no longer binds.</summary>
    private Intent? FromCache(Intent grammar, double heardConfidence, string heard, ScreenSnapshot screen, Stopwatch watch, IClock clock)
    {
        if (!_config.PlanCache) return null;
        var key = PlanCache.Key(heard, screen);
        if (Plans.Find(key) is not { Count: > 0 } steps) return null;
        var aimed = _planner.AimAtApps(steps, screen).ToList();
        if (_planner.Bind(aimed[0], screen, out var problem) is not { } first)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> cached plan does not fit this screen ({problem}); forgotten");
            Plans.Forget(key);
            return null;
        }
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId, CacheKey = key, FromCache = true };
        if (AskWhich(run, first, screen, grammar.IntentId, clock) is { } which) return which;
        var intent = StepIntent(run, first, grammar.IntentId, grammar.SnapshotId, watch.ElapsedMilliseconds, "plan_cache", clock, screen);
        intent.Args[ReadBackArg] = SlmPlanner.ReadBack(aimed);
        intent.Args["slm_cached"] = true;
        lock (_runs) _runs[intent.IntentId] = run;
        Log?.Invoke($"slm plan: \"{heard}\" -> {aimed.Count} step{(aimed.Count == 1 ? "" : "s")} from the plan cache in {watch.ElapsedMilliseconds} ms: {intent.Args[ReadBackArg]}");
        return intent;
    }

    /// <summary>Phase 1: a cached plan that failed is not used again.</summary>
    private void ForgetCached(PlanRun run)
    {
        if (!run.FromCache || run.CacheKey is null) return;
        Plans.Forget(run.CacheKey);
        Log?.Invoke($"slm plan #{run.Id}: cached plan failed; forgotten");
    }

    private readonly Dictionary<int, PlanRun> _runs = [];

    /// <summary>Whether <paramref name="intentId"/> is a step of a queued plan: its result goes to <see cref="NextAsync"/>.</summary>
    public bool IsQueued(int intentId)
    {
        lock (_runs) return _runs.ContainsKey(intentId);
    }

    /// <summary>A step that did not run (dropped, refused): its plan ends there.</summary>
    public void Forget(int intentId)
    {
        lock (_runs) _runs.Remove(intentId);
    }

    /// <summary>
    /// The step tool names of the plan <paramref name="intentId"/> is a step of ("open_app",
    /// "type_text"), for the field log (Phase 0, 10 Dec 2026: names only, never the words); null
    /// when it is not a queued plan step.
    /// </summary>
    public IReadOnlyList<string>? PlanTools(int intentId)
    {
        lock (_runs) return _runs.TryGetValue(intentId, out var run) ? [.. run.Steps.Select(s => s.Tool)] : null;
    }

    /// <summary>The steps of that plan in words, for the status bar: "Open Notepad", "Type “hello”". Null when it is not a queued plan step.</summary>
    public IReadOnlyList<string>? PlanSteps(int intentId)
    {
        lock (_runs) return _runs.TryGetValue(intentId, out var run) ? [.. run.Steps.Select(s => SlmPlanner.ReadBack([s]))] : null;
    }

    /// <summary>"stop": every queued plan ends here; no later step is sent.</summary>
    public int ForgetAll()
    {
        lock (_runs)
        {
            var count = _runs.Count;
            _runs.Clear();
            return count;
        }
    }

    /// <summary>
    /// 21 Dec 2026: the words the planner reads, with spoken web addresses joined ("go to amazon dot in" -> "go to
    /// amazon.in"), so the model, and the checks after it, have the address as said (<see cref="SpokenAddress"/>).
    /// </summary>
    private string PlanWords(Intent grammar) => SpokenAddress.Join(Heard(grammar), _planner.WebEndings);

    /// <summary>
    /// Ask the planner. Null when the server gave no answer at all (refused tools): the menu is
    /// tried. Otherwise one intent: the plan's first step (the rest are queued), or kind none.
    /// </summary>
    private async Task<IReadOnlyList<Intent>?> PlanAsync(Intent grammar, double heardConfidence, ScreenSnapshot screen, PipelineState state,
        IClock clock, CancellationToken ct)
    {
        var heard = PlanWords(grammar);
        var watch = Stopwatch.StartNew();
        var mode = VisionMode;
        var why = EyesReason.None;
        var looks = 0;
        SlmImage? image = null;
        try
        {
            if (!_thinkingHard.Value && FromCache(grammar, heardConfidence, heard, screen, watch, clock) is { } cached) return [cached];
            if (mode == VisionMode.Always) image = await LookAsync(screen, grammar.UtteranceId, ct).ConfigureAwait(false);
            else if (mode == VisionMode.OnDemand)
            {
                // Vision on demand: words OCR read in one place are clicked with no image and no model;
                // the image goes only when the words need eyes.
                var text = await ReadTextAsync(screen, ct).ConfigureAwait(false);
                if (TextClick(grammar, heardConfidence, heard, screen, text, watch, clock) is { } anchored) return [anchored];
                why = NeedsEyes(heard, screen, text?.Text, text?.Area);
                if (why != EyesReason.None)
                {
                    Log?.Invoke($"slm vision: \"{heard}\" needs eyes ({why})");
                    image = await LookAsync(screen, grammar.UtteranceId, ct).ConfigureAwait(false);
                }
            }
            // Vision fast click: "click the blue tick" needs no plan, only a point.
            if (await FastClickAsync(grammar, heardConfidence, heard, screen, image, watch, clock, ct).ConfigureAwait(false) is { } fast) return [fast];
            var offerLook = mode == VisionMode.OnDemand && image is null;
            var (planned, retry) = await PlanWithAsync(grammar, heardConfidence, heard, screen, state, clock, image, offerLook, watch, ct).ConfigureAwait(false);
            if (retry is null || !offerLook) return planned;
            // Vision on demand: the model asked to see (look), or its control is not on screen: once more with the image.
            if (retry == EyesReason.LookTool) looks++;
            why = retry;
            image = await LookAsync(screen, grammar.UtteranceId, ct).ConfigureAwait(false);
            if (image is null) return planned;
            Log?.Invoke($"slm vision: \"{heard}\" asked again with the image ({retry})");
            if (await FastClickAsync(grammar, heardConfidence, heard, screen, image, watch, clock, ct).ConfigureAwait(false) is { } again) return [again];
            return (await PlanWithAsync(grammar, heardConfidence, heard, screen, state, clock, image, offerLook: false, watch, ct).ConfigureAwait(false)).Intents;
        }
        finally
        {
            VisionDecided?.Invoke(grammar.UtteranceId, new VisionDecision(mode, why, image is not null, looks));
        }
    }

    /// <summary>
    /// One planner request and its plan. Retry, with vision on demand and no image: the model called
    /// look (<see cref="EyesReason.LookTool"/>), or the plan names a control that is not on screen
    /// (<see cref="EyesReason.BindRetry"/>); Intents is then what to send if the image cannot be had.
    /// </summary>
    private async Task<(IReadOnlyList<Intent>? Intents, string? Retry)> PlanWithAsync(Intent grammar, double heardConfidence, string heard,
        ScreenSnapshot screen, PipelineState state, IClock clock, SlmImage? image, bool offerLook, Stopwatch watch, CancellationToken ct,
        string? correction = null)
    {
        var model = _assist.Model;
        // Phase 4: words that strongly name one property or page go with that tool named.
        var route = _planner.Retrieval.Route(heard);
        if (route is not null && correction is null) Log?.Invoke($"slm plan: \"{heard}\" -> routed to {route}");
        // Phase 4 (streamed): a safe first step starts while the rest decodes (not on a corrected answer).
        // slm.cover_all: a request in several parts waits for the whole plan, which may be asked for again.
        // slm.recipes (19 Dec 2026, goal bench all-on5: "back to the normal calculator please" restored the window
        // early, so the calculator-mode rule never ran): words naming a Calculator mode wait for the whole plan.
        // slm.stream_lines (21 Dec 2026): the short planner's early start may come before a plan in several parts is
        // whole; RestOfPlanAsync asks once more for parts left out while step 1 runs.
        var firstCall = heardConfidence >= EarlyStartConfidence && correction is null && !_wholePlan.Value && (!Short(image) || _config.StreamLines)
            && !(_config.CoverAll && SlmPlanner.Parts(heard).Count > 1 && !Short(image))
            && !(_config.Recipes && SlmPlanner.CalculatorModeAsked(heard) is not null)
            ? new TaskCompletionSource<SlmToolCall>(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        // slm.goal_lane (22 Dec 2026): words the pre-filter held back came this far only as a goal: no command is in them.
        if (Short(image) && correction is null && OnlyAsGoal(heard, screen)) return (await PlanGoalAsync(grammar, heardConfidence, heard, screen, state, clock, watch, ct).ConfigureAwait(false), null);
        // Said a moment ago already: whoever says the same words again means the PC (27 Dec 2026), whatever came of them the first time.
        var again = SaidAgain(heard, grammar.UtteranceId, clock.NowMs);
        if (again && !V2.ShortPlanner.IsOrder(heard, _goalVerbs)) SlmRepairs.Hit("remark check: said again, so not asked");
        var (remark, sureNo) = Short(image) && correction is null && !again && !V2.ShortPlanner.IsOrder(heard, _goalVerbs) ? AskRemarkAsync(heard, ct) : (null, null);
        var asking = AskPlannerAsync(Short(image) ? _short.User(heard, screen, state, correction)
                : WithMarks(_planner.User(heard, screen, state), screen, image) + (correction ?? ""), heard, watch, ct, route,
            firstCall is null ? null : c => firstCall.TrySetResult(c), image, offerLook, screen);
        if (firstCall is not null && await Task.WhenAny(asking, firstCall.Task).ConfigureAwait(false) == firstCall.Task
            && await SaidToDoAsync(remark).ConfigureAwait(false)
            && EarlyStart(grammar, heardConfidence, heard, firstCall.Task.Result, asking, screen, watch.ElapsedMilliseconds, model, clock, image, state) is { } started)
        {
            return ([started], null);
        }
        var reply = await asking.ConfigureAwait(false);
        if (reply.Failed)
        {
            var failed = Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, model, null, clock);
            failed.Args[RejectedKindArg] = reply.TimedOut ? RejectedKind.Timeout : RejectedKind.Error;
            return ([failed], null);
        }
        if (reply.Reply is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> no answer after {watch.ElapsedMilliseconds} ms; trying the menu");
            return (null, null);
        }
        // slm.goal_lane: a goal, and the command page found no step in the words: a plan of its own. Nothing of this one has run.
        if (await TakesGoalPathAsync(sureNo, SlmTools.Calls(reply.Reply), heard, screen, ct).ConfigureAwait(false))
            return (await PlanGoalAsync(grammar, heardConfidence, heard, screen, state, clock, watch, ct).ConfigureAwait(false), null);
        if (reply.Reply.Model.Length > 0) model = reply.Reply.Model;
        var latency = watch.ElapsedMilliseconds;
        var calls = SlmTools.Calls(reply.Reply);
        var said = calls.Count == 0 ? $"\"{Short(reply.Reply.Content)}\"" : string.Join("; ", calls.Select(c => $"{c.Name}({c.RawArguments})"));
        if (reply.Reply.Error is { } error)
        {
            // 16 Dec 2026: the server could not parse a call and ended the stream; the calls before it stand.
            Log?.Invoke($"slm plan: \"{heard}\" -> the server stopped with an error after {latency} ms: {error}");
            if (calls.Count == 0)
            {
                var broken = Fallback(grammar, ReasonUnavailable, latency, model, null, clock);
                broken.Args[RejectedKindArg] = RejectedKind.Error;
                return ([broken], null);
            }
        }
        // Vision on demand: look is a request for the image, never a step.
        if (calls.Any(c => c.Name.Trim().Equals(SlmPlanner.Look, StringComparison.OrdinalIgnoreCase)))
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> asks to see the screen in {latency} ms: {said}");
            if (offerLook) return ([Fallback(grammar, ReasonNotACommand, latency, model, null, clock)], EyesReason.LookTool);
            calls = [.. calls.Where(c => !c.Name.Trim().Equals(SlmPlanner.Look, StringComparison.OrdinalIgnoreCase))];
        }
        if (Short(image) && reply.Reply.Cut)
        {
            SlmRepairs.Hit("short planner: answer cut off, its last line dropped");
            Log?.Invoke($"slm plan: \"{heard}\" -> the answer ran out of room after {latency} ms; {calls.Count} whole step{(calls.Count == 1 ? "" : "s")} kept");
            if (calls.Count == 0 && !(remark is not null && await V2.RemarkCheck.SettleAsync(remark).ConfigureAwait(false)))
                return ([Invalid(grammar, latency, model, "the answer was cut off", RejectedKind.CutOff, clock)], null);
        }
        if (calls.Count == 0)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> not a command ({said}) in {latency} ms");
            return ([Fallback(grammar, ReasonNotACommand, latency, model, null, clock)], null);
        }
        var remarkSaid = remark is not null && await V2.RemarkCheck.SettleAsync(remark).ConfigureAwait(false);
        if (remarkSaid && ChatOn && _planner.Read(calls, out _) is { } remarkSteps && remarkSteps.Where(s => s.Tool == SlmPlanner.Reply).ToList() is { Count: > 0 } toAnswer)
        {
            // Run log, 21 Dec 2026 (utterance 113): the remark check said "no" and the plan's reply went with the
            // steps. A remark that the planner answers is talk: the reply stands, the steps do not.
            SlmRepairs.Hit("short planner: a remark, so no steps; its reply is answered");
            Log?.Invoke($"slm plan: \"{heard}\" -> a remark, not a request; answered, no steps ({said}) in {watch.ElapsedMilliseconds} ms");
            StartChat(toAnswer, heard, grammar.UtteranceId, screen, out var held);
            return ([Answers(grammar, latency, model, clock, held == toAnswer.Count)], null);
        }
        if (remark is not null && !remark.IsCompleted) SlmRepairs.Hit("remark check: too late, so not used");
        if (remarkSaid)
        {
            // How sure, for the log: without it nobody could say why the same words did something once and not the next time.
            var no = sureNo is null ? 1 : await sureNo.ConfigureAwait(false);
            SlmRepairs.Hit(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"remark check: no at {no:0.00}"));
            if (no < V2.RemarkCheck.Drop && _planner.Read(calls, out _) is { Count: > 0 })
            {
                SlmRepairs.Hit("short planner: maybe a remark, so it asks first");
                Log?.Invoke($"slm plan: \"{heard}\" -> maybe a remark: asking first ({said})");
                heardConfidence = Math.Min(heardConfidence, AskFirst);
                remarkSaid = false;
            }
        }
        if (remarkSaid)
        {
            SlmRepairs.Hit("short planner: a remark, so no steps");
            Log?.Invoke($"slm plan: \"{heard}\" -> a remark, not a request ({said}) in {watch.ElapsedMilliseconds} ms");
            return ([Fallback(grammar, ReasonNotACommand, latency, model, null, clock)], null);
        }
        var steps = _planner.Read(calls, out var problem);
        if (steps is null)
        {
            // 17 Dec 2026 (field log: 20 plans in 4 days came to nothing, the whole plan thrown away
            // for one unreadable call): the model is told what was wrong and asked once more.
            if (correction is null && CanCorrect(watch, ct))
            {
                Log?.Invoke($"slm plan: \"{heard}\" -> unreadable ({problem}): {said}; asking once more");
                return await PlanWithAsync(grammar, heardConfidence, heard, screen, state, clock, image, offerLook, watch, ct,
                    Short(image) ? V2.ShortPlanner.Correction(reply.Reply.Content) : Correction(said, problem!)).ConfigureAwait(false);
            }
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return ([Invalid(grammar, latency, model, problem, RejectedKind.BadCall, clock, "invalid_call")], null);
        }
        if (steps.Count > 0 && steps.All(s => s.Tool == SlmPlanner.Say))
        {
            // Vision, Week 2: an answer about the screen, shown on the bar; nothing runs.
            var answer = string.Join(" ", steps.Select(s => s.Text("text")));
            Log?.Invoke($"slm plan: \"{heard}\" -> says \"{Short(answer)}\" in {latency} ms");
            var told = Fallback(grammar, ReasonSays, latency, model, null, clock);
            told.Args["slm_say"] = answer;
            Said?.Invoke(grammar.UtteranceId, answer);
            return ([told], null);
        }
        if (steps.FirstOrDefault(s => s.Tool == SlmPlanner.AskUser) is { } ask)
        {
            var question = ask.Text("question")!;
            Log?.Invoke($"slm plan: \"{heard}\" -> asks \"{question}\" in {latency} ms");
            var none = Fallback(grammar, ReasonAsks, latency, model, null, clock);
            none.Args["slm_question"] = question;
            Asked?.Invoke(grammar.UtteranceId, question);
            return ([none], null);
        }
        steps = SlmPlanner.KeepSaid(steps, heard, out var unsaid, _config.RelatedClicks, screen: screen);
        if (unsaid.Count > 0) Log?.Invoke($"slm plan: \"{heard}\" -> left out, never said: {string.Join("; ", unsaid)}");
        steps = Worded(steps, heard, screen);
        // slm.recipes (19 Dec 2026, desktop bench all-on4: "put the calculator back in standard mode" planned
        // system_set media 3 of 3): words that name the calculator and one of its modes are that mode's keys.
        if (_config.Recipes && SlmPlanner.CalculatorModeAsked(heard) is { } calculatorMode && SlmPlanner.Parts(heard).Count <= 1
            && !steps.Any(s => s.Tool == SlmPlanner.PressKeys && s.Text("keys")?.ToLowerInvariant() is "alt+1" or "alt+2" or "alt+4"))
        {
            SlmRepairs.Hit("calculator mode from the words");
            Log?.Invoke($"slm plan: \"{heard}\" -> Calculator {calculatorMode} mode from the words, in place of: {said}");
            steps = SlmPlanner.CalculatorModeSteps(calculatorMode);
        }
        // slm.cover_all (17 Dec 2026, planner bench: every multi-step miss stopped after step 1): fewer
        // steps than parts said is asked for once more, naming the parts.
        if (_config.CoverAll && correction is null && SlmPlanner.Parts(heard) is { Count: > 1 } parts && SlmPlanner.Asked(steps) < parts.Count && CanCorrect(watch, ct))
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> {steps.Count} step{(steps.Count == 1 ? "" : "s")} for {parts.Count} parts: {said}; asking once more");
            return await PlanWithAsync(grammar, heardConfidence, heard, screen, state, clock, image, offerLook, watch, ct,
                Short(image) ? V2.ShortPlanner.Missing(reply.Reply.Content, parts) : SlmPlanner.Missing(said, parts)).ConfigureAwait(false);
        }
        // Chat (21 Dec 2026): replies are answered beside the plan and leave it; compose starts writing now.
        var answers = steps.Count(s => s.Tool == SlmPlanner.Reply);
        steps = StartChat(steps, heard, grammar.UtteranceId, screen, out var heldBack);
        if (steps.Count == 0 && answers > 0 && ChatOn)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> {answers} thing{(answers == 1 ? "" : "s")} to answer, nothing to run, in {latency} ms: {said}");
            return ([Answers(grammar, latency, model, clock, heldBack == answers)], null);
        }
        if (steps.Count == 0)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected (only steps that were never asked for): {said}");
            return ([Invalid(grammar, latency, model, "only steps that were never asked for", RejectedKind.NotSaid, clock, "unsaid_text")], null);
        }
        var aimedAt = await AimStepsAsync(steps, screen, image, heard, grammar.UtteranceId, ct).ConfigureAwait(false);
        if (Seen(aimedAt, screen, image, out problem) is not { } seen)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return ([Invalid(grammar, latency, model, problem, RejectedKind.NotSeen, clock)], null);
        }
        if (seen.Count == 0)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> nothing left to run: {said}");
            return ([Fallback(grammar, ReasonNotACommand, latency, model, null, clock)], null);
        }
        var aimed = _planner.AimAtApps(seen, screen).ToList();
        if (aimed.Count > _planner.PlanLimit)
        {
            problem = $"{aimed.Count} steps, more than slm.max_plan_steps {_config.MaxPlanSteps}";
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return ([Invalid(grammar, latency, model, problem, RejectedKind.TooLong, clock, "too_many_steps")], null);
        }
        // 17 Dec 2026: a search of the website in front runs as its steps, on its search box; none on this page: no plan.
        if (Startable(aimed, screen, out problem, out var cannotStart) is not { } startable)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return ([Invalid(grammar, latency, model, problem, RejectedKind.NotOnScreen, clock, cannotStart)], null);
        }
        aimed = startable;
        // Vision on demand: a text-only plan whose first ui_* step names a control that is not on screen
        // is planned once more with the image (the control may have no name the tree gives).
        if (offerLook && aimed[0].Tool != SlmPlanner.UiFind && SlmPlanner.ContextToolNames.Contains(aimed[0].Tool) && _planner.Bind(aimed[0], screen, out var unbound) is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> step 1 not on screen ({unbound}); asking with the image: {said}");
            return ([Invalid(grammar, latency, model, $"step 1: {unbound}", RejectedKind.NotOnScreen, clock, "step1_not_found")], EyesReason.BindRetry);
        }
        // Phase 3: a plan that starts by looking (ui_find), or whose first ui_* step names a control that
        // is not on screen (a header the model took for a control; desktop run, 10 Dec): search the
        // window now, plan again with what was found, then ask.
        var lookFor = aimed[0].Tool == SlmPlanner.UiFind ? aimed[0].Text("query")
            : SlmPlanner.ContextToolNames.Contains(aimed[0].Tool) && _planner.Bind(aimed[0], screen, out _) is null
                ? string.Join(' ', Text.TextNorm.Parts(Text.TextNorm.Simplify(heard)).Where(w => w.Length > 2 && w is not ("the" or "and" or "please" or "can" or "you")))
            : null;
        if (lookFor is { } query)
        {
            var looking = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId, Cause = "ui_find_first", Saw = image is not null };
            var next = await RepairAsync(looking, $"ui_find(\"{query}\") ran; plan the request with what it found", screen, state, clock, () => grammar.IntentId, ct,
                replan: true, found: await FoundAsync(query, ct).ConfigureAwait(false)).ConfigureAwait(false);
            if (next.Intents.Count == 0)
            {
                Log?.Invoke($"slm plan: \"{heard}\" -> ui_find(\"{query}\") led nowhere: {said}");
                return ([Invalid(grammar, latency, model, $"ui_find \"{query}\" led nowhere", RejectedKind.FoundNothing, clock, "not_on_screen")], offerLook ? EyesReason.BindRetry : null);
            }
            next.Intents[0].Args[ReadBackArg] = SlmPlanner.ReadBack(looking.Steps);
            return ([next.Intents[0]], null);
        }
        var readBack = SlmPlanner.ReadBack(aimed);
        // The first step is bound now, on the screen it was heard on; the rest when their turn comes.
        BoundStep? first;
        if (IsChatStep(aimed[0])) (first, problem) = await BindChatAsync(aimed[0], screen, heard, grammar.UtteranceId, ct).ConfigureAwait(false);
        else first = _planner.Bind(aimed[0], screen, out problem);
        if (first is null && IsChatStep(aimed[0]))
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> stopped (step 1: {problem}): {said}");
            return ([Invalid(grammar, latency, model, $"step 1: {problem}", RejectedKind.Timeout, clock)], null);
        }
        if (first is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected (step 1: {problem}): {said}");
            return ([Invalid(grammar, latency, model, $"step 1: {problem}", RejectedKind.NotOnScreen, clock, "step1_not_found")], offerLook && NamesAControl(aimed[0]) ? EyesReason.BindRetry : null);
        }
        Log?.Invoke($"slm plan: \"{heard}\" -> {aimed.Count} step{(aimed.Count == 1 ? "" : "s")} in {latency} ms: {readBack}");

        // The intent carries how sure the words were.
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed)
        {
            Out = grammar.IntentId,
            TitleAtSend = screen.FocusedApp.WindowTitle,
            Saw = image is not null,
            CacheKey = _config.PlanCache && correction is null && !_thinkingHard.Value ? PlanCache.Key(heard, screen) : null,
        };
        if (AskWhich(run, first, screen, grammar.IntentId, clock) is { } which) return ([which], null);
        var intent = StepIntent(run, first, grammar.IntentId, grammar.SnapshotId, latency, model, clock, screen);
        intent.Args[ReadBackArg] = readBack;
        Wrote(intent, screen);
        lock (_runs) _runs[intent.IntentId] = run;
        return ([intent], null);
    }

    /// <summary>A plan that cannot run: kind none, slm_invalid, with why in a word for the log (<see cref="RejectedKindArg"/>).</summary>
    /// <param name="code">Which check refused it, as a code (args.slm_reject), for the field log and the second look with OCR.</param>
    private Intent Invalid(Intent grammar, long latency, string model, string? problem, string kind, IClock clock, string? code = null)
    {
        var none = Fallback(grammar, ReasonInvalid, latency, model, problem, clock, code);
        none.Args[RejectedKindArg] = kind;
        return none;
    }

    /// <summary>A corrected answer is asked for only with time for one more request left in the utterance's budget.</summary>
    private bool CanCorrect(Stopwatch watch, CancellationToken ct) =>
        !ct.IsCancellationRequested && _assist.IsAvailable && watch.ElapsedMilliseconds + _config.FirstCallTimeoutMs <= _config.PlanBudgetMs;

    /// <summary>What goes after the user part when the model is asked once more because its answer could not be read.</summary>
    public static string Correction(string said, string problem) =>
        $"YOUR LAST ANSWER: {said}\n"
        + $"IT COULD NOT BE USED: {problem}\n"
        + "Answer again: call only the functions you were given, each with all of its required arguments. If it is not a command, answer: none\n";

    /// <summary>
    /// After a step of a queued plan has a result: the next step bound to <paramref name="screen"/>
    /// (captured after the step ran), a repair after a failure, or the end of the plan.
    /// </summary>
    /// <param name="recapture">
    /// 17 Dec 2026: reads the screen again. A step whose control is not on <paramref name="screen"/> yet (a website still
    /// loading after the step before) waits for it, up to <see cref="PageWait"/>. Null: bound on <paramref name="screen"/> only.
    /// </param>
    /// <param name="unchanged">23 Dec 2026: the step was a click, it ran, and nothing on the screen changed.</param>
    public async Task<PlanNext> NextAsync(ActionResult result, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct = default, Func<CancellationToken, Task<ScreenSnapshot>>? recapture = null, bool unchanged = false) =>
        await WithinBudgetAsync(result.UtteranceId, $"next step after intent {result.IntentId}",
            token => NextCoreAsync(result, screen, state, clock, nextIntentId, unchanged, token, recapture), ct, recapture is not null,
            mayThink: result.Error != ActionErrors.Exception).ConfigureAwait(false); // a fault in the app: thinking cannot help

    /// <param name="waits">A page that loads may be waited for.</param>
    private async Task<PlanNext> WithinBudgetAsync(int utteranceId, string what, Func<CancellationToken, Task<PlanNext>> work, CancellationToken ct, bool waits, bool mayThink = true)
    {
        // 17 Dec 2026: a plan's next step (a repair, a re-plan with the image) gets the same overall
        // limit as an utterance, and an exception ends the plan with a reason instead of silently.
        var watch = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Waiting for a page to load has limits of its own (PageWait, for it to settle and for the step's control): not the model's time.
        budget.CancelAfter(_config.PlanBudgetMs + (waits ? (int)(2 * PageWait).TotalMilliseconds : 0));
        using var stop = new CancellationTokenSource(); // ended by StopPlanning
        using var linked = stop.Token.Register(budget.Cancel);
        Planning(stop);
        try
        {
            var next = await work(budget.Token).ConfigureAwait(false);
            if (stop.IsCancellationRequested)
            {
                foreach (var intent in next.Intents) Forget(intent.IntentId);
                return PlanNext.Nothing;
            }
            // "Think more" (21 Dec 2026): a plan that stopped before its end is offered to be thought over.
            if (mayThink && next.Intents.Count == 0 && next.Notice is { } stoppedAt and not (StillPaused or StillPausedNoYes) && OfferThinkMore(utteranceId, stoppedAt) is { } offer) next = next with { Notice = offer };
            return next;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (stop.IsCancellationRequested) return PlanNext.Nothing;
            var why = e is OperationCanceledException or TimeoutException ? "the language model took too long" : $"an error ({e.GetType().Name})";
            Log?.Invoke($"slm plan: {what} gave up after {watch.ElapsedMilliseconds} ms: {why} {e.Message}");
            var stopped = $"Stopped: {why}.";
            return new PlanNext([], (mayThink ? OfferThinkMore(utteranceId, stopped) : null) ?? stopped);
        }
        finally
        {
            Planning(null);
        }
    }

    private async Task<PlanNext> NextCoreAsync(ActionResult result, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, bool unchanged, CancellationToken ct, Func<CancellationToken, Task<ScreenSnapshot>>? recapture)
    {
        PlanRun? run;
        lock (_runs)
        {
            if (!_runs.TryGetValue(result.IntentId, out run)) return PlanNext.Nothing;
            if (result.Status == ActionStatus.NeedsConfirm) return PlanNext.Nothing; // waits for the answer
            _runs.Remove(result.IntentId);
        }
        WasTyped(result);
        run.Recapture = recapture;
        if (run.Rest is { } rest)
        {
            // Phase 4: step 1 started early; the rest of the plan is read before going on.
            await rest.ConfigureAwait(false);
            run.Rest = null;
        }
        if (run.GoingBack is { } held)
        {
            // act.pause_plans: back in the plan's app after "continue"; the plan goes on from where it was held.
            run.GoingBack = null;
            if (result.Status is ActionStatus.Done or ActionStatus.Already) return await GoOnAsync(run, held, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            if (result.Status is not ActionStatus.Failed)
            {
                // A key was held, or its question had no yes: nothing of the plan is lost, so it stays paused.
                lock (_runs) _paused ??= (run, held, clock.NowMs);
                return PlanNext.Nothing with { Notice = result.Status == ActionStatus.Dropped ? StillPausedNoYes : StillPaused };
            }
            return StoppedBefore(run, "the app it was working in could not be brought back");
        }
        var step = run.Current + 1;
        var total = run.Steps.Count;
        switch (result.Status)
        {
            case ActionStatus.Done or ActionStatus.Already:
                for (var together = Math.Min(run.Together, total - run.Current); together > 1; together--)
                {
                    run.Done.Add(SlmPlanner.Describe(run.Steps[run.Current])); // act.one_step_search: one intent did several steps
                    run.Current++;
                }
                run.Done.Add(SlmPlanner.Describe(run.Steps[run.Current]) + (_config.StepResults ? Outcome(result) : ""));
                run.Current++;
                // slm.related_clicks (19 Dec 2026, desktop bench all-on6: after "Turn on now" worked, the goal check
                // pressed it again): the one thing asked for is on or off as the words say, and was read back.
                var stateReached = _config.RelatedClicks && run.Current >= run.Steps.Count && run.Sets is { } set && result.Verified != false
                    && SlmPlanner.StateInWords(Heard(run.Grammar)) == set && SlmPlanner.Parts(Heard(run.Grammar)).Count <= 1;
                if (stateReached) Log?.Invoke($"slm plan #{run.Id}: {(result.Status == ActionStatus.Already ? "already" : "now")} {run.Sets}, as asked; no more steps");
                if (!stateReached && !run.AsSaid && run.Current >= run.Steps.Count && SettingLeftUnchanged(run))
                {
                    // Phase 4 (desktop run, 10 Dec 22:09: "turn on night light" opened the page and said done):
                    // the words asked for a state, the plan only opened the page. Plan the rest on the page now open.
                    var left = run.Steps[^1].Tool == SlmPlanner.Open ? "the Settings page is open, but the setting itself has not been changed yet"
                        : "the menu is open, but what was asked for has not been shown or hidden yet";
                    run.Cause = "setting_unchanged";
                    return await RepairAsync(run, left, screen, state, clock,
                        nextIntentId, ct, replan: true).ConfigureAwait(false);
                }
                if (unchanged) Log?.Invoke($"slm plan #{run.Id}: step {step} of {total} ran and nothing on the screen changed");
                var looks = (_config.GoalAgent || run.Goal && _config.GoalLaneSecondLook) && run.GoalRounds < _config.GoalRounds && !run.FromCache;
                // act.check_picture (23 Dec 2026): a second look costs a model call, so without goal_agent it is taken only when the
                // last click changed nothing, once a plan. Not a failure: a click on what is already chosen changes nothing either.
                if (!stateReached && !run.AsSaid && run.Current >= run.Steps.Count && (looks || unchanged && !run.LookedAgain) && UsesPlanner && _assist.IsAvailable
                    && !EndsByLeaving(run.Steps[^1]) && !(SlmPlanner.FromRecipe(run.Steps[^1]) && SlmPlanner.Parts(Heard(run.Grammar)).Count <= SlmPlanner.Asked(run.Steps)))
                {
                    // Phase 2 (slm.goal_agent): the plan ran; the model looks at the screen now and says
                    // whether the goal is reached, or what to do next.
                    run.GoalRounds++;
                    if (unchanged)
                    {
                        run.LookedAgain = true;
                        if (!looks) run.PushedOnce = true; // one question, not a second one for a part left
                        ForgetCached(run);
                    }
                    if (await GoalNextAsync(run, screen, state, clock, nextIntentId, ct, unchanged ? NothingChanged : null).ConfigureAwait(false) is { } next) return next;
                    total = run.Steps.Count;
                }
                var opensSite = BareSite(run) is not null;
                if (opensSite) screen = await ToTheSiteAsync(run, screen, ct).ConfigureAwait(false);
                total = run.Steps.Count;
                if (run.Current >= run.Steps.Count && run.RestLost is { } lost)
                {
                    // 17 Dec 2026: the plan's other steps could not follow the step started early: said, not "done".
                    var only = $"Only step 1 ran: the rest of the plan {(lost == RestUnusable ? "could not be read" : "started with another step")}.";
                    Log?.Invoke($"slm plan #{run.Id}: {only}");
                    return new PlanNext([], only) { Stop = new PlanStop(run.Id, 1, 1, run.Steps[0].Tool, lost) };
                }
                if (run.Current >= run.Steps.Count)
                {
                    Log?.Invoke($"slm plan #{run.Id}: all {total} steps done");
                    // Phase 1 (slm.plan_cache): a plan the model made that ran as planned is kept.
                    if (run.CacheKey is { } key && !unchanged && !run.FromCache && !run.Repaired && !run.Replanned && !run.Saw && PlanCache.Keepable(run.Steps))
                    {
                        Plans.Keep(key, run.Steps);
                        Log?.Invoke($"slm plan #{run.Id}: kept in the plan cache");
                    }
                    var done = new JsonObject { ["steps"] = total };
                    if (unchanged) done["unchanged"] = true;
                    return PlanNext.Nothing with { Say = new SayMessage(SayKeys.PlanDone, done) };
                }
                if (run.TitleAtSend is { } title)
                {
                    // An app opened or switched to (not one already in front) can take a moment to come up, as a page does.
                    var expectChange = Submits(run, run.Current - 1) || run.Steps[run.Current - 1].Args[SitePages.LeavesArg] is not null
                        || (result.Status == ActionStatus.Done && run.Steps[run.Current - 1].Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp);
                    if (!opensSite) screen = await SettleAsync(run, screen, title, expectChange, ct).ConfigureAwait(false);
                }
                return await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            case ActionStatus.Failed when run.Together > 1 && result.Error == ActionErrors.FieldNotFocused:
                // act.one_step_search: nothing was typed; the plan's own steps, one at a time, without asking the model.
                Log?.Invoke($"slm plan #{run.Id}: the web search in one step did not work; one step at a time");
                run.OneByOne = true;
                if (run.Steps[run.Current].Tool != SlmPlanner.PressKeys && NewTab.InBrowser(screen))
                {
                    run.Done.Add(SlmPlanner.Describe(run.Steps[run.Current])); // the browser is open
                    run.Current++;
                }
                return await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            case ActionStatus.Failed when run.Current + 1 < run.Steps.Count && !run.SearchedElsewhere && NewTab.InBrowser(screen) && SlmPlanner.AddressBar(screen) is { } bar && SlmPlanner.Held(bar) is { } open
                    && SlmPlanner.IsWebAddress(open) && run.Steps[run.Current] is { Tool: SlmPlanner.FocusField } box && box.Args[SlmPlanner.ScreenControlArg] is not null
                    && run.Steps.Skip(run.Current + 1).FirstOrDefault(s => s.Tool != SlmPlanner.PressKeys) is { Tool: SlmPlanner.TypeText } words:
            {
                // 29 Dec 2026, nasa.gov: its search box can't be given the cursor. The web is searched instead, on that site.
                SlmRepairs.Hit("a search box that takes no cursor: the web is searched, on that site");
                run.SearchedElsewhere = true;
                var onward = run.Steps.IndexOf(words) + 2; // the words, and the Enter after them
                run.Steps = [.. run.Steps.Take(run.Current), .. SitePages.WebSearch(words.Text("text")!, open), .. run.Steps.Skip(onward)];
                return await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            }
            case ActionStatus.Failed when result.Verified == false:
            {
                // Phase 4: the step ran but its after-check failed (Block 10 has already tried its other
                // path). Asking the model again could do it twice: stop and say why.
                var what = SlmPlanner.Describe(run.Steps[run.Current]);
                var reason = result.StateAfter is { Length: > 0 } after ? after : result.Error ?? "it did not take effect";
                var stopped = $"Stopped at step {step} of {total}: {what}: {reason}.";
                Log?.Invoke($"slm plan #{run.Id}: {stopped}");
                ForgetCached(run);
                return StopAt(run, stopped, step, what, reason, $"after_check:{result.Error ?? "failed"}");
            }
            case ActionStatus.Failed or ActionStatus.NotSupported or ActionStatus.Blocked:
                var why = result.Error ?? ContractEnum.ToWire(result.Status);
                run.Cause = $"{ContractEnum.ToWire(result.Status)}:{result.Error ?? "-"}";
                var failed = run.Steps[run.Current];
                var noApp = result.Error == ActionErrors.AppNotFound && failed.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp;
                if (noApp && SlmPlanner.GoesToWebsite(run.Steps, run.Current + 1))
                {
                    // 17 Dec 2026 (live run; the model, 5 of 5): "open Flipkart and search for running shoes" came back as
                    // open_app("Flipkart"), then the website itself. No app has that name: the plan goes on to the website,
                    // which is what was asked for. (Asked to repair, the model asked the person instead, 5 of 5.)
                    Log?.Invoke($"slm plan #{run.Id}: step {step} of {total}: no app by that name; the next steps go to a website, so the plan goes on");
                    run.Current++;
                    return await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
                }
                // 17 Dec 2026 (live run): open_app("Flipkart") failed, and the repair planned it again. Said plainly, for any name.
                var problem = noApp
                    ? $"{SlmPlanner.Describe(failed)} did not work: no app called \"{failed.Text("app")}\" is installed on this PC. If it is a website, {(Short(image: null) ? "the site step" : SlmPlanner.GoToWebsite)} opens it"
                    : $"{SlmPlanner.Describe(failed)} did not work ({why})";
                return await RepairAsync(run, problem, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            default:
                // Said no, stopped, dropped: the rest of the plan goes too.
                if (run.Current > 0 || result.Status == ActionStatus.Cancelled)
                    Log?.Invoke($"slm plan #{run.Id}: ended at step {step} of {total} ({ContractEnum.ToWire(result.Status)})");
                // The bar already shows these ("Not done: <step>", "Stopped"): the person's own no or stop.
                return PlanNext.Nothing;
        }
    }

    /// <summary>
    /// slm.step_results (21 Dec 2026, from Qwen-Agent, which hands the model each tool's output): what a step that ran
    /// is known to have done, after the step in the lists of steps done that a repair or a goal check reads:
    /// " (now: on)", " (it was already so)", " (it ran, but no change was seen)". Before, the model saw only which
    /// steps ran and guessed the rest (goal bench, 19 Dec: "Turn on now" pressed again after it worked). Nothing
    /// for a step that was not checked, and never the state of a password field.
    /// </summary>
    public static string Outcome(ActionResult result)
    {
        var state = !result.Sensitive && result.StateAfter is { } after && after.Trim().Length > 0
            ? SlmPlanner.Clip(after.Trim() == "foreground" ? "in front" : after.Trim().Replace('_', ' '), 40) : null;
        return result switch
        {
            { Status: ActionStatus.Already } => state is null ? " (it was already so)" : $" (it was already {state})",
            { Verified: false } => " (it ran, but no change was seen)",
            { Verified: true } => state is null ? " (done, and checked)" : $" (now: {state})",
            _ => "",
        };
    }

    private static readonly HashSet<string> StateWords = new(StringComparer.Ordinal) { "on", "off", "enable", "disable", "activate", "deactivate" };

    /// <summary>
    /// The plan ran and only opened a Settings page, but the words asked for a state ("turn on night
    /// light"): nothing changed the setting itself (no ui_toggle, ui_set_value or system_set).
    /// </summary>
    private static bool SettingLeftUnchanged(PlanRun run)
    {
        if (run.Steps.Count == 0 || run.Steps.Any(s => s.Tool is SlmPlanner.UiToggle or SlmPlanner.UiSetValue or SlmPlanner.SystemSet)) return false;
        // "How much space is left on my laptop" has an "on", and is no wish to switch anything (29 Dec 2026: "the setting itself has not been changed yet").
        if (V2.GoalRules.AsksToKnow(Heard(run.Grammar))) return false;
        var heard = " " + TextNorm.Simplify(Heard(run.Grammar)) + " ";
        var words = TextNorm.Parts(heard.Trim());
        return run.Steps[^1].Tool switch
        {
            SlmPlanner.Open => words.Any(StateWords.Contains),
            // Desktop run, 10 Dec 22:09: "hide the status bar" clicked View and said done: a menu opened for a part of the window.
            SlmPlanner.Click => words.Any(w => w is "hide" or "show" or "toggle") && SlmPlanner.UiParts.Any(p => heard.Contains($" {p} ", StringComparison.Ordinal)),
            _ => false,
        };
    }

    /// <summary>Binds the current step to the screen now and sends it; a step that cannot bind is repaired.</summary>
    private async Task<PlanNext> SendCurrentAsync(PlanRun run, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct)
    {
        var planned = run.Steps[run.Current];
        if (planned.Args[SlmPlanner.RowArg] is not null && planned.Args[LookedUpArg] is null && planned.Text("name") is { } who && SlmPlanner.RowsOf(who, screen).Count == 0
            && PlainWords.LookUp(who, screen) is { } lookUp)
        {
            // 29 Dec 2026: the list begins with the latest chats and ends where the window does; the box above it finds the others.
            Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count}: not in the list, looked up with its search box");
            var again = new JsonObject(planned.Args.Select(a => KeyValuePair.Create(a.Key, a.Value?.DeepClone()))) { [LookedUpArg] = true };
            run.Steps = [.. run.Steps.Take(run.Current), .. lookUp, new(planned.Tool, again), .. run.Steps.Skip(run.Current + 1)];
            if (run.AddedFrom is var from && from < int.MaxValue && from > run.Current) run.AddedFrom = from + lookUp.Count;
            planned = run.Steps[run.Current];
        }
        var guessed = false;
        var part = planned.Text(WordsArg);
        var isPart = planned.Args[PartStepsArg] is JsonValue length && length.TryGetValue<int>(out _);
        if (part is not null && (isPart || planned.Tool == SlmPlanner.AskPart || planned.Tool == SlmPlanner.AsSaid && Bound(planned, screen, out _) is null))
        {
            // 29 Dec 2026: the next order of several, on the screen that the ones before it have left: "reply", in the email that is open now.
            var count = isPart ? planned.Args[PartStepsArg]!.GetValue<int>() : 1;
            var now = ReadPart?.Invoke(part, screen);
            if (now is { Already: true })
            {
                Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count} was not needed: {now.Nothing}");
                run.Steps = [.. run.Steps.Take(run.Current), .. run.Steps.Skip(run.Current + count)];
                return run.Current < run.Steps.Count ? await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false)
                    : PlanNext.Nothing with { Say = new SayMessage(SayKeys.PlanDone, new JsonObject { ["steps"] = run.Steps.Count }) };
            }
            if (now is { Steps.Count: > 0 } && (isPart || now.Steps[0].Tool != SlmPlanner.AsSaid || Bound(now.Steps[0], screen, out _) is not null))
            {
                // The text of "type hello and press enter" got no full stop, and gets none now.
                if (!(planned.Tool == SlmPlanner.TypeText && now.Steps is [{ Tool: SlmPlanner.TypeText } text] && text.Text("text") == planned.Text("text") + "."))
                    run.Steps = [.. run.Steps.Take(run.Current), .. now.Steps, .. run.Steps.Skip(run.Current + count)];
                planned = run.Steps[run.Current];
                guessed = !now.Sure;
            }
            else if (!isPart && now is { Nothing: { } none })
            {
                var ended = $"Stopped at step {run.Current + 1} of {run.Steps.Count}: {part}: {none}.";
                Log?.Invoke($"slm plan #{run.Id}: {ended}");
                return new PlanNext([], ended) { Say = Stopped(run.Current + 1, run.Steps.Count, part, none) };
            }
            else if (!isPart && !run.Final) return await PlanPartAsync(run, part, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
        }
        // Phase 3: ui_find searches the window now and the rest is planned again with what it found.
        if (planned.Tool == SlmPlanner.UiFind)
        {
            var query = planned.Text("query")!;
            run.Cause = "ui_find";
            return await RepairAsync(run, $"ui_find(\"{query}\") ran; plan the rest with what it found", screen, state, clock, nextIntentId, ct,
                replan: true, found: await FoundAsync(query, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }
        BoundStep? bound;
        string? problem;
        if (IsChatStep(planned))
        {
            // Chat: written text is waited for here; when it does not come, the plan stops (asking the planner again would not write it).
            (bound, problem) = await BindChatAsync(planned, screen, Heard(run.Grammar), run.Grammar.UtteranceId, ct).ConfigureAwait(false);
            if (bound is null)
            {
                var stopped = $"Stopped at step {run.Current + 1} of {run.Steps.Count}: {SlmPlanner.Describe(planned)}: {problem}.";
                Log?.Invoke($"slm plan #{run.Id}: {stopped}");
                return StopAt(run, stopped, run.Current + 1, SlmPlanner.Describe(planned), problem!, "text_not_written");
            }
        }
        else
        {
            if (planned.Tool == SlmPlanner.TypeText && screen.FocusedField is null && Submits(run, run.Current - 1) && SlmPlanner.SearchBox(screen) is not null)
            {
                // 17 Dec 2026 (live run 13:12; the model, again: "open a new tab, go to Flipkart, search for running shoes" ->
                // the address, Enter, then type_text "running shoes"): on a page just loaded nothing has the keyboard, so the
                // words went nowhere and the plan said done. Typed onto a page with a search box and no field in focus, they
                // are a search there (an Enter planned after them is the search's own). A page that puts the caret in a field
                // itself gets them typed as planned.
                var after = run.Steps.Skip(run.Current + 1).ToList();
                if (after is [{ Tool: SlmPlanner.PressKeys } enter, ..] && SlmPlanner.Keys(enter.Text("keys")) is ["enter"]) after.RemoveAt(0);
                run.Steps = [.. run.Steps.Take(run.Current), new PlannedStep(SlmPlanner.SearchPage, new JsonObject { ["query"] = planned.Text("text")!.Trim() }), .. after];
                Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1}: typing on a page just loaded, with no field in focus: searched with its search box");
                planned = run.Steps[run.Current];
            }
            (var notHere, screen) = await ReadyAsync(run, screen, ct).ConfigureAwait(false);
            if (notHere is not null) return notHere;
            planned = run.Steps[run.Current];
            bound = Bound(planned, screen, out problem);
            if (bound is null && BehindArrow(planned, screen) is { } arrow)
            {
                // 30 Dec 2026: in a narrow Notepad "Replace all" is in the list behind the arrow of "Replace".
                Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1}: {SlmPlanner.Describe(planned)}: first the arrow of \"{arrow.Name}\"");
                run.Steps = [.. run.Steps.Take(run.Current), new PlannedStep(SlmPlanner.UiExpand, new JsonObject { ["target"] = arrow.Name }), .. run.Steps.Skip(run.Current)];
                planned = run.Steps[run.Current];
                bound = Bound(planned, screen, out problem);
            }
            if (bound is null && planned.Args[IfThereArg] is null)
            {
                // 17 Dec 2026 (live run): Enter on youtube.com, then "click Search" read 0.35 s later, before the page had
                // drawn: the control the step needs is waited for, on the screen read again, before anything is repaired.
                (bound, screen) = await WaitOnScreenAsync(run, screen, s => Bound(planned, s, out _), ct).ConfigureAwait(false);
                if (bound is null) Bound(planned, screen, out problem);
            }
        }
        if (bound is null && planned.Args[IfThereArg] is JsonValue only && only.TryGetValue<bool>(out var ifThere) && ifThere)
        {
            Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count} was not needed: {problem}");
            run.Steps = [.. run.Steps.Take(run.Current), .. run.Steps.Skip(run.Current + 1)];
            return run.Current < run.Steps.Count ? await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false)
                : PlanNext.Nothing with { Say = new SayMessage(SayKeys.PlanDone, new JsonObject { ["steps"] = run.Steps.Count }) };
        }
        if (bound is null && !run.Replanned && run.Current > 0
            && ChangesWindow(run.Steps[run.Current - 1].Tool))
        {
            // Phase 3: a control named for a window that has changed since the plan: plan the rest again on the new one.
            run.Cause = "not_found_after_window_change";
            return await RepairAsync(run, $"{SlmPlanner.Describe(planned)}: {problem} (the window changed)", screen, state, clock, nextIntentId, ct, replan: true)
                .ConfigureAwait(false);
        }
        if (bound is null)
        {
            run.Cause = "not_found";
            return await RepairAsync(run, $"{SlmPlanner.Describe(planned)}: {problem}", screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
        }
        var id = nextIntentId();
        if (AskWhich(run, bound, screen, id, clock) is { } which) return new PlanNext([which]);
        var intent = StepIntent(run, bound, id, screen.SnapshotId, 0, _assist.Model, clock, screen);
        if (guessed) intent.Args[CommandEngine.AskFirstArg] = true; // "the second story": is it this one?
        Wrote(intent, screen);
        run.Out = id;
        run.TitleAtSend = screen.FocusedApp.WindowTitle;
        lock (_runs) _runs[id] = run;
        Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count}: {SlmPlanner.Describe(planned)} in {screen.FocusedApp.Name}");
        return new PlanNext([intent]);
    }

    /// <summary>The button with an arrow whose list may have what is to be clicked: "Paste" for "Paste special". Null: there is none.</summary>
    private static ControlInfo? BehindArrow(PlannedStep step, ScreenSnapshot screen)
    {
        if (step.Tool != SlmPlanner.Click || step.Text("name") is not { } name || TextNorm.Parts(TextNorm.Simplify(name)) is not { Count: > 1 and <= 4 } wanted) return null;
        return screen.Controls.Where(c => c.Enabled && c.ControlType == "SplitButton" && c.Patterns.Contains(ControlPattern.ExpandCollapse)
            && TextNorm.Parts(TextNorm.Simplify(c.Name)) is { Count: > 0 } has && has.Count < wanted.Count && has.SequenceEqual(wanted.Take(has.Count))).ToList() is [var only] ? only : null;
    }

    /// <summary>The whole plan is waited for: another plan's steps come after it.</summary>
    private readonly AsyncLocal<bool> _wholePlan = new();

    /// <summary>
    /// 29 Dec 2026: "open Chrome, go to YouTube and ...", with an order in it that could not be read from its words: the model is asked
    /// for that one alone, as if only it had been said, on the screen that the orders before it have left. It got the whole sentence
    /// and the first screen before, and did half of it. What was to come after goes on after its steps.
    /// </summary>
    private async Task<PlanNext> PlanPartAsync(PlanRun run, string part, ScreenSnapshot screen, PipelineState state, IClock clock, Func<int> nextIntentId, CancellationToken ct)
    {
        var after = run.Steps.Skip(run.Current + 1).ToList();
        IReadOnlyList<Intent>? planned = null;
        if (UsesPlanner && _assist.IsAvailable)
        {
            Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count}: \"{part}\" is asked of the model by itself");
            var grammar = run.Grammar with { IntentId = nextIntentId(), SnapshotId = screen.SnapshotId, Kind = IntentKind.None, Action = IntentAction.None, Target = null, Args = new JsonObject { ["heard"] = part } };
            _wholePlan.Value = true;
            state.Underway.Value = run.Grammar.UtteranceId;
            try
            {
                planned = await PlanAsync(grammar, run.Confidence, screen, state, clock, ct).ConfigureAwait(false);
            }
            finally
            {
                _wholePlan.Value = false;
                state.Underway.Value = null;
            }
        }
        if (planned is [{ Kind: IntentKind.Command } intent])
        {
            lock (_runs)
            {
                if (_runs.TryGetValue(intent.IntentId, out var now) && after.Count > 0)
                {
                    now.AddedFrom = Math.Min(now.AddedFrom, now.Steps.Count);
                    now.Steps = [.. now.Steps, .. after];
                    now.CacheKey = null; // the steps are no longer those of these words
                }
            }
            return new PlanNext([intent]);
        }
        // It was a question, and is answered: that was its part.
        if (planned is [{ Args: var args }] && args["reason"]?.GetValue<string>() is ReasonAnswers or ReasonSays && after.Count == 0) return PlanNext.Nothing;
        const string why = "I do not know how to do that here";
        var stopped = $"Stopped at step {run.Current + 1} of {run.Steps.Count}: {part}: {why}.";
        Log?.Invoke($"slm plan #{run.Id}: {stopped}");
        return new PlanNext([], stopped) { Say = Stopped(run.Current + 1, run.Steps.Count, part, why) };
    }

    /// <summary>
    /// One repair per plan: the model is shown the screen as it is now, what has run, and what
    /// went wrong, and plans what is left. No second repair: the plan stops and says where.
    /// </summary>
    /// <param name="replan">Phase 3: a re-plan (after ui_find, or a window change), which has its own one-per-plan allowance.</param>
    /// <param name="found">Phase 3: what ui_find found, shown to the model.</param>
    private async Task<PlanNext> RepairAsync(PlanRun run, string what, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct, bool replan, string? found = null)
    {
        var at = Math.Min(run.Current + 1, run.Steps.Count); // all steps ran: the last one
        var stopped = $"Stopped at step {at} of {run.Steps.Count}: {what}.";
        ForgetCached(run);
        if (run.Final || (replan ? run.Replanned : run.Repaired) || !UsesPlanner || !_assist.IsAvailable || (run.Steps.Count > 0 && IsChatStep(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)])))
        {
            Log?.Invoke($"slm plan #{run.Id}: {stopped}");
            var code = !UsesPlanner || !_assist.IsAvailable ? "model_unavailable" : replan ? "second_replan" : "second_repair";
            return StopAt(run, stopped, at, SlmPlanner.Describe(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)]), what, $"{code}:{run.Cause}");
        }
        if (replan) run.Replanned = true;
        else run.Repaired = true;
        return await AskAgainAsync(run, what, stopped, found, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
    }

    private Task<PlanNext> RepairAsync(PlanRun run, string what, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct) => RepairAsync(run, what, screen, state, clock, nextIntentId, ct, replan: false);

    /// <summary>
    /// slm.related_clicks: the on/off the words say and the control they name, on every path that reads steps
    /// (19 Dec 2026, desktop bench: "Schedule night light" came from the repair, which had neither rule; and a
    /// repaired "Click View" without the plan's state was not seen as done already, so View was clicked again).
    /// </summary>
    private IReadOnlyList<PlannedStep> Worded(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot screen) =>
        NewTab.Fix(Websites(WithoutCutText(_config.RelatedClicks ? SlmPlanner.WithoutUnsaidQualifiers(SlmPlanner.WithStateFromWords(steps, heard), heard) : steps), screen), heard, screen, _installed);

    /// <summary>
    /// 28 Dec 2026: "open a new tab in Notepad and write the", and then a pause to think: the "the" was typed. The steps
    /// before it run, and the text comes with what is said next.
    /// </summary>
    private static IReadOnlyList<PlannedStep> WithoutCutText(IReadOnlyList<PlannedStep> steps)
    {
        if (steps.Count < 2 || steps[^1] is not { Tool: SlmPlanner.TypeText } last || !UnfinishedWords.All(last.Text("text") ?? "")) return steps;
        SlmRepairs.Hit("text left out: the sentence stopped before it");
        return [.. steps.Take(steps.Count - 1)];
    }

    /// <summary>The model asked again for what is left, on the screen now; its first step bound and sent.</summary>
    private async Task<PlanNext> AskAgainAsync(PlanRun run, string what, string stopped, string? found, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct)
    {
        var heard = PlanWords(run.Grammar);
        // Vision on demand: a repair sees the window when the plan did (or with slm.vision.mode always).
        var image = run.Saw || VisionMode == VisionMode.Always ? await LookAsync(screen, run.Grammar.UtteranceId, ct).ConfigureAwait(false) : null;
        var user = Short(image) ? _short.User(heard, screen, state, V2.ShortPlanner.Left(run.Done, what))
            : WithMarks(_planner.User(heard, screen, state), screen, image)
            + $"PLANNED: {SlmPlanner.ReadBack(run.Steps)}\n"
            + $"DONE: {(run.Done.Count == 0 ? "nothing yet" : string.Join(", ", run.Done))}\n"
            + $"FAILED: {what}\n"
            + (found ?? "")
            + "Call functions only for what is left of the request, on the screen as it is now. If it cannot be done, answer: none\n"
            + "Do not call again what DONE lists: it has run.\n";
        var watch = Stopwatch.StartNew();
        // 17 Dec 2026 (live run 15:11-15:14: "open Instagram" three times; the model, 4 of 4 for "can you open Instagram?"):
        // after an app that is not installed, the repair asked the person instead of planning. Without ask_user among its
        // tools it went to the website, 12 of 12 with the browser in front.
        var reply = await AskPlannerAsync(user, heard, watch, ct, image: image, screen: screen, goal: run.Goal,
            withoutAsking: run.Cause == $"failed:{ActionErrors.AppNotFound}").ConfigureAwait(false);
        var calls = reply.Reply is null ? [] : SlmTools.Calls(reply.Reply);
        // A second ui_find is not followed: one re-plan per plan.
        var steps = calls.Count == 0 ? null : _planner.Read(calls, out _) is { } read ? Worded(KeptFor(run, read, heard, screen), heard, screen).Where(s => s.Tool != SlmPlanner.UiFind).ToList() : null;
        if (steps is not null) steps = Seen(await AimStepsAsync(steps, screen, image, heard, run.Grammar.UtteranceId, ct).ConfigureAwait(false), screen, image, out _);
        // A page of the settings is no stand-in for an app that isn't installed (29 Dec 2026: "open YouTube and search for ..." ended on the printers).
        if (steps is not null && run.Cause == $"failed:{ActionErrors.AppNotFound}" && !Text.TextNorm.Parts(heard).Contains("settings")) steps = [.. steps.Where(s => s.Tool != SlmPlanner.Open || _planner.Settings?.Find(s.Text("target") ?? "") is null)];
        // Phase 3: a re-plan that starts over ("open display settings" again, desktop run 10 Dec) loses the steps already done.
        if (steps is not null)
            steps = [.. steps.SkipWhile(s => run.Steps.Take(run.Current).Any(d => d.Tool == s.Tool && JsonNode.DeepEquals(d.Args, s.Args)))];
        // 17 Dec 2026 (live run): the step that failed, planned again as it was (open_app "Flipkart" twice, a second yes asked).
        // An app that is not installed is not there a moment later either, so the plan stops here instead. (A click that
        // changed nothing may work the second time: the page was still loading.)
        if (steps is { Count: > 0 } && run.Current < run.Steps.Count && run.Cause == $"failed:{ActionErrors.AppNotFound}"
            && steps[0].Tool == run.Steps[run.Current].Tool && JsonNode.DeepEquals(steps[0].Args, run.Steps[run.Current].Args))
        {
            Log?.Invoke($"slm plan #{run.Id}: the repair planned the failed step again; {stopped}");
            return StopAt(run, stopped, run.Current + 1, SlmPlanner.Describe(run.Steps[run.Current]), what, $"repair_repeats:{run.Cause}");
        }
        if ((steps is null || steps.Count == 0 || steps.Any(s => s.Tool == SlmPlanner.AskUser))
            && _planner.MenuItemLeft([.. run.Steps.Take(run.Current)], heard, screen) is { } item)
        {
            Log?.Invoke($"slm plan #{run.Id}: repair found nothing; the open menu has what the words name: {SlmPlanner.Describe(item)}");
            steps = [item];
        }
        if (steps is null || steps.Count == 0 || steps.Any(s => s.Tool == SlmPlanner.AskUser))
        {
            Log?.Invoke($"slm plan #{run.Id}: repair found nothing in {watch.ElapsedMilliseconds} ms (answer: {(calls.Count == 0 ? "no call" : string.Join(", ", calls.Select(c => c.Name)))}{(steps is null && calls.Count > 0 ? ", unusable" : "")}); {stopped}");
            return StopAt(run, stopped, Math.Min(run.Current + 1, run.Steps.Count), SlmPlanner.Describe(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)]), what,
                $"repair_found_nothing:{run.Cause}");
        }
        var aimed = _planner.AimAtApps(steps, screen).ToList();
        run.Steps = [.. run.Steps.Take(run.Current), .. aimed.Take(_planner.PlanLimit)];
        run.AddedFrom = Math.Min(run.AddedFrom, run.Current);
        Log?.Invoke($"slm plan #{run.Id}: repaired in {watch.ElapsedMilliseconds} ms after \"{what}\": {SlmPlanner.ReadBack(aimed)}");
        (var notHere, screen) = await ReadyAsync(run, screen, ct).ConfigureAwait(false);
        if (notHere is not null) return notHere;
        var planned = run.Steps[run.Current];
        (var bound, screen) = await WaitOnScreenAsync(run, screen, s => _planner.Bind(planned, s, out _), ct).ConfigureAwait(false);
        if (bound is null)
        {
            _planner.Bind(planned, screen, out var problem);
            var end = $"Stopped at step {run.Current + 1}: {SlmPlanner.Describe(planned)}: {problem}.";
            Log?.Invoke($"slm plan #{run.Id}: {end}");
            return StopAt(run, end, run.Current + 1, SlmPlanner.Describe(planned), problem ?? "", $"repair_step_not_found:{run.Cause}");
        }
        var id = nextIntentId();
        if (AskWhich(run, bound, screen, id, clock) is { } which) return new PlanNext([which]);
        var intent = StepIntent(run, bound, id, screen.SnapshotId, watch.ElapsedMilliseconds, reply.Reply?.Model ?? _assist.Model, clock, screen);
        intent.Args["slm_repair"] = true;
        run.Out = id;
        run.TitleAtSend = screen.FocusedApp.WindowTitle;
        lock (_runs) _runs[id] = run;
        return new PlanNext([intent]);
    }

    /// <summary>
    /// Phase 2 of "Reliable planning with Qwen3.5-4B" (slm.goal_agent, 18 Dec 2026; goal bench: most
    /// misses stopped after opening the app, "work out 250 divided by 5 on the calculator" opened
    /// Calculator and said done): after the plan has run, the model is shown the screen as it is now
    /// and what has run, and either answers none (the goal is reached) or calls the next steps, which
    /// run like the rest of the plan. Null when the goal is reached or nothing more can be done.
    /// </summary>
    private async Task<PlanNext?> GoalNextAsync(PlanRun run, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct, string? push = null, bool partLeft = false)
    {
        var heard = PlanWords(run.Grammar);
        var image = run.Saw || VisionMode == VisionMode.Always ? await LookAsync(screen, run.Grammar.UtteranceId, ct).ConfigureAwait(false) : null;
        var user = Short(image) ? _short.User(heard, screen, state, V2.ShortPlanner.Next(run.Done, unchanged: push == NothingChanged))
            : WithMarks(_planner.User(heard, screen, state), screen, image)
            + $"GOAL: the person's words above (HEARD). DONE SO FAR, in order: {string.Join(", ", run.Done)}\n"
            + "The screen above is the screen NOW, after those steps.\n"
            + "Reached means the end is on the screen now: a folder or file with the name asked for, the words asked for in the text, "
            + "the text to remove gone, the number asked for shown. Opening an app or a menu, clicking New, or selecting text is not the end.\n"
            + (run.Current > 0 && SlmPlanner.HalfDone(run.Steps[run.Current - 1])
                ? "The last step only selected, moved the cursor or opened a menu: the step that does the work comes next.\n" : "")
            + "If the goal is reached, or nothing more can be done, answer: none\n"
            + "Otherwise call the functions for the NEXT steps toward the goal, on the screen as it is now. Do not call again what DONE lists.\n"
            + (push ?? "");
        var watch = Stopwatch.StartNew();
        var reply = await AskPlannerAsync(user, heard, watch, ct, image: image, screen: screen, goal: run.Goal).ConfigureAwait(false);
        var calls = reply.Reply is null ? [] : SlmTools.Calls(reply.Reply);
        var steps = calls.Count == 0 ? null : _planner.Read(calls, out _) is { } read
            ? Worded(KeptFor(run, read, heard, screen), heard, screen).Where(s => s.Tool is not (SlmPlanner.UiFind or SlmPlanner.AskUser or SlmPlanner.Say)).ToList() : null;
        if (steps is not null) steps = Seen(await AimStepsAsync(steps, screen, image, heard, run.Grammar.UtteranceId, ct).ConfigureAwait(false), screen, image, out _);
        var room = _planner.PlanLimit * 2 - run.Steps.Count;
        if (steps is not null && room <= 0)
        {
            Log?.Invoke($"slm plan #{run.Id}: goal check {run.GoalRounds}: more steps, but the plan is at its limit");
            return null;
        }
        var aimed = steps is null ? [] : _planner.AimAtApps(steps, screen).ToList();
        // A step that has already run is not run again (the model often starts over with open_app, or
        // maximizes the same window again; bench 18 Dec), compared after aiming, as the plan's steps are.
        var done = run.Steps.Take(run.Current).ToList();
        aimed = [.. aimed.Where(s => !done.Any(d => d.Tool == s.Tool && JsonNode.DeepEquals(d.Args, s.Args)) && !TypedAlready(s, done))];
        // 18 Dec 2026 (goal bench: after closing Calculator the agent closed the Claude window, then VS
        // Code): a goal check may close, minimize or press a window-closing key only in an app the
        // person named or the plan has opened or switched to.
        aimed = [.. aimed.Where(s => !LeavesUnnamedWindow(s, aimed, heard, done, screen))];
        // Nothing but a switch_app left over: nothing to do.
        // (For a part left over it is the way to the part's app; the next goal check goes on from there.)
        if (!partLeft && aimed.All(s => s.Tool == SlmPlanner.SwitchApp)) aimed = [];
        if (aimed.Count == 0 && _planner.MenuItemLeft(done, heard, screen) is { } item)
        {
            Log?.Invoke($"slm plan #{run.Id}: goal check {run.GoalRounds}: nothing next; the open menu has what the words name: {SlmPlanner.Describe(item)}");
            aimed = [item];
        }
        if (aimed.Count == 0 && !run.PushedOnce && run.Current > 0 && SlmPlanner.HalfDone(run.Steps[run.Current - 1]))
        {
            // 19 Dec 2026 (goal bench all-on5: "make a new folder called reports" said done after Click New,
            // "add thanks at the end" after Ctrl+End, though the prompt says neither is the end): asked once more.
            run.PushedOnce = true;
            Log?.Invoke($"slm plan #{run.Id}: goal check {run.GoalRounds}: done after a step that only gets ready ({SlmPlanner.Describe(run.Steps[run.Current - 1])}); asking once more");
            return await GoalNextAsync(run, screen, state, clock, nextIntentId, ct,
                $"NOT DONE: the last step ({SlmPlanner.Describe(run.Steps[run.Current - 1])}) only got ready. Call the step that does what the words ask now (type the name or the words, delete, press the key that finishes it).\n").ConfigureAwait(false);
        }
        if (aimed.Count == 0 && !run.PushedOnce && SlmPlanner.PartsLeft(heard, done, screen.FocusedApp.Name) is { Count: > 0 } left)
        {
            // 19 Dec 2026 (goal bench all-on6: "work out 19 times 3 and write the answer in my note" said done
            // with the note empty, 2 of 3): asked once more, naming the part left.
            run.PushedOnce = true;
            SlmRepairs.Hit("goal check: asked again for a part left");
            Log?.Invoke($"slm plan #{run.Id}: goal check {run.GoalRounds}: done with a part left ({string.Join("; ", left)}); asking once more");
            return await GoalNextAsync(run, screen, state, clock, nextIntentId, ct,
                SlmPlanner.MissingAfter(SlmPlanner.Parts(heard), left), partLeft: true).ConfigureAwait(false);
        }
        if (aimed.Count == 0)
        {
            Log?.Invoke($"slm plan #{run.Id}: goal check {run.GoalRounds}: reached, or nothing more ({watch.ElapsedMilliseconds} ms)");
            return null;
        }
        aimed = [.. aimed.Take(room)];
        run.AddedFrom = Math.Min(run.AddedFrom, run.Steps.Count);
        run.Steps = [.. run.Steps, .. aimed];
        Log?.Invoke($"slm plan #{run.Id}: goal check {run.GoalRounds} in {watch.ElapsedMilliseconds} ms: next {SlmPlanner.ReadBack(aimed)}");
        // A website or a search of the page as the next step is made ready here as in SendCurrentAsync.
        (var notHere, screen) = await ReadyAsync(run, screen, ct).ConfigureAwait(false);
        if (notHere is not null) return notHere;
        var planned = run.Steps[run.Current];
        if (_planner.Bind(planned, screen, out var problem) is not { } bound)
        {
            var end = $"Stopped at step {run.Current + 1}: {SlmPlanner.Describe(planned)}: {problem}.";
            Log?.Invoke($"slm plan #{run.Id}: {end}");
            return StopAt(run, end, run.Current + 1, SlmPlanner.Describe(planned), problem ?? "", "goal_step_not_found");
        }
        var id = nextIntentId();
        if (AskWhich(run, bound, screen, id, clock) is { } which) return new PlanNext([which]);
        var intent = StepIntent(run, bound, id, screen.SnapshotId, watch.ElapsedMilliseconds, reply.Reply?.Model ?? _assist.Model, clock, screen);
        intent.Args["slm_goal_round"] = run.GoalRounds;
        run.Out = id;
        run.TitleAtSend = screen.FocusedApp.WindowTitle;
        lock (_runs) _runs[id] = run;
        return new PlanNext([intent]);
    }

    /// <summary>What the model is told on a second look after a click that changed nothing (act.check_picture).</summary>
    private const string NothingChanged = "The last step ran, but nothing on the screen changed. If what was asked for is on the screen already, answer: none. "
        + "Otherwise do it another way.\n";

    /// <summary>The plan ended by closing or minimizing a window: the goal check would only find another window in front.</summary>
    private static bool EndsByLeaving(PlannedStep last) =>
        last.Tool == SlmPlanner.Window && last.Text("action")?.ToLowerInvariant() is "close" or "minimize"
        || last.Tool == SlmPlanner.PressKeys && WindowKeys.Contains(NormalKeys(last.Text("keys")));

    private static readonly HashSet<string> WindowKeys = new(StringComparer.Ordinal) { "alt+f4", "ctrl+w", "ctrl+f4", "win+d", "win+m", "win+down" };

    private static string NormalKeys(string? keys) => SlmPlanner.Keys(keys) is { } k ? string.Join('+', k) : "";

    /// <summary>type_text whose words mostly were typed by an earlier step already.</summary>
    private static bool TypedAlready(PlannedStep step, IReadOnlyList<PlannedStep> done)
    {
        if (step.Tool != SlmPlanner.TypeText) return false;
        var words = TextNorm.Simplify(step.Text("text") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return false;
        var typed = done.Where(d => d.Tool == SlmPlanner.TypeText)
            .SelectMany(d => TextNorm.Simplify(d.Text("text") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        return words.Count(typed.Contains) >= Math.Ceiling(words.Length * 0.6);
    }

    /// <summary>
    /// A goal check's close, minimize or window-closing key on an app the person did not name and the
    /// plan did not open or switch to (the app in front when the step's own app is not given).
    /// </summary>
    private bool LeavesUnnamedWindow(PlannedStep step, IReadOnlyList<PlannedStep> aimed, string heard, IReadOnlyList<PlannedStep> done, ScreenSnapshot screen)
    {
        var leaves = step.Tool == SlmPlanner.Window && step.Text("action")?.ToLowerInvariant() is "close" or "minimize"
            || step.Tool == SlmPlanner.PressKeys && WindowKeys.Contains(NormalKeys(step.Text("keys")));
        if (!leaves) return false;
        // The app it acts on: the switch_app just before it in this round, else the app in front.
        var at = aimed.ToList().IndexOf(step);
        var app = aimed.Take(at < 0 ? 0 : at).LastOrDefault(s => s.Tool == SlmPlanner.SwitchApp)?.Text("app") ?? screen.FocusedApp.Name;
        if (string.IsNullOrWhiteSpace(app)) return true;
        var said = TextNorm.Simplify(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var named = TextNorm.Simplify(app).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.Length > 2 && said.Contains(w));
        var touched = done.Any(d => d.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && d.Text("app") is { } a && LooseSameApp(a, app));
        if (named || touched) return false;
        SlmRepairs.Hit("goal check: left out a step on a window nobody named");
        Log?.Invoke($"slm goal check: left out {SlmPlanner.Describe(step)} on \"{app}\": not named, not opened by the plan");
        return true;
    }

    private static bool LooseSameApp(string a, string b)
    {
        var x = TextNorm.Simplify(a);
        var y = TextNorm.Simplify(b);
        return x.Length > 0 && y.Length > 0 && (x == y || x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal));
    }

    /// <summary>A plan step as an intent: always with the plan's args, so a later step runs under the plan's one yes.</summary>
    private Intent StepIntent(PlanRun run, BoundStep bound, int intentId, int snapshotId, long latency, string model, IClock clock, ScreenSnapshot? screen = null)
    {
        run.Together = 1;
        if (screen is not null)
        {
            run.On = screen.FocusedApp;
            run.Title = screen.FocusedApp.WindowTitle;
            if (WebSearchFrom(run, bound, screen) is { } search) (bound, run.Together) = search;
            bound = IntoField(run, bound, screen);
        }
        var args = (JsonObject)bound.Args.DeepClone();
        run.Sets = bound.Action == IntentAction.Toggle && args["state"] is JsonValue sets && sets.TryGetValue<string>(out var onOff) ? onOff : null;
        args["heard"] = Heard(run.Grammar);
        args["source"] = "slm";
        args["slm_mode"] = "planner";
        args["slm_latency_ms"] = latency;
        args["model"] = model;
        args["slm_step"] = run.Steps[run.Current].Tool;
        args[PlanIdArg] = run.Id;
        args[PlanStepArg] = run.Current + 1;
        args[PlanStepsArg] = run.Steps.Count;
        if (run.Together > 1) args[TogetherArg] = run.Together;
        if (run.AsSaid) args[AsSaidArg] = true;
        // Phase 4: a later step may be the first that asks; its question reads back what is left.
        if (run.Current > 0) args[ReadBackArg] = DeleteRules.ReadBack(run.Steps, run.Current, run.Picked, screen);
        run.Picked = bound.Target?.Name;
        // 22 Dec 2026: a yes was to the plan as it was read out; Block 9 asks again before a risky step added since.
        if (run.Current >= run.AddedFrom) args[AddedArg] = true;
        // 28 Dec 2026: words heard this unsurely get a plan, but no step of it runs before the person has said yes to it,
        // unless all it does is scroll, move the cursor or change the sound or light, and the words were clear on the whole.
        var confidence = run.Confidence;
        if (!Score.AtLeast(confidence, _config.MinConfidence))
        {
            if ((run.AsSaid || DoesNoHarm(run, bound.Action)) && _means.TryGetValue(run.Grammar.UtteranceId, out var mean) && Score.AtLeast(mean, _config.MinConfidence)) confidence = mean;
            else args[CommandEngine.AskFirstArg] = true;
        }
        if (run.Current == 0 && !run.AsSaid && (GuessesKeys(run.Steps, Heard(run.Grammar)) || !run.Goal && run.Steps.Count == 1 && SlmPlanner.GuessesWindow(run.Steps[0], Heard(run.Grammar)))) args[CommandEngine.AskFirstArg] = true;
        // The first step may run before the rest of the plan is written, so the typing asks too, unless there was a yes to all of it.
        if (!run.AsSaid && (run.Current == 0 || run.Steps[run.Current] is { Tool: SlmPlanner.TypeText } || KeysOnce(run.Steps[run.Current]) == "enter") && SendsUnasked(run.Steps, Heard(run.Grammar), screen)) args[CommandEngine.AskFirstArg] = true;
        // Phase 4: Block 5 was unsure the words were a command: the first step asks "Do that, or type it?".
        if (run.Current == 0 && run.Grammar.Args[UnderstandPipeline.TypeOrDoArg] is JsonValue unsure && unsure.TryGetValue<bool>(out var u) && u) args[UnderstandPipeline.TypeOrDoArg] = true;
        return run.Grammar with
        {
            IntentId = intentId,
            SnapshotId = snapshotId,
            TMs = clock.NowMs,
            Kind = IntentKind.Command,
            Action = bound.Action,
            Target = bound.Target,
            Args = args,
            Confidence = Score.Round(confidence),
        };
    }

    /// <summary>Nothing in the plan opens, closes, moves, presses or types anything: a wrong one is put right with a word.</summary>
    private static bool DoesNoHarm(PlanRun run, IntentAction now) =>
        now is IntentAction.Scroll or IntentAction.ScrollTo or IntentAction.Focus or IntentAction.SystemGet or IntentAction.SystemSet
        && run.Steps.All(s => ReferenceEquals(s, run.Steps[run.Current]) || s.Tool is SlmPlanner.Scroll or SlmPlanner.UiScrollTo or SlmPlanner.FocusField or SlmPlanner.SystemGet or SlmPlanner.SystemSet);

    private static readonly System.Text.RegularExpressions.Regex SaysToWrite = new("\\b(?:send|sends|sending|message|msg|text|tell|say|saying|says|type|write|reply|respond|answer|ask|post|comment|wish|ping|share|forward|enter|know|invite|thank|greet|inform|remind)\\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// 29 Dec 2026: a search in a chat came out as text in the field "Type a message" and Enter. What is sent cannot be taken back, so a
    /// plan that does that is asked about first when the words say nothing of writing to anybody.
    /// </summary>
    private static bool SendsUnasked(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot? screen)
    {
        if (SaysToWrite.IsMatch(heard)) return false;
        var (field, typed) = (screen?.FocusedField?.Name ?? screen?.Controls.FirstOrDefault(c => SlmPlanner.TakesText(c) && PlainWords.IsMessageField(c.Name))?.Name ?? "", false);
        foreach (var step in steps)
        {
            if (step.Tool is SlmPlanner.FocusField or SlmPlanner.Click) (field, typed) = (step.Text("name") ?? "", false);
            else if (step.Tool == SlmPlanner.TypeText) typed = true;
            else if (step.Tool == SlmPlanner.PressKeys && step.Text("keys") == "enter")
            {
                if (typed && PlainWords.IsMessageField(field)) return true;
            }
            else (field, typed) = ("", false); // another window, or a box that keys open
        }
        return false;
    }

    /// <summary>
    /// 28 Dec 2026: "some issues", heard right, pressed Ctrl+Shift+Esc. A plan of keys alone, from words that are no order and
    /// name nothing that keys are for, is the model's guess: asked about first.
    /// </summary>
    private bool GuessesKeys(IReadOnlyList<PlannedStep> steps, string heard) =>
        steps.All(s => s.Tool == SlmPlanner.PressKeys) && !V2.ShortPlanner.IsOrder(heard, _goalVerbs)
        && !TextNorm.Parts(TextNorm.Simplify(heard)).Any(V2.ShortPlanner.StepWords.Contains);

    /// <summary>Phase 3: ui_find's search (the host's UI Automation tree search); null: ui_find finds nothing.</summary>
    public IControlSearch? Search { get; set; }

    /// <summary>Phase 3: how long ui_find may search.</summary>
    public TimeSpan FindBudget { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// 29 Dec 2026: how long to go on looking for what a plan's next step names, when the step that ran has opened a window or a page
    /// and it does not show that yet. Outlook and WhatsApp draw their lists seconds after their window, which stands still until then,
    /// and the plan was given up. Zero: there is nothing to wait for.
    /// </summary>
    /// <param name="screen">The screen as it is now.</param>
    public TimeSpan StillToCome(ActionResult result, ScreenSnapshot screen)
    {
        if (result.Status is not (ActionStatus.Done or ActionStatus.Already)) return TimeSpan.Zero;
        PlannedStep opened, next;
        bool known;
        string? title;
        lock (_runs)
        {
            if (!_runs.TryGetValue(result.IntentId, out var run) || run.GoingBack is not null || run.Rest is not null) return TimeSpan.Zero;
            var ran = run.Current + Math.Max(1, Math.Min(run.Together, run.Steps.Count - run.Current)) - 1;
            if (ran + 1 >= run.Steps.Count) return TimeSpan.Zero;
            (opened, next, known, title) = (run.Steps[ran], run.Steps[ran + 1], run.Final || run.AsSaid, run.Title);
        }
        // 29 Dec 2026: "search for cooking videos and play the second one", on YouTube: the page from before is there for a while, with a
        // second video of its own. It has gone when the title has; a page that has the same one is not waited for long.
        if (known && NewTab.InBrowser(screen) && title == screen.FocusedApp.WindowTitle && !AreKeysOfTheBrowser(next)
            && (opened.Tool == SlmPlanner.PressKeys && opened.Text("keys") == "enter" || result.Target?.ControlType == "Hyperlink")) return SamePageWait;
        var inList = next.Args[SlmPlanner.RowArg] is not null;
        var opens = opened.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp or SlmPlanner.Open || NewTab.InBrowser(screen) && opened.Tool == SlmPlanner.PressKeys && opened.Text("keys") == "enter"
            || inList && opened.Tool == SlmPlanner.TypeText; // into the search box above the list
        // A menu, a dialog or another page may come of a click.
        var clicked = opened.Tool is SlmPlanner.Click or SlmPlanner.ClickMark or SlmPlanner.UiInvoke or SlmPlanner.UiSelect or SlmPlanner.UiExpand or SlmPlanner.AsSaid;
        if (opens && next.Tool == SlmPlanner.AskPart && screen.Controls.Count < 3) return ShortWait; // the model is to see what is there
        if (!opens && !clicked || !(NamesAControl(next) || next.Tool is SlmPlanner.FocusField or SlmPlanner.AsSaid) || next.Args[IfThereArg] is not null || Bound(next, screen, out _) is not null
            || next.Text(WordsArg) is { } part && ReadPart?.Invoke(part, screen) is { } ready && (ready.Already || ready.Nothing is null)) return TimeSpan.Zero;
        if (!opens) return known ? ClickWait : ShortWait;
        // What the model named may not be there at all; it plans the rest again on what is. A list that is drawn shows no more by itself.
        return known && !(inList && (opened.Tool == SlmPlanner.TypeText || SlmPlanner.Rows(screen).Any())) ? LongestWait : ShortWait;
    }

    /// <summary>"Open a new tab" need not wait for the page before it.</summary>
    private static bool AreKeysOfTheBrowser(PlannedStep step) => step.Tool == SlmPlanner.PressKeys && step.Text("keys") is "ctrl+t" or "ctrl+n" or "ctrl+w" or "ctrl+l" or "ctrl+tab" or "ctrl+shift+tab" || ChangesWindow(step.Tool) || step.Tool is SlmPlanner.SystemSet;

    private static readonly TimeSpan SamePageWait = TimeSpan.FromSeconds(3), LongestWait = TimeSpan.FromSeconds(10), ClickWait = TimeSpan.FromSeconds(4), ShortWait = TimeSpan.FromSeconds(1.5);

    /// <summary>Steps after which the window in front may be another one.</summary>
    private static bool ChangesWindow(string tool) => tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp or SlmPlanner.Window or SlmPlanner.Open;

    /// <summary>Vision on demand: a step that names a control on screen (click, ui_*): when it does not bind, the image may show it.</summary>
    private static bool NamesAControl(PlannedStep step) => step.Tool == SlmPlanner.Click || SlmPlanner.ContextToolNames.Contains(step.Tool);

    /// <summary>What ui_find found, as lines for the model.</summary>
    private async Task<string> FoundAsync(string query, CancellationToken ct)
    {
        IReadOnlyList<ControlInfo> hits = [];
        if (Search is not null)
        {
            try
            {
                hits = await Search.FindAsync(query, 5, FindBudget, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException or InvalidOperationException)
            {
                hits = [];
            }
        }
        Log?.Invoke($"slm plan: ui_find(\"{query}\") found {hits.Count}");
        return hits.Count == 0
            ? $"FOUND for \"{query}\": nothing\n"
            : $"FOUND for \"{query}\" (use these names):\n" + string.Concat(hits.Select(h => Context.ScreenTree.Line(h) + (h.Landmark is { } l ? $" [{l}]" : "") + "\n"));
    }

    /// <param name="TimedOut">17 Dec 2026: Failed because no answer came in time (else an error), for the log's slm_rejected_kind.</param>
    /// <summary>The short planner answers (slm.planner: v2): every request without a picture.</summary>
    private bool Short(SlmImage? image) => _config.Planner == PlannerVersion.V2 && image is null;

    /// <summary>The short planner's request for these words on this screen (the bench asks with the same one).</summary>
    public SlmToolRequest ShortRequest(string heard, ScreenSnapshot screen, PipelineState state, string? after = null) =>
        ShortRequest(heard, _short.User(heard, screen, state, after), screen);

    private SlmToolRequest ShortRequest(string heard, string user, ScreenSnapshot? screen) =>
        new(_short.SystemPrompt, user, [], V2.ShortPlanner.MaxTokens(heard), heard)
        {
            Turns = _short.Turns(heard, screen), ReadLines = answer => _short.Read(answer, heard, screen), Sample = true, Think = ThinkFor(heard), Beside = _thinkingHard.Value,
        };

    /// <summary>
    /// slm.think (21 Dec 2026): how long the short planner may think about these words: null, not at all; 0, as long as
    /// it needs; N, at most N tokens. With think_for: talk, only words that look like talk or a request to write.
    /// </summary>
    public int? ThinkFor(string heard) =>
        _thinkingHard.Value ? _chat.ThinkMoreTokens // "think more": as long as chat.think_more_tokens allows
        : _config.Think == ThinkMode.Off || !_config.ThinkForAll && !Chat.ChatPrompts.LooksLikeTalk(TextNorm.Parts(TextNorm.Simplify(heard)), _chat.AddressWords) ? null
        : _config.Think == ThinkMode.Full ? 0 : _config.ThinkTokens;

    private readonly record struct PlannerReply(SlmToolReply? Reply, bool Failed, bool TimedOut = false);

    /// <summary>One planner request. Failed: a timeout or error (slm_unavailable); a null reply alone: the server refused tools.</summary>
    private async Task<PlannerReply> AskPlannerAsync(string user, string heard, Stopwatch watch, CancellationToken ct,
        string? toolChoice = null, Action<SlmToolCall>? onCall = null, SlmImage? image = null, bool offerLook = false, ScreenSnapshot? screen = null, bool goal = false,
        bool withoutAsking = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var limit = _assist.IsWarm ? _config.ToolTimeoutMs : _config.ColdToolTimeoutMs; // the first answer compiles the model
            // 17 Dec 2026: the first call must come within first_call_timeout_ms (cold: the cold timeout);
            // only then do the step budgets below let the rest of the plan stream in.
            var firstCall = _assist.IsWarm ? _config.FirstCallTimeoutMs : Math.Max(_config.FirstCallTimeoutMs, _config.ColdToolTimeoutMs);
            // Streamed, with a budget per step instead of one for the whole plan.
            limit += _config.MaxPlanSteps * _config.StepBudgetMs;
            if (image is not null)
            {
                limit += _config.Vision.ExtraTimeoutMs; // reading the image takes longer
                firstCall += _config.Vision.ExtraTimeoutMs;
            }
            if (Short(image)) limit = firstCall; // not streamed: the whole plan in one go
            if (_thinkingHard.Value) limit = _chat.ThinkMoreTimeoutMs;
            else if (Short(image) && ThinkFor(heard) is not null) limit += _config.ThinkTimeoutMs;
            timeout.CancelAfter(limit);
            var tools = Short(image) ? [] : _planner.Subset(image is not null ? _planner.Tools(vision: true) : offerLook ? TextTools() : _planner.Tools(), screen);
            if (withoutAsking) tools = SlmPlanner.Without(tools, SlmPlanner.AskUser);
            // slm.stream_lines: a short plan asked with onCall is streamed, and its first line read as soon as it is whole.
            var request = Short(image) && goal ? GoalRequest(heard, user, screen)
                : Short(image) ? ShortRequest(heard, user, screen) with
                {
                    OnCall = onCall,
                    ReadFirstLine = onCall is not null && _config.StreamLines ? line => _short.FirstLine(line, heard, screen) : null,
                }
                : new SlmToolRequest(_planner.SystemFor(image is not null), user, tools, PlannerTokens, heard)
            {
                Stream = true,
                StepBudgetMs = _config.StepBudgetMs,
                FirstCallMs = firstCall,
                ToolChoice = toolChoice,
                OnCall = onCall,
                Image = image,
                Sample = true,
            };
            var asking = Stopwatch.StartNew();
            var reply = await _assist.CallToolsAsync(request, timeout.Token).WaitAsync(TimeSpan.FromMilliseconds(limit), ct).ConfigureAwait(false);
            // 16 Dec 2026 (SLM measure): about one answer in four from Qwen3-4B int4 is one token, the end of the answer,
            // in 50-100 ms; the same words asked again usually get a plan. Asked once more, in the time that is left.
            if (reply is { Calls.Count: 0, Error: null, Cut: false } && string.IsNullOrWhiteSpace(reply.Content) && limit - asking.ElapsedMilliseconds > 0)
            {
                Log?.Invoke($"slm plan: \"{heard}\" -> an empty answer in {asking.ElapsedMilliseconds} ms; asking once more");
                var again = await _assist.CallToolsAsync(request, timeout.Token).WaitAsync(TimeSpan.FromMilliseconds(limit - asking.ElapsedMilliseconds), ct).ConfigureAwait(false);
                if (again is not null)
                {
                    reply = again with { Retried = true, LatencyMs = asking.ElapsedMilliseconds };
                    SlmRepairs.Hit("planner asked again after an empty answer");
                }
            }
            Prompted?.Invoke(heard, user, reply?.PromptTokens);
            if (Short(image) && reply is not null) reply = reply with { Calls = await V2.WindowGuess.SettleAsync(_assist, reply.Calls, heard, screen, timeout.Token).ConfigureAwait(false) };
            return new(reply, false);
        }
        catch (Exception e)
        {
            var what = e is TimeoutException or OperationCanceledException or HttpRequestException
                ? $"no answer ({e.GetType().Name})"
                : $"runtime error {e.GetType().Name}: {e.Message}";
            Log?.Invoke($"slm plan: \"{heard}\" -> {what} after {watch.ElapsedMilliseconds} ms");
            return new(null, true, e is TimeoutException or OperationCanceledException);
        }
    }

    /// <summary>Phase 4: early start needs words heard as surely as Block 9 needs to run a plan's step (SafetyOptions.RunPlanStepsAt).</summary>
    public const double EarlyStartConfidence = 0.80;

    /// <summary>Phase 4: first steps that never ask and are easy to undo: they may start before the rest of the plan has decoded.</summary>
    private static readonly HashSet<string> EarlySafe = new(StringComparer.Ordinal)
    {
        SlmPlanner.OpenApp, SlmPlanner.SwitchApp, SlmPlanner.Open, SlmPlanner.SystemGet, SlmPlanner.SystemSet,
        SlmPlanner.FocusField, SlmPlanner.Scroll, SlmPlanner.UiScrollTo, SlmPlanner.UiExpand, SlmPlanner.UiSelect,
    };

    /// <summary>
    /// Phase 4 (streamed): the plan's first call has streamed in. When it
    /// is a safe step (<see cref="EarlySafe"/>; a window step only to minimise, maximise or restore)
    /// that binds on this screen, it is sent now, and the rest of the plan is read when the stream
    /// ends (<see cref="PlanRun.Rest"/>). Null: wait for the whole plan as before.
    /// </summary>
    private Intent? EarlyStart(Intent grammar, double heardConfidence, string heard, SlmToolCall call, Task<PlannerReply> asking,
        ScreenSnapshot screen, long latency, string model, IClock clock, SlmImage? image = null, PipelineState? state = null)
    {
        var read = _planner.Read([call], out _);
        if (read is not [var written]) return null;
        if (OpensUnsaid(read, heard)) return null; // slm.goal_lane: a clear goal may still outrank this plan
        // The step as the checks leave it, as the whole plan will have it (17 Dec 2026: open_app("New Tab") is Ctrl+T,
        // and was sent as written, for an app that does not exist).
        if (SlmPlanner.KeepSaid([written], heard, out _, _config.RelatedClicks, whole: false) is not [var step]) return null;
        var safe = EarlySafe.Contains(step.Tool)
            || (step.Tool == SlmPlanner.Window && step.Text("action")?.ToLowerInvariant() is "minimize" or "maximize" or "restore");
        if (!safe) return null;
        // 28 Dec 2026: only as the model wrote it. In "open a new tab and search for ..." it writes "open a new tab", which KeepSaid
        // makes Ctrl+T; started early it was an app of that name, which nobody has, and the plan ended there.
        if (Websites([step], screen) is not [var kept] || kept.Tool != step.Tool || !JsonNode.DeepEquals(kept.Args, step.Args)) return null;
        var aimed = _planner.AimAtApps([step], screen).ToList();
        if (aimed.Count != 1 || _planner.Bind(aimed[0], screen, out _) is not { } bound) return null;
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed)
        {
            Out = grammar.IntentId,
            TitleAtSend = screen.FocusedApp.WindowTitle,
            Saw = image is not null,
            CacheKey = _config.PlanCache ? PlanCache.Key(heard, screen) : null,
        };
        run.Rest = RestOfPlanAsync(run, asking, heard, screen, image, state);
        var intent = StepIntent(run, bound, grammar.IntentId, grammar.SnapshotId, latency, model, clock, screen);
        intent.Args[ReadBackArg] = SlmPlanner.ReadBack(aimed);
        intent.Args["slm_early_start"] = true;
        lock (_runs) _runs[intent.IntentId] = run;
        Log?.Invoke($"slm plan: \"{heard}\" -> step 1 started early in {latency} ms: {SlmPlanner.Describe(aimed[0])}");
        return intent;
    }

    /// <summary>Phase 4: when the stream ends, the whole plan replaces the early step (or it stays the only one if the rest is unusable).</summary>
    private async Task RestOfPlanAsync(PlanRun run, Task<PlannerReply> asking, string heard, ScreenSnapshot screen, SlmImage? image, PipelineState? state = null)
    {
        var reply = await asking.ConfigureAwait(false);
        var kept = await UsableAsync(reply, run, heard, screen, image).ConfigureAwait(false);
        // slm.stream_lines with slm.cover_all (21 Dec 2026): a short plan that started early and leaves parts of the
        // words out is asked for once more, as PlanWithAsync asks a plan that has not started; step 1 runs meanwhile.
        if (kept is not null && state is not null && _config.CoverAll && Short(image) && reply.Reply is { } answer
            && SlmPlanner.Parts(heard) is { Count: > 1 } parts && SlmPlanner.Asked(kept) < parts.Count)
        {
            Log?.Invoke($"slm plan #{run.Id}: {kept.Count} step{(kept.Count == 1 ? "" : "s")} for {parts.Count} parts; asking once more while step 1 runs");
            var again = await AskPlannerAsync(_short.User(heard, screen, state, V2.ShortPlanner.Missing(answer.Content, parts)), heard, Stopwatch.StartNew(),
                CancellationToken.None, screen: screen).ConfigureAwait(false);
            if (await UsableAsync(again, run, heard, screen, image).ConfigureAwait(false) is { } more && SlmPlanner.Asked(more) > SlmPlanner.Asked(kept)) kept = more;
        }
        if (kept is null || kept.Count == 0)
        {
            Log?.Invoke($"slm plan #{run.Id}: the rest of the plan was unusable; step 1 is the whole plan");
            if (kept is not null || (reply.Reply is { } whatCame && SlmTools.Calls(whatCame).Count > 1)) run.RestLost = RestUnusable;
            return;
        }
        // Chat (21 Dec 2026): replies are answered beside the plan and leave it; compose starts writing now.
        kept = StartChat(kept, heard, run.Grammar.UtteranceId, screen);
        var early = run.Steps[0];
        if (kept.Count == 0)
        {
            Log?.Invoke($"slm plan #{run.Id}: the rest decoded with nothing after step 1");
            return;
        }
        // Matched before AimAtApps, which may leave the whole plan's step 1 out (17 Dec 2026: "open Chrome and ..." with
        // Chrome in front; the plan then started with Ctrl+L, was taken for another plan, and only Chrome came up).
        if (kept[0].Tool != early.Tool)
        {
            // The whole plan starts with another action than the one already running. After a step that changed the
            // window, its later steps were meant for another one, so they are not run: said, not silent. After any
            // other safe step (a field focused, a scroll), the whole plan still stands where it is.
            if (!ChangesWindow(early.Tool) && RestAfterEarly(early, _planner.AimAtApps(kept, screen)) is { } whole)
            {
                run.Steps = [early, .. whole.Take(_planner.PlanLimit - 1)];
                Log?.Invoke($"slm plan #{run.Id}: the rest decoded: {SlmPlanner.ReadBack(run.Steps)}");
                return;
            }
            Log?.Invoke($"slm plan #{run.Id}: the rest starts with {SlmPlanner.Describe(kept[0])}, not the step already started; step 1 is the whole plan");
            run.RestLost = RestOtherStart;
            return;
        }
        // 14 Dec 2026 live run: "open calculator and maximize it" ran only step 1, because the whole
        // plan's step 1 was written a little differently (the app's name) and the rest was dropped
        // without a word. The step already running stands; the rest follows it.
        if (!JsonNode.DeepEquals(kept[0].Args, early.Args))
            Log?.Invoke($"slm plan #{run.Id}: step 1 in the whole plan reads {SlmPlanner.Describe(kept[0])}; the one started stands");
        // The steps that stand for step 1 (none when it was left out, its app in front already) are the one running.
        var aimed = _planner.AimAtApps(kept, screen, out var fromFirst);
        run.Steps = [early, .. aimed.Skip(fromFirst).Take(_planner.PlanLimit - 1)];
        Log?.Invoke(run.Steps.Count == 1 ? $"slm plan #{run.Id}: the rest decoded with nothing after step 1"
            : $"slm plan #{run.Id}: the rest decoded: {SlmPlanner.ReadBack(run.Steps)}");
    }

    /// <summary>A whole plan's steps as the early start keeps them: read, seen, and left with what was said; null when unusable.</summary>
    private async Task<IReadOnlyList<PlannedStep>?> UsableAsync(PlannerReply reply, PlanRun run, string heard, ScreenSnapshot screen, SlmImage? image)
    {
        var calls = reply.Reply is null ? [] : SlmTools.Calls(reply.Reply);
        var read = calls.Count == 0 ? null : _planner.Read(calls, out _);
        if (read is not null) read = Seen(await AimStepsAsync(read, screen, image, heard, run.Grammar.UtteranceId, CancellationToken.None).ConfigureAwait(false), screen, image, out _);
        if (read is null || read.Any(s => s.Tool is SlmPlanner.AskUser or SlmPlanner.UiFind)) return null;
        return Worded(SlmPlanner.KeepSaid(read, heard, out _, _config.RelatedClicks, screen: screen), heard, screen);
    }

    /// <summary>Below what a command needs to run, and above what is dropped: Block 9 asks.</summary>
    private const double AskFirst = 0.70;

    private readonly Lock _saidGate = new();
    private readonly List<(string Words, int Utterance, long AtMs)> _saidLately = [];

    /// <summary>The same words were planned within the last minute. Notes them for the next time.</summary>
    private bool SaidAgain(string heard, int utterance, long nowMs)
    {
        var words = Text.TextNorm.Simplify(heard);
        lock (_saidGate)
        {
            _saidLately.RemoveAll(s => nowMs - s.AtMs > 60_000 || s.AtMs > nowMs);
            var again = _saidLately.Any(s => s.Words == words && s.Utterance != utterance);
            _saidLately.RemoveAll(s => s.Words == words);
            _saidLately.Add((words, utterance, nowMs));
            return again;
        }
    }

    /// <summary>
    /// slm.stream_lines (21 Dec 2026): a step may start before the plan is whole only once the remark check has
    /// answered that the words ask for something. No check (an order, or the tool path): yes. No answer within
    /// <see cref="V2.RemarkCheck.WaitMs"/>: no, and the plan waits to be whole, where a late answer does not stop it.
    /// </summary>
    private static async Task<bool> SaidToDoAsync(Task<bool>? remark)
    {
        if (remark is null) return true;
        if (await Task.WhenAny(remark, Task.Delay(V2.RemarkCheck.WaitMs)).ConfigureAwait(false) != remark) return false;
        return !await remark.ConfigureAwait(false);
    }

    /// <summary>
    /// 17 Dec 2026: the steps of the whole plan that come after the step that started early. The plan
    /// used to be kept only when its first step was the early one exactly; otherwise everything after
    /// step 1 was dropped without a word ("open notepad and type hello" opened Notepad and stopped
    /// when the decoded plan's open_app differed in the app's spelling, or when the whole plan skipped
    /// a focus_field that the early step ran). Now: the steps after the early step where the plan has
    /// it; after its first step when that is the same tool; else the whole plan (the early step was
    /// one the whole plan did without). Null when nothing is left.
    /// </summary>
    public static IReadOnlyList<PlannedStep>? RestAfterEarly(PlannedStep early, IReadOnlyList<PlannedStep> plan)
    {
        if (plan.Count == 0) return null;
        var at = plan.ToList().FindIndex(s => s.Tool == early.Tool && JsonNode.DeepEquals(s.Args, early.Args));
        if (at < 0 && plan[0].Tool == early.Tool) at = 0;
        var rest = at >= 0 ? plan.Skip(at + 1).ToList() : plan.ToList();
        return rest.Count == 0 ? null : rest;
    }

    private static SayMessage Stopped(int step, int of, string what, string why) =>
        new(SayKeys.PlanStopped, new JsonObject { ["step"] = step, ["of"] = of, ["what"] = what, ["why"] = why });

    /// <summary>The plan ends at <paramref name="step"/>: the line for the person, plan.stopped, and <see cref="PlanStop"/> for the field log.</summary>
    private static PlanNext StopAt(PlanRun run, string notice, int step, string what, string why, string code) =>
        new([], notice)
        {
            Say = Stopped(step, run.Steps.Count, what, why),
            Stop = new PlanStop(run.Id, step, run.Steps.Count, run.Steps[Math.Clamp(step - 1, 0, run.Steps.Count - 1)].Tool, code),
        };

    /// <summary>17 Dec 2026: step <paramref name="index"/> submits typed text: Enter right after typing (an address, a search, a form).</summary>
    private static bool Submits(PlanRun run, int index) =>
        index > 0 && index < run.Steps.Count && run.Steps[index].Tool == SlmPlanner.PressKeys && SlmPlanner.Times(run.Steps[index]) is null or 1
        && SlmPlanner.Keys(run.Steps[index].Text("keys")) is ["enter"] && run.Steps[index - 1].Tool == SlmPlanner.TypeText;

    /// <summary>17 Dec 2026: how long a submit gets to start loading something (its window's title changes) before the plan goes on.</summary>
    private static readonly TimeSpan PageStart = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 17 Dec 2026 (live run: "flipkart" typed and Enter, then the search words typed 0.9 s later into a page still
    /// loading): after a step that changed the window's title (a page loaded, a link followed, a new tab, another app),
    /// the next step waits for that window to settle, whatever that step is: two reads in a row show the same title and
    /// controls (up to <see cref="PageWait"/> in all). After Enter on typed text, or an app opened or switched to
    /// (<paramref name="expectChange"/>), a title not changed yet gets up to <see cref="PageStart"/> to change first (an
    /// Enter that loads nothing, such as sending a chat message, does not wait longer). A step that left the title as it
    /// was goes on at once. Without a way to read the screen again: no wait.
    /// </summary>
    private static async Task<ScreenSnapshot> SettleAsync(PlanRun run, ScreenSnapshot screen, string titleBefore, bool expectChange, CancellationToken ct)
    {
        if (run.Recapture is not { } recapture) return screen;
        var watch = Stopwatch.StartNew();
        while (expectChange && screen.FocusedApp.WindowTitle == titleBefore && watch.Elapsed < PageStart)
        {
            await Task.Delay(PageLook, ct).ConfigureAwait(false);
            screen = await recapture(ct).ConfigureAwait(false);
        }
        if (screen.FocusedApp.WindowTitle == titleBefore) return screen;
        static string Shape(ScreenSnapshot s) => s.FocusedApp.WindowTitle + "\n" + string.Join("\n", s.Controls.Select(c => $"{c.ControlType}:{c.Name}"));
        var before = Shape(screen);
        while (watch.Elapsed < PageWait)
        {
            await Task.Delay(PageLook, ct).ConfigureAwait(false);
            screen = await recapture(ct).ConfigureAwait(false);
            var now = Shape(screen);
            if (now == before) break;
            before = now;
        }
        return screen;
    }

    /// <summary>17 Dec 2026: how long a step waits for what it needs on screen (a website still loading), and how often it looks again.</summary>
    public static readonly TimeSpan PageWait = TimeSpan.FromSeconds(5);

    /// <summary>For the search box of a website that was just opened (29 Dec 2026: YouTube showed its own only after more than 5 s, and nothing was searched).</summary>
    public static readonly TimeSpan SiteWait = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ButtonAfter = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan PageLook = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// What <paramref name="find"/> finds on <paramref name="screen"/>; while it finds nothing after an earlier step of
    /// the plan, the screen is read again every <see cref="PageLook"/> for up to <see cref="PageWait"/>. With the screen
    /// it was found on, or the last one read.
    /// </summary>
    private static async Task<(T? Found, ScreenSnapshot Screen)> WaitOnScreenAsync<T>(PlanRun run, ScreenSnapshot screen, Func<ScreenSnapshot, T?> find,
        CancellationToken ct, TimeSpan? wait = null) where T : class
    {
        var found = find(screen);
        if (found is not null || run.Recapture is not { } recapture || run.Current == 0) return (found, screen);
        var watch = Stopwatch.StartNew();
        while (found is null && watch.Elapsed < (wait ?? PageWait))
        {
            await Task.Delay(PageLook, ct).ConfigureAwait(false);
            screen = await recapture(ct).ConfigureAwait(false);
            found = find(screen);
        }
        return (found, screen);
    }

    /// <summary>
    /// The step now out, made ready for the screen: a website's keys need a browser's address bar (17 Dec 2026: they went
    /// to the app in front, a browser or not), and search_page its page's search box, as whose steps it runs. Both are
    /// waited for: a browser or page just opened is still drawing. Stop: neither is there.
    /// </summary>
    private async Task<(PlanNext? Stop, ScreenSnapshot Screen)> ReadyAsync(PlanRun run, ScreenSnapshot screen, CancellationToken ct)
    {
        if (SlmPlanner.GoesToWebsite(run.Steps, run.Current))
        {
            (var bar, screen) = await WaitOnScreenAsync(run, screen, SlmPlanner.AddressBar, ct).ConfigureAwait(false);
            if (bar is null && !WebSteps.IsBrowser(screen)) return (NoAddressBar(run, run.Steps[run.Current + 1]), screen);
        }
        if (run.Steps[run.Current].Tool == SlmPlanner.SearchPage)
        {
            (var found, screen) = await ExpandSearchAsync(run, screen, ct).ConfigureAwait(false);
            if (!found) return (NoSearchBox(run, run.Steps[run.Current]), screen);
        }
        return (null, screen);
    }

    /// <summary>
    /// A new plan's first step on the screen it was heard on: a search of the website in front is made the steps it runs
    /// as. Null, with why and its code (args.slm_reject): no search box on this page, or no browser in front for a website.
    /// </summary>
    private static List<PlannedStep>? Startable(List<PlannedStep> aimed, ScreenSnapshot screen, out string? problem, out string? code)
    {
        (problem, code) = (null, null);
        if (aimed[0].Tool == SlmPlanner.SearchPage)
        {
            if ((SlmPlanner.SearchOrWebSearchSteps(aimed[0], screen) ?? (SitePages.SearchButton(screen) is { } button ? SitePages.OpenSearch(button, aimed[0]) : null)) is not { } searching)
            {
                (problem, code) = ("step 1: no search box on this page", "no_search_box");
                return null;
            }
            aimed = [.. searching, .. aimed.Skip(1)];
        }
        // A browser can hide its address bar behind a box of its own ("find on this page", 29 Dec 2026); Ctrl+L works there, too.
        if (SlmPlanner.GoesToWebsite(aimed, 0) && !WebSteps.IsBrowser(screen))
        {
            (problem, code) = ("step 1: no browser in front for the website", "no_address_bar");
            return null;
        }
        return aimed;
    }

    /// <summary>The name of a website that was typed without an ending and just sent (Ctrl+L, the name, Enter); null: that was not the last step.</summary>
    private static string? BareSite(PlanRun run) =>
        run.Current >= 3 && Submits(run, run.Current - 1) && SlmPlanner.GoesToWebsite(run.Steps, run.Current - 3) && run.Steps[run.Current - 2].Text("text") is { } site && !SlmPlanner.IsWebAddress(site) ? site : null;

    /// <summary>
    /// 29 Dec 2026: "open google maps and search for beaches in goa" searched Google for "beaches in goagoogle maps". When the browser shows what it found for a
    /// name, and not the website, the result that is the site is opened next.
    /// </summary>
    private async Task<ScreenSnapshot> ToTheSiteAsync(PlanRun run, ScreenSnapshot screen, CancellationToken ct)
    {
        var name = BareSite(run)!;
        screen = await SettleAsync(run, screen, run.TitleAtSend ?? "", expectChange: true, ct).ConfigureAwait(false);
        if (!SitePages.IsResults(screen)) return screen;
        (var link, screen) = await WaitOnScreenAsync(run, screen, s => SitePages.LinkTo(name, s), ct, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        if (link is null) return screen;
        SlmRepairs.Hit("a site's name found results: the site itself is opened");
        run.Steps = [.. run.Steps.Take(run.Current), SitePages.Press(link, leaves: true), .. run.Steps.Skip(run.Current)];
        return screen;
    }

    /// <summary>17 Dec 2026: the search_page step now out as the steps it runs as, on the page's search box (waited for); false: none.</summary>
    private static async Task<(bool Found, ScreenSnapshot Screen)> ExpandSearchAsync(PlanRun run, ScreenSnapshot screen, CancellationToken ct)
    {
        var planned = run.Steps[run.Current];
        var opened = planned.Args[SitePages.OpenedArg] is not null;
        // On the way to a website its own box is waited for: until the page is there the address bar can be empty, and then the web was searched.
        var site = Enumerable.Range(0, run.Current).Reverse().Where(i => SlmPlanner.GoesToWebsite(run.Steps, i)).Select(i => run.Steps[i + 1].Text("text")).FirstOrDefault();
        Func<ScreenSnapshot, IReadOnlyList<PlannedStep>?> find = s => site is null && !opened ? SlmPlanner.SearchOrWebSearchSteps(planned, s) : SlmPlanner.SearchSteps(planned, s);
        var (steps, now) = await WaitOnScreenAsync(run, screen, find, ct, opened ? PageWait : ButtonAfter).ConfigureAwait(false);
        if (steps is null && !opened)
        {
            // A page can show a button before its box; when no box has come by now, the button opens it.
            (steps, now) = await WaitOnScreenAsync(run, now, s => find(s) ?? (SitePages.SearchButton(s) is { } button ? SitePages.OpenSearch(button, planned) : null), ct, SiteWait - ButtonAfter).ConfigureAwait(false);
        }
        if (steps is null && site is not null && SlmPlanner.AddressBar(now) is { } bar)
        {
            SlmRepairs.Hit("a site without a search of its own: the web is searched, on that site");
            // The site that is open says better which one it is than the name that was said.
            steps = SitePages.WebSearch(planned.Text("query")!.Trim(), SlmPlanner.Held(bar) is { } open && SlmPlanner.IsWebAddress(open) ? open : site);
        }
        if (steps is null) return (false, now);
        run.Steps = [.. run.Steps.Take(run.Current), .. steps, .. run.Steps.Skip(run.Current + 1)];
        return (true, now);
    }

    /// <summary>17 Dec 2026: a website's steps with no browser in front (no address bar): the plan stops and says so.</summary>
    private PlanNext NoAddressBar(PlanRun run, PlannedStep address)
    {
        var step = run.Current + 1;
        var what = $"go to {address.Text("text")}";
        var stopped = $"Stopped at step {step} of {run.Steps.Count}: {what}: no browser in front.";
        Log?.Invoke($"slm plan #{run.Id}: {stopped}");
        return StopAt(run, stopped, step, what, "no browser in front", "no_address_bar");
    }

    /// <summary>17 Dec 2026: search_page found no search box on the page, even after waiting for it: the plan stops and says so.</summary>
    private PlanNext NoSearchBox(PlanRun run, PlannedStep planned)
    {
        var step = run.Current + 1;
        var stopped = $"Stopped at step {step} of {run.Steps.Count}: {SlmPlanner.Describe(planned)}: no search box on this page.";
        Log?.Invoke($"slm plan #{run.Id}: {stopped}");
        return StopAt(run, stopped, step, SlmPlanner.Describe(planned), "no search box on this page", "no_search_box");
    }

    private const string RestUnusable = "rest_unusable";
    private const string RestOtherStart = "rest_other_start";

    /// <summary>Room for max_plan_steps calls with text to type.</summary>
    private const int PlannerTokens = 480;

    /// <summary>
    /// Asks the planner about <paramref name="heard"/> as an escalation would (same prompt, tools, route and time
    /// limit) and reads the answer with the same checks as <see cref="PlanAsync"/>, in the same order, but runs
    /// nothing, queues nothing and skips the grammar: for testing the model (the harness's :plan,
    /// scripts/test-slm.ps1). Keep it in step with PlanAsync. With the short planner (slm.planner: v2) that is its page, its
    /// examples, the remark check, and one more try for an answer that cannot be read or leaves a part of the words out.
    /// </summary>
    public async Task<PlanCheck> CheckPlanAsync(string heard, ScreenSnapshot screen, PipelineState state, CancellationToken ct = default)
    {
        heard = SpokenAddress.Join(heard, _planner.WebEndings);
        string User(string? correction) => Short(image: null) ? _short.User(heard, screen, state, correction) : _planner.User(heard, screen, state) + (correction ?? "");
        var user = User(null);
        var route = _planner.Retrieval.Route(heard);
        var watch = Stopwatch.StartNew();
        PlannerReply asked = default;
        var isRemark = false;
        if (_assist.SupportsTools)
        {
            var remark = Short(image: null) && !V2.ShortPlanner.IsOrder(heard, _goalVerbs) ? AskRemarkAsync(heard, ct).Remark : null;
            asked = await AskPlannerAsync(user, heard, watch, ct, route, screen: screen).ConfigureAwait(false);
            if (MoreToAsk(asked.Reply) is { } correction && CanCorrect(watch, ct))
            {
                user = User(correction);
                asked = await AskPlannerAsync(user, heard, watch, ct, route, screen: screen).ConfigureAwait(false);
            }
            isRemark = remark is not null && await V2.RemarkCheck.SettleAsync(remark).ConfigureAwait(false);
        }
        var latency = watch.ElapsedMilliseconds;

        // What PlanWithAsync asks once more for: an answer that cannot be read, or fewer steps than the parts said.
        string? MoreToAsk(SlmToolReply? reply)
        {
            if (reply is null || SlmTools.Calls(reply) is not { Count: > 0 } answered) return null;
            var written = string.Join("; ", answered.Select(c => $"{c.Name}({c.RawArguments})"));
            if (_planner.Read(answered, out var unreadable) is not { } read)
                return Short(image: null) ? V2.ShortPlanner.Correction(reply.Content) : Correction(written, unreadable!);
            if (!_config.CoverAll || read.Any(s => s.Tool == SlmPlanner.AskUser) || SlmPlanner.Parts(heard) is not { Count: > 1 } parts
                || SlmPlanner.Asked(Worded(SlmPlanner.KeepSaid(read, heard, out _, _config.RelatedClicks, screen: screen), heard, screen)) >= parts.Count) return null;
            return Short(image: null) ? V2.ShortPlanner.Missing(reply.Content, parts) : SlmPlanner.Missing(written, parts);
        }
        var model = asked.Reply?.Model is { Length: > 0 } m ? m : _assist.Model;
        PlanCheck Result(string verdict, string? problem, IReadOnlyList<SlmToolCall>? calls = null, IReadOnlyList<PlannedStep>? steps = null,
            IReadOnlyList<string>? leftOut = null, string? readBack = null, BoundStep? first = null) =>
            new(heard, verdict, problem, latency, model, route, user, asked.Reply, calls ?? [], steps ?? [], leftOut ?? [], readBack, first);

        if (!_assist.SupportsTools) return Result(PlanCheck.NoToolModel, $"the server has no {_config.ToolModel} (slm.tool_model): the app would pick from the menu instead");
        if (asked.Failed) return Result(PlanCheck.NoAnswer, "no answer in time, or the server failed (see the line above)");
        if (asked.Reply is null) return Result(PlanCheck.NoAnswer, "the server refused the request with tools");
        var calls = SlmTools.Calls(asked.Reply);
        if (calls.Count == 0 && asked.Reply.Error is { } error) return Result(PlanCheck.NoAnswer, $"the server stopped with an error: {error}", calls);
        if (calls.Count == 0) return Result(PlanCheck.NotACommand, null, calls);
        if (isRemark) return Result(PlanCheck.NotACommand, "the remark check says the words ask for nothing", calls);
        var steps = _planner.Read(calls, out var problem);
        if (steps is null) return Result(PlanCheck.Rejected, problem, calls);
        if (steps.FirstOrDefault(s => s.Tool == SlmPlanner.AskUser) is { } ask) return Result(PlanCheck.Asks, ask.Text("question"), calls, steps);
        var kept = Worded(SlmPlanner.KeepSaid(steps, heard, out var unsaid, _config.RelatedClicks, screen: screen), heard, screen);
        if (ChatOn && kept.Count > 0)
        {
            // Questions are answered on the bar and leave the plan (StartChat); nothing is answered or written here.
            var toRun = kept.Where(s => s.Tool != SlmPlanner.Reply).ToList();
            if (toRun.Count == 0) return Result(PlanCheck.NotACommand, "answered on the bar, nothing to run", calls);
            kept = toRun;
        }
        if (kept.Count == 0) return Result(PlanCheck.Rejected, "every step was left out: none of them was in the words said", calls, steps, unsaid);
        var aimed = _planner.AimAtApps(kept, screen).ToList();
        var readBack = SlmPlanner.ReadBack(aimed);
        if (aimed.Count > _planner.PlanLimit)
            return Result(PlanCheck.Rejected, $"{aimed.Count} steps, more than slm.max_plan_steps {_config.MaxPlanSteps}", calls, aimed, unsaid, readBack);
        if (aimed[0].Tool == SlmPlanner.UiFind)
            return Result(PlanCheck.Searches, $"step 1 is ui_find(\"{aimed[0].Text("query")}\"): the app would search the window and plan again", calls, aimed, unsaid, readBack);
        if (Startable(aimed, screen, out problem, out _) is not { } startable) return Result(PlanCheck.Rejected, problem, calls, aimed, unsaid, readBack);
        aimed = startable;
        // Text the model writes is not written for a test: the step is a plan the app would run.
        if (IsChatStep(aimed[0])) return Result(PlanCheck.Plan, null, calls, aimed, unsaid, readBack);
        var first = _planner.Bind(aimed[0], screen, out problem);
        if (first is null && SlmPlanner.ContextToolNames.Contains(aimed[0].Tool))
            return Result(PlanCheck.Searches, $"step 1's control is not on this screen ({problem}): the app would search the window for it and plan again",
                calls, aimed, unsaid, readBack);
        if (first is null) return Result(PlanCheck.Rejected, $"step 1: {problem}", calls, aimed, unsaid, readBack);
        return Result(PlanCheck.Plan, null, calls, aimed, unsaid, readBack, first);
    }
}
