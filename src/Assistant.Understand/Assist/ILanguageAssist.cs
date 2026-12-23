using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// A small language model that interprets a command the grammar could not (block 6b). The
/// runtime (OpenVINO Model Server, or none) sits behind this, so block 6 never
/// changes when it does. It only completes short text: the menu number Part 2 asked for, or an
/// app name. <see cref="SlmEscalation"/> owns the menu, so it knows what the answer means, and
/// still checks every part of the intent it builds.
/// </summary>
public interface ILanguageAssist
{
    /// <summary>False until the runtime has answered once; false again after it fails.</summary>
    bool IsAvailable { get; }

    /// <summary>The runtime's model id, or "" when unknown.</summary>
    string Model => "";

    /// <summary>Null when there is no answer (unreachable, timed out, an error).</summary>
    Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct);

    /// <summary>
    /// The server has the tool-calling model (slm.tool_model). False: block 6b uses
    /// the menu. Runtimes without tool calls keep this default.
    /// </summary>
    bool SupportsTools => false;

    /// <summary>False until the runtime has answered once: its first answer can take much longer (the GPU compiles the model).</summary>
    bool IsWarm => true;

    /// <summary>Vision, Week 2: the tool-calling model reads images (slm.vision.models), so 6b may send the window with its requests.</summary>
    bool SupportsVision => false;

    /// <summary>Two models (17 Dec 2026): the served model requests with a picture go to; null when none.</summary>
    string? VisionModel => null;

    /// <summary>One chat request with <c>tools</c>; null when there is no answer (unreachable, refused, timed out).</summary>
    Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct) => Task.FromResult<SlmToolReply?>(null);

    /// <summary>
    /// Chat (21 Dec 2026): free text from the planning model (an answer, a note), with no tools and no step lines.
    /// Sent beside the planner's requests, not queued behind them. Null: no model, or no answer.
    /// </summary>
    Task<SlmReply?> ChatAsync(Chat.SlmChatRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(null);
}

/// <summary>A tool-call request: the fixed system part, the live screen part, the functions.</summary>
/// <param name="Tools">The OpenAI <c>tools</c> array (see <see cref="SlmPlanner"/>).</param>
/// <param name="Heard">The words, for fakes and logs.</param>
/// <param name="Prewarm">Only to make the server read the prompt ahead of time: the answer is thrown away.</param>
public sealed record SlmToolRequest(string SystemPrompt, string UserPrompt, System.Text.Json.Nodes.JsonArray Tools, int MaxTokens, string Heard,
    bool Prewarm = false)
{
    /// <summary>The short planner (slm.planner: v2): question and answer turns sent between the system part and the user part.</summary>
    public IReadOnlyList<(string User, string Assistant)> Turns { get; init; } = [];

    /// <summary>The short planner: no tools are sent, and this reads the answer's lines as calls. Not streamed unless <see cref="ReadFirstLine"/> is set.</summary>
    public Func<string, IReadOnlyList<SlmToolCall>>? ReadLines { get; init; }

    /// <summary>
    /// The short planner with slm.stream_lines (21 Dec 2026): the answer is streamed, and its first whole line goes
    /// through this as soon as it is written; a call it gives goes to <see cref="OnCall"/> before the rest is written.
    /// Null for a line that must wait for the whole answer.
    /// </summary>
    public Func<string, SlmToolCall?>? ReadFirstLine { get; init; }

    /// <summary>
    /// The short planner's goal page (slm.goal_lane, 22 Dec 2026): the answer is streamed and ends as soon as this says the
    /// text so far is enough. A plan that began to repeat itself ran to its token limit, 5 s for steps already written.
    /// </summary>
    public Func<string, bool>? StopWhen { get; init; }

    /// <summary>Ask for a streamed answer; each call is reported to <see cref="OnCall"/> as soon as it is complete.</summary>
    public bool Stream { get; init; }

    /// <summary>Phase 3: with <see cref="Stream"/>, the most time between one complete call and the next; past it the calls so far are the answer (<see cref="SlmToolReply.Cut"/>). 0: no limit.</summary>
    public int StepBudgetMs { get; init; }

    /// <summary>
    /// 17 Dec 2026 (log: 6b requests waited 20-50 s for a server that never answered while every later
    /// utterance queued behind them): with <see cref="Stream"/>, the most time until the first complete
    /// call. Past it with no call and no text the request fails (TimeoutException). 0: no limit.
    /// </summary>
    public int FirstCallMs { get; init; }

    public Action<SlmToolCall>? OnCall { get; init; }

    /// <summary>The one tool the model must call (tool_choice by name); null: the model chooses.</summary>
    public string? ToolChoice { get; init; }

    /// <summary>Vision, Week 2: the window in front, sent with the user part when the model reads images.</summary>
    public SlmImage? Image { get; init; }

    /// <summary>Phase 1 (17 Dec 2026): a planner request, sent with slm.sampling (others stay greedy).</summary>
    public bool Sample { get; init; }

    /// <summary>
    /// slm.think (21 Dec 2026), the short planner only: null, no thinking (as before); 0, think as long as it needs;
    /// N, at most N tokens of thinking, after which its notes go with a second request that does not think.
    /// </summary>
    public int? Think { get; init; }

    /// <summary>
    /// "Think more" (21 Dec 2026): a short plan that may think for minutes runs beside other requests, not in the one
    /// request slot, so commands said meanwhile are not held up behind it.
    /// </summary>
    public bool Beside { get; init; }
}

/// <summary>
/// Vision, Week 2 (17 Dec 2026): the window in front as the model sees it, a JPEG with a number drawn
/// on each control (<see cref="Marks"/>: number -> its rect on screen). Memory only, never logged.
/// </summary>
/// <param name="Jpeg">The encoded image.</param>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="Area">The screen area shown, [x, y, width, height] in physical pixels.</param>
/// <param name="Scale">Image pixels per screen pixel (1 or less).</param>
/// <param name="SnapshotId">The snapshot whose controls are numbered (the number is control c&lt;number&gt;).</param>
public sealed record SlmImage(byte[] Jpeg, int Width, int Height, IReadOnlyList<int> Area, double Scale, int SnapshotId)
{
    /// <summary>The numbers drawn, as control numbers (c14 -> 14).</summary>
    public IReadOnlyList<int> Marks { get; init; } = [];

    public long CaptureMs { get; init; }

    /// <summary>
    /// OCR text pointing (17 Dec 2026): the words OCR read in the same window, rects in physical
    /// screen pixels, for <see cref="TextAnchor"/>. Empty when OCR is off, unavailable or too slow.
    /// Memory only, never logged.
    /// </summary>
    public IReadOnlyList<SlmTextLine> Text { get; init; } = [];

    /// <summary>The OCR read's time for <see cref="Text"/> (0 when it came from the cache or there is none), for the log.</summary>
    public long TextMs { get; init; }

    public string DataUrl => "data:image/jpeg;base64," + Convert.ToBase64String(Jpeg);

    /// <summary>
    /// Vision on demand (17 Dec 2026): false for an OCR read with no picture (no JPEG), which places
    /// text anchors but never goes to the model.
    /// </summary>
    public bool HasPicture => Jpeg.Length > 0;

    /// <summary>
    /// The scale click_point's x and y are on (slm.vision.point_scale): above 0, they run 0 to
    /// PointScale across the image's width and height, always (Qwen3.5 and Qwen3-VL answer 0-1000
    /// even when asked for pixels); 0, image pixels.
    /// </summary>
    public int PointScale { get; init; }

    /// <summary>
    /// A point the model gave, on screen; null when it is outside the image. With <see cref="PointScale"/>
    /// above 0 the point is always read on that scale. With 0 it is read as image pixels, and a point
    /// that does not fit the image's pixels but fits 0-1000 is read as 0-1000.
    /// </summary>
    public (int X, int Y)? ToScreen(double x, double y)
    {
        if (x < 0 || y < 0) return null;
        if (PointScale > 0)
        {
            if (x > PointScale || y > PointScale) return null;
            x = x / PointScale * Width;
            y = y / PointScale * Height;
        }
        else if (x > Width || y > Height)
        {
            if (x > 1000 || y > 1000) return null;
            x = x / 1000 * Width;
            y = y / 1000 * Height;
        }
        return ((int)Math.Round(Area[0] + (x / Scale)), (int)Math.Round(Area[1] + (y / Scale)));
    }
}

/// <summary>One function call as the server returned it. <paramref name="Arguments"/> is null when they were not a JSON object.</summary>
public sealed record SlmToolCall(string Name, JsonObject? Arguments, string RawArguments)
{
    /// <summary>
    /// Text the server left after the arguments' JSON object (16 Dec 2026: when Qwen3 garbles &lt;/tool_call&gt;, the next
    /// calls land here), or null. <see cref="SlmTools.Calls"/> reads calls out of it.
    /// </summary>
    public string? After { get; init; }

    /// <summary>The short planner's: this step goes to a window the words do not plainly name (<see cref="V2.WindowGuess"/>).</summary>
    public V2.GuessedFrom Guess { get; init; }
}

/// <summary>
/// What came back: the calls in order, and any text (a "none", or calls the server's parser left
/// in the content). Tool calls carry no token probabilities, so their confidence is unknown.
/// </summary>
public sealed record SlmToolReply(IReadOnlyList<SlmToolCall> Calls, string Content)
{
    public string Model { get; init; } = "";

    public long LatencyMs { get; init; }

    /// <summary>The prompt's size as the server counted it (usage.prompt_tokens), when it says.</summary>
    public int? PromptTokens { get; init; }

    /// <summary>The answer was cut off (streamed: a step's budget ran out; the short planner's: its room did); <see cref="Calls"/> are the complete ones.</summary>
    public bool Cut { get; init; }

    /// <summary>Phase 3: when the first call was complete (streamed answers only).</summary>
    public long? FirstCallMs { get; init; }

    /// <summary>An error the server sent in the stream ("Generated tool call structure is not valid"); the call it broke is left out.</summary>
    public string? Error { get; init; }

    /// <summary>The first answer was empty (no call, no text) and this is the second (<see cref="SlmEscalation"/>'s planner).</summary>
    public bool Retried { get; init; }

    /// <summary>slm.think: tokens the model wrote (thinking and answer, both requests when the thinking was capped), when the server says.</summary>
    public int? CompletionTokens { get; init; }

    /// <summary>slm.think: the model thought first; <see cref="ThinkCut"/> when its thinking ran past the cap.</summary>
    public bool Thought { get; init; }

    public bool ThinkCut { get; init; }
}

/// <summary>For <c>:slm status</c>.</summary>
public interface IDescribeAssist
{
    string Describe();
}

public enum SlmAsk
{
    /// <summary>Which menu item did the user mean? Answer: one number, 0 for none.</summary>
    Pick,
    /// <summary>The picked item needs an app: which one? Answer: its name.</summary>
    AppName,
    /// <summary>The prompt up to the menu, sent ahead of time so the server has read it already. Answer ignored.</summary>
    Prewarm,
    /// <summary>
    /// Block 6b's first question on a screen with controls: the same as <see cref="Pick"/>, but the
    /// menu holds only the commands without a control (the first items of the full menu, same
    /// numbers). A sure pick there is used; anything else asks <see cref="Pick"/> with the full menu.
    /// </summary>
    PickCommand,
    /// <summary>The short planner's second question (<see cref="V2.RemarkCheck"/>): do the words ask for something? Answer: yes or no. Asked beside the plan, not after it.</summary>
    Remark,
    /// <summary>Do the words say what is in the window they want (<see cref="V2.WindowGuess"/>)? Answer: yes or no.</summary>
    NamesWindow,
    /// <summary>slm.goal_lane (<see cref="V2.GoalCheck"/>): do the words leave the steps to the PC? Answer: yes or no.</summary>
    Goal,
    /// <summary>slm.goal_lane: do the words tell what is happening to the person now? Answer: yes or no.</summary>
    GoalNow,
    /// <summary>slm.goal_lane: is there something the PC can do about it? Answer: yes or no.</summary>
    GoalHelps,
    /// <summary>slm.goal_lane: does the finished plan do something about what was said? Answer: yes or no.</summary>
    GoalServes,
}

/// <param name="SystemPrompt">The fixed part: the task and the rules. Cacheable.</param>
/// <param name="UserPrompt">The live part: app, focus, the numbered menu, recent commands, what was heard.</param>
/// <param name="MaxTokens">How long the answer may be: 1 for a menu number (up to 3 digits is one token).</param>
/// <param name="Heard">The words, for fakes and logs.</param>
/// <param name="Reason">Why the grammar failed (no_match, not_said_alone, no_control_match).</param>
/// <param name="Menu">The menu in the user prompt; item n is Menu[n - 1].</param>
public sealed record SlmRequest(string SystemPrompt, string UserPrompt, int MaxTokens, string Heard, string Reason,
    IReadOnlyList<MenuItem> Menu, SlmAsk Ask = SlmAsk.Pick)
{
    /// <summary>Question and answer turns sent between the system part and the user part.</summary>
    public IReadOnlyList<(string User, string Assistant)> Turns { get; init; } = [];
}

/// <summary>What the model wrote.</summary>
/// <param name="Probability">How likely the model found exactly this answer (the product of its
/// tokens' probabilities), when the runtime reports them; else null.</param>
public sealed record SlmReply(string Text, double? Probability)
{
    /// <summary>The runtime's model id.</summary>
    public string Model { get; init; } = "";

    public long LatencyMs { get; init; }

    /// <summary>
    /// The runtime normally reports probabilities but this answer came without them (the server
    /// refused logprobs for it): its confidence is unknown, which must not count as sure.
    /// </summary>
    public bool ConfidenceUnknown { get; init; }

    /// <summary>Chat: the answer ran out of room (finish_reason length).</summary>
    public bool Cut { get; init; }

    /// <summary>Chat: the tokens written (the server's usage.completion_tokens), when it says.</summary>
    public int? CompletionTokens { get; init; }

    /// <summary>Chat, "think more": the model thought first; <see cref="Text"/> is the answer only.</summary>
    public bool Thought { get; init; }
}

/// <summary>
/// One thing the user could have meant: a command from commands.yaml, with a control from the
/// screen if its pattern has a &lt;control&gt; slot.
/// </summary>
/// <param name="Number">1-based, as shown to the model.</param>
/// <param name="Label">How it reads in the menu: "click Send", "scroll down", "switch to &lt;app&gt;".</param>
public sealed record MenuItem(int Number, string Label, ActionSpec Spec, CommandDef Command, ControlInfo? Control);

/// <summary>
/// The answer as menu picks. Today's number-only reply gives command (one pick) or
/// not_a_command (0); clarify and plan are kept for an answer format that names several picks.
/// </summary>
/// <param name="Result">command | clarify | plan | not_a_command.</param>
/// <param name="Picks">Menu numbers: one for a command, the options for clarify, the steps of a plan.</param>
/// <param name="App">The app's name, for an item with an &lt;app&gt; slot.</param>
/// <param name="Amount">A number the user said, for an item with a &lt;number&gt; slot.</param>
public sealed record SlmAnswer(string Result, IReadOnlyList<int> Picks, string? App, int? Amount, double Confidence);

/// <summary>
/// What the picks mean, in actions and controls: the form <see cref="SlmEscalation.Validate"/>
/// checks and maps to an intent.
/// </summary>
/// <param name="Result">command | plan | clarify | not_a_command.</param>
public sealed record SlmResponse(
    string Result,
    IReadOnlyList<SlmStep> Steps,
    string? Question,
    IReadOnlyList<SlmOption> Options,
    double Confidence)
{
    public string Model { get; init; } = "";
}

/// <param name="ControlId">A control in the current snapshot, or null for actions without one.</param>
/// <param name="ControlName">Only for a step after switch_app / open_app, whose window is not on
/// screen yet: the control's name, for Part 4 to resolve once it is.</param>
public sealed record SlmStep(string Action, string? ControlId, JsonObject Args, string? ControlName = null);

public sealed record SlmOption(string ControlId, string Name);

/// <summary>No model: grammar only.</summary>
public sealed class NullAssist : ILanguageAssist, IDescribeAssist
{
    public static readonly NullAssist Instance = new();

    public bool IsAvailable => false;

    public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(null);

    public string Describe() => "none (grammar only)";
}
