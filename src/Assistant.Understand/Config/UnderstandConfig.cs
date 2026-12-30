using Assistant.Contracts;

namespace Assistant.Understand.Config;

public sealed record Thresholds(
    double Confident,
    double ControlAccept,
    double ClarifyWithin,
    double ClarifyFloor,
    double PartialNameFactor,
    double SelfCorrectionMinConf,
    double PhoneticScore,
    // Practice-run gap 4 (10 Dec 2026): a dictation of at most NoiseMaxWords words heard below
    // NoiseBelow is noise (a cough, a chair, a mumble), not text: kind none, reason noise.
    double NoiseBelow = 0.30,
    int NoiseMaxWords = 2,
    // Near-command match (14 Dec 2026, recorded test): in command mode, words that match no phrase
    // stand for the one valid phrase they are spelled close to ("make that world" -> "make that
    // bold") when it scores at least NearPhraseAccept and leads every other command by
    // NearPhraseLead. Such a command always asks first (Block 9). 0 turns it off (--no-near-match).
    double NearPhraseAccept = 0.70,
    double NearPhraseLead = 0.15,
    // The misheard word is the unsure one, so a near match needs less speech confidence than
    // `confident`; below this the words are too unsure to guess from.
    double NearPhraseMinConfidence = 0.10,
    // 14 Dec 2026 live run: four-word commands heard at 0.09-0.29 in Notepad were typed as text.
    // A dictation of 3 words or more heard below UnsureDictationBelow is held, not
    // typed: kind none, reason unsure; "type that" still types it. 0 turns it off.
    double UnsureDictationBelow = 0.35,
    // 15 Dec 2026 (soft speech): `confident` for a command phrase said on its own word for word
    // (exact grammar, slot as heard). Block 9 runs such a phrase from there.
    double ExactCommandConfident = 0.30,
    // Feedback round 2, step 2 (15 Dec 2026), --feedback only, never from understand.yaml: a dictation the
    // noise or unsure rule would not type is typed, and its args carry would_drop (the reason), so the
    // feedback log and panel can tell it apart. Off: those rules drop and hold as above.
    bool TypeWouldDrop = false,
    // 28 Dec 2026: with the talk key held, a command heard less surely than `confident` (the mean of its words)
    // is asked about from here up instead of dropped, and block 6b is asked from here up too.
    double HeldAskFrom = 0.30,
    // ... and heard hands-free from here up: higher, because the words may be somebody else's.
    double HandsFreeAskFrom = 0.60,
    // 28 Dec 2026: with the talk key held, words that are no command but sound this much like one ("goes this stab") are
    // asked about when the model makes nothing of them either (Commands.MisheardCommand); 1: never.
    double MisheardAskFrom = 0.78,
    // ... and from here up at once, before the model.
    double MisheardSureFrom = 0.90);

public sealed record AppSet(
    IReadOnlySet<string> Apps,
    IReadOnlySet<string> Processes,
    IReadOnlySet<FieldKind> FieldKinds)
{
    public bool Contains(ScreenSnapshot screen) =>
        Apps.Contains(screen.FocusedApp.Name)
        || Processes.Contains(screen.FocusedApp.Process)
        || (screen.FocusedField is { } field && FieldKinds.Contains(field.Kind));
}

/// <summary>Block 6b settings (understand.yaml slm:).</summary>
/// <summary>slm.think: whether the short planner thinks before its steps.</summary>
public enum ThinkMode { Off, Capped, Full }

public sealed record SlmConfig
{
    public bool Enabled { get; init; }
    public string Model { get; init; } = "";
    public string OpenVinoEndpoint { get; init; } = "";
    public int TimeoutMs { get; init; } = 3000;
    public int AvailabilityRetryS { get; init; } = 60;
    public double MinConfidence { get; init; } = 0.6;
    public IReadOnlySet<string> EscalateReasons { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ActionWords { get; init; } = new HashSet<string>();
    public double ControlWordSimilarity { get; init; } = 0.6;
    /// <summary>An utterance of at least this many words passes the pre-filter with no action word (0: off). Field run 10 Dec: natural requests are long; the planner answers none quickly for talk.</summary>
    public int PrefilterMinWords { get; init; } = 5;
    /// <summary>Planner prompt: the CONTROLS line stops at about this many characters (10 Dec 2026: keeps the prompt near 1,000 tokens).</summary>
    public int MaxControlListChars { get; init; } = 1500;
    public int MaxControls { get; init; } = 50;
    public int MaxSteps { get; init; } = 3;
    /// <summary>The model's own confidence needed to act on a pick; below it, a silent kind none.</summary>
    public double MinAnswerConfidence { get; init; } = 0.6;
    /// <summary>Command ids (commands.yaml) never put on the menu: the model must not guess these.</summary>
    public IReadOnlySet<string> MenuExclude { get; init; } = new HashSet<string>();

    // Plans with tool calls.
    /// <summary>The alias of the tool-calling model, looked up in /models like <see cref="Model"/>.</summary>
    public string ToolModel { get; init; } = "";
    /// <summary>The time a tool-call answer may take (it writes JSON, not one token).</summary>
    public int ToolTimeoutMs { get; init; } = 4000;
    /// <summary>The tool timeout until the server has answered once: the first request compiles the model on the GPU (field run 10 Dec 2026: 4 s was not enough).</summary>
    public int ColdToolTimeoutMs { get; init; } = 15000;
    /// <summary>The most steps one tool-call answer may have (calls beyond it reject the whole answer).</summary>
    public int MaxPlanSteps { get; init; } = 5;
    /// <summary>
    /// Block 6b's speech confidence skips this many of the least sure words, in an utterance of at
    /// least this many + 2 words: one misheard word ("switch to Word and go down a bit", "Word" at
    /// 0.29) no longer keeps a clear sentence from the model. 0: the lowest word, as before.
    /// </summary>
    public int IgnoreWeakestWords { get; init; } = 1;

    /// <summary>The most time between one complete step and the next before the plan is cut there.</summary>
    public int StepBudgetMs { get; init; } = 2000;

    /// <summary>
    /// 17 Dec 2026: the most time a warm planner request may take to give its first call (an image
    /// adds vision.extra_timeout_ms; a cold server gets cold_tool_timeout_ms). Before this, a request
    /// could wait tool_timeout_ms + max_plan_steps x step_budget_ms (20-24 s) for a server that had
    /// stopped answering, and every utterance said meanwhile queued behind it.
    /// </summary>
    public int FirstCallTimeoutMs { get; init; } = 6000;

    /// <summary>
    /// 17 Dec 2026 (log: one utterance's planning took 28 s: OCR, plan, a second plan with the image,
    /// an aim): the most time block 6b may spend on one utterance or one plan step in all. Past it
    /// the utterance ends with nothing done and the bar says the model took too long.
    /// </summary>
    public int PlanBudgetMs { get; init; } = 15000;

    /// <summary>Vision, Week 2 (17 Dec 2026): block 6b also sees the window, when the served model reads images.</summary>
    public VisionConfig Vision { get; init; } = new();

    // Phase 1 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026): each off (as before) until a bench shows it helps.

    /// <summary>
    /// A plan that ran to the end with no step failing is kept (the words, the app in front and
    /// whether a text field had focus) and used again for the same words on the same kind of screen,
    /// with no model call: the same request gives the same plan every time, at once.
    /// </summary>
    public bool PlanCache { get; init; }

    /// <summary>How many plan examples (data/plan-examples.yaml, picked by BM25) go with each request. 3 before 17 Dec.</summary>
    public int ExampleCount { get; init; } = 3;

    /// <summary>Only the tools that can apply to the screen are offered (no format or select_all with no text field, no ui_* with no controls).</summary>
    public bool ToolSubset { get; init; }

    /// <summary>When the RECENT COMMANDS part goes with a request.</summary>
    public RecentCommandsMode RecentCommands { get; init; } = RecentCommandsMode.Always;

    /// <summary>The planner's sampling settings. Default: temperature 0 and the server's own for the rest (as before).</summary>
    public SamplingConfig Sampling { get; init; } = new();
    /// <summary>
    /// Goal fixes (17 Dec 2026, goal bench: "get rid of the old file" clicked OneDrive's Start backup,
    /// "delete all my files" clicked Send): a click, ui_invoke, ui_toggle, ui_select or ui_expand step
    /// whose control shares no word with what was said is left out. On by default since 19 Dec 2026.
    /// </summary>
    public bool RelatedClicks { get; init; } = true;
    /// <summary>
    /// Goal fixes (17 Dec 2026, planner bench: every multi-step miss stopped after step 1): a plan with
    /// fewer steps than the parts of the request ("open notepad then type hello and save") is asked
    /// for once more, naming the parts. On by default since 19 Dec 2026.
    /// </summary>
    public bool CoverAll { get; init; } = true;
    /// <summary>
    /// 21 Dec 2026 (taken from Qwen-Agent, which streams every answer and acts on each call as it completes): the
    /// short planner's answer is streamed, and its first line starts as soon as it is written when it is a safe step
    /// (the streamed tool path's early-start rules, and the remark check has said it is a request). The rest of the
    /// plan is read when the answer ends; with cover_all, a plan that left parts out is asked for once more then.
    /// </summary>
    public bool StreamLines { get; init; } = true;
    /// <summary>
    /// slm.think (21 Dec 2026): the short planner thinks before it answers. Off (as before), capped (at most
    /// <see cref="ThinkTokens"/> of thinking; cut there, its notes so far go with a second, unthinking request) or
    /// full. A thinking request is not streamed.
    /// </summary>
    public ThinkMode Think { get; init; } = ThinkMode.Off;
    /// <summary>slm.think_tokens: with think: capped, the most thinking before the steps are asked for.</summary>
    public int ThinkTokens { get; init; } = 160;
    /// <summary>slm.think_for: talk (only words that look like a question, small talk or a request to write) or all.</summary>
    public bool ThinkForAll { get; init; }
    /// <summary>slm.think_timeout_ms: added to the planner's time limit when it thinks.</summary>
    public int ThinkTimeoutMs { get; init; } = 30000;
    /// <summary>
    /// slm.recent_said (21 Dec 2026): the short planner is told the last this many sentences and what came of them,
    /// so "type hello in it" after "open notepad" has its context. 0: only the last command, and only when the words
    /// point back ("that", "it"), as before.
    /// </summary>
    public int RecentSaid { get; init; } = 3;
    /// <summary>
    /// 21 Dec 2026 (taken from Qwen-Agent, which gives the model each tool's output): a repair or a goal check is told
    /// what each step that ran did ("now on", "it was already so", "no change was seen"), not only which steps ran.
    /// </summary>
    public bool StepResults { get; init; } = true;
    /// <summary>
    /// Phase 2 (18 Dec 2026): after a plan has run, the model is shown the screen and says whether the
    /// goal is reached or calls the next steps, up to <see cref="GoalRounds"/> times. On by default since 19 Dec 2026.
    /// </summary>
    public bool GoalAgent { get; init; } = true;
    /// <summary>slm.goal_rounds: most goal checks after one utterance's plan, 1 to 6.</summary>
    public int GoalRounds { get; init; } = 3;
    /// <summary>
    /// slm.goal_lane (22 Dec 2026): words that name an outcome or a situation, not a step ("i'm on a plane now"), get a
    /// request and checks of their own (<see cref="Assist.V2.GoalCheck"/>, <see cref="Assist.V2.GoalRules"/>). Short planner only. Off: nothing changes.
    /// </summary>
    public bool GoalLane { get; init; }
    /// <summary>slm.goal_lane_second_look: after a goal's plan has run, the model looks again as with <see cref="GoalAgent"/>, for goal plans only.</summary>
    public bool GoalLaneSecondLook { get; init; }
    /// <summary>
    /// Phase 3 (18 Dec 2026): the calculate and files tools, which the planner expands into
    /// Calculator's and File Explorer's own keys. On by default since 19 Dec 2026.
    /// </summary>
    public bool Recipes { get; init; } = true;
    /// <summary>slm.planner (19 Dec 2026): v1, tool calls with the whole screen and all tools; v2, the short planner (<see cref="Assist.V2.ShortPlanner"/>). Requests with a picture are always v1.</summary>
    public PlannerVersion Planner { get; init; } = PlannerVersion.V1;
    /// <summary>slm.short_controls: most controls the short planner is shown, the ones that fit the words first. 0 to 60.</summary>
    public int ShortControls { get; init; } = 20;
    /// <summary>slm.short_examples: solved requests nearest to the words that go with a short request, besides the fixed ones. 0 to 20.</summary>
    public int ShortExamples { get; init; } = 10;

    /// <summary>
    /// slm.tool_model may list several aliases, best first ("qwen3.5-4b, qwen3-4b"): the first one
    /// the server serves is used.
    /// </summary>
    public IReadOnlyList<string> ToolModels =>
        [.. ToolModel.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}

/// <summary>
/// understand.yaml slm.vision (vision plan, Week 2, 17 Dec 2026): block 6b is shown the window in
/// front with a number on every control, and may click by number or at a point, or answer in words.
/// Only for a served model whose id contains one of <see cref="Models"/>; any other model plans from
/// text as before.
/// </summary>
public sealed record VisionConfig
{
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Vision on demand (17 Dec 2026): when the window goes with a planner request as an image.
    /// OnDemand (default): only when the words need eyes (<see cref="VisualCues"/>, a click on
    /// something that is no control and no OCR text, a question about the screen), when the model
    /// asks with the look tool, or to retry a plan whose control is not on screen. Always: every
    /// request (as before). Off: never.
    /// </summary>
    public VisionMode Mode { get; init; } = VisionMode.OnDemand;

    /// <summary>
    /// Two models (17 Dec 2026): the served model that requests with a picture go to (vision planner,
    /// aim, fast click, look, bind retry); text requests go to slm.tool_model. Empty: the tool model,
    /// when it reads images. Not served: vision is unavailable and 6b plans from text.
    /// </summary>
    public string Model { get; init; } = "qwen3.5-4b";

    /// <summary>Words that point at how something looks ("the gear icon", "the blue tick", "top right"): with on_demand, the image goes.</summary>
    public IReadOnlyList<string> VisualCues { get; init; } =
    [
        "icon", "gear", "logo", "picture", "image", "photo", "thumbnail",
        "red", "green", "blue", "yellow", "orange", "purple", "grey", "gray", "black", "white", "colour", "color",
        "arrow", "tick", "checkmark", "checkbox", "toggle", "avatar",
        "top left", "top right", "bottom left", "bottom right", "corner", "on the left", "on the right",
        "the one", "that one", "this one", "looks like", "shaped",
    ];

    /// <summary>Openers of a question about the screen ("what does it say"): with on_demand, the image goes.</summary>
    public IReadOnlyList<string> ScreenQuestions { get; init; } =
    [
        "what's on the screen", "what is on the screen", "what's on screen", "what is on screen", "what's on my screen", "what is on my screen",
        "what does it say", "what does this say", "what does that say", "read the", "read me the", "read out", "read what",
        "what is this", "what's this", "what is that", "what's that", "what do you see", "what can you see", "describe the screen",
    ];

    /// <summary>
    /// With on_demand, a single click whose object matches a control this well (the grammar's
    /// matcher, 0-1) or names OCR text is planned from text; below it, on nothing, the image goes.
    /// </summary>
    public double ClickMatch { get; init; } = 0.6;

    /// <summary>Aliases of models that read images ("qwen3.5" matches OpenVINO/Qwen3.5-4B-int4-ov).</summary>
    public IReadOnlyList<string> Models { get; init; } = ["qwen3.5", "qwen3-vl", "gui-owl"];

    /// <summary>The image is scaled down to at most this many pixels wide (never up).</summary>
    public int MaxImageWidth { get; init; } = 1280;

    /// <summary>JPEG quality, 30-95.</summary>
    public int JpegQuality { get; init; } = 75;

    /// <summary>Controls numbered on the image and listed in MARKS, nearest the focus first.</summary>
    public int MaxMarks { get; init; } = 80;

    /// <summary>The most time capturing and marking the image may take; past it the model plans from text.</summary>
    public int CaptureTimeoutMs { get; init; } = 500;

    /// <summary>Added to slm.tool_timeout_ms when an image goes with the request (reading the image takes longer).</summary>
    public int ExtraTimeoutMs { get; init; } = 4000;

    /// <summary>
    /// The scale click_point's x and y are on: 1000 (default) means 0-1000 across the image's width
    /// and height, which Qwen3.5 and Qwen3-VL answer in even when asked for pixels (17 Dec 2026:
    /// four of four points on Notepad were on target read that way); 0 means image pixels.
    /// </summary>
    public int PointScale { get; init; } = 1000;

    /// <summary>
    /// A short second "aim" request for every click_point step (and a click_mark whose number is not
    /// on the image but has a label): just the image, what to point at, and the click_point tool.
    /// With the planner's long prompt Qwen3.5-4B put 2 of 4 points on target; asked alone, 4 of 4
    /// (17 Dec 2026, Notepad).
    /// </summary>
    public bool Aim { get; init; } = true;

    /// <summary>The most time one aim request may take; past it the planner's own point is kept.</summary>
    public int AimTimeoutMs { get; init; } = 6000;

    /// <summary>
    /// A plain single click ("click the blue tick", "please press Save") skips the planner: the aim
    /// alone points at what was said, and that one click_point is pinned and bound as usual. Only
    /// with an image and <see cref="Aim"/> on; a failed aim falls back to the planner.
    /// </summary>
    public bool FastClick { get; init; } = true;

    /// <summary>Verbs that start a plain single click (multi-word ones as words: "double click").</summary>
    public IReadOnlyList<string> ClickVerbs { get; init; } = ["click", "tap", "press", "hit", "select", "choose", "double click", "put the cursor", "place the cursor", "move the cursor", "put the caret"];

    /// <summary>The served model id reads images.</summary>
    public bool Reads(string? modelId) =>
        Enabled && modelId is { Length: > 0 } && Models.Any(m => Squash(modelId).Contains(Squash(m)));

    private static string Squash(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
}

/// <summary>slm.vision.mode: on_demand (default), always, off.</summary>
public enum VisionMode { OnDemand, Always, Off }

/// <summary>
/// understand.yaml routing: in a text field, a short utterance that starts with a command verb and names
/// an app or the window ("close notepad", "go to calculator") is a command; anything else is typed.
/// </summary>
public sealed record RoutingConfig
{
    /// <summary>The first word of such an utterance (after fillers and "please"), simplified.</summary>
    public IReadOnlySet<string> CommandVerbs { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "open", "close", "minimise", "minimize", "maximise", "maximize", "restore", "switch", "launch", "quit", "exit", "go" };
    /// <summary>Words that name the window when no app is named ("restore the window", "close this").</summary>
    public IReadOnlySet<string> WindowWords { get; init; } = new HashSet<string>(StringComparer.Ordinal) { "window", "app", "this", "it" };
    /// <summary>Longer utterances are dictation, whatever their first word.</summary>
    public int MaxCommandWords { get; init; } = 8;
    /// <summary>
    /// Phase 4 (10 Dec, 22:09): what a command in a text field ends with besides an app or a control
    /// on screen ("close this tab", "hide the status bar"). Each is one or more simplified words.
    /// </summary>
    public IReadOnlySet<string> ObjectWords { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "window", "tab", "tabs", "app", "application", "program", "status bar", "toolbar", "menu", "menu bar", "ribbon", "sidebar", "side bar", "panel", "pane", "title bar", "address bar", "search bar" };
    /// <summary>Phase 4: the request form's opening ("could you", "please"); words said before the verb.</summary>
    public IReadOnlySet<string> RequestOpeners { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "could you", "can you", "would you", "will you", "could you please", "can you please", "would you please", "please", "kindly" };
    /// <summary>Phase 4: the request form's ending ("for me", "please").</summary>
    public IReadOnlySet<string> RequestClosers { get; init; } = new HashSet<string>(StringComparer.Ordinal) { "for me", "please", "for me please", "again", "now", "for me again" };
    /// <summary>
    /// Goal fixes (17 Dec 2026, goal bench: 9 of 42 goals said with Notepad in front were typed into
    /// the note, "get rid of everything i wrote", "silence everything"): with this on, words in a text
    /// field that start with a goal verb and name a goal object or an app anywhere are a command for
    /// the planner. On by default since 19 Dec 2026.
    /// </summary>
    public bool GoalsInTextFields { get; init; } = true;
    /// <summary>
    /// routing.mode_follows_focus: true (the old way) makes a focused text field mean dictation mode and no
    /// field command mode. False (21 Dec 2026, understand.yaml): command mode from the start, whatever has
    /// focus; only "command mode" / "dictation mode" (and "default mode", back to command) change it, and the
    /// choice stays when focus moves.
    /// </summary>
    public bool ModeFollowsFocus { get; init; } = true;
    /// <summary>Verbs (one or more simplified words) that start a goal said in a text field.</summary>
    public IReadOnlySet<string> GoalVerbs { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "get rid of", "start over", "replace", "write", "jot down", "add", "make", "give", "put", "silence", "mute", "clear", "erase", "delete", "remove", "wipe", "undo", "work out", "calculate", "empty", "bring", "move", "copy", "paste" };
    /// <summary>What such a goal ends at besides an app: the text itself, the page, the screen, the sound.</summary>
    public IReadOnlySet<string> GoalObjects { get; init; } = new HashSet<string>(StringComparer.Ordinal)
        { "everything", "all of this", "all of it", "all this", "what i wrote", "what i typed", "the note", "my note", "this note", "the text", "the page", "blank page", "new page", "whole screen", "full screen", "at the end", "at the start", "instead of", "the sound", "the list", "shopping list" };
}

/// <summary>
/// understand.yaml matching (15 Dec 2026): tolerant command matching. A phrase said on its own that
/// is a command once small words are skipped and word forms made equal ("begin a bulleted list" =
/// "start bullet list") runs (layer 1); one that holds a command's words plus a few more asks
/// "Do that, or type it?" (layer 2).
/// </summary>
/// <summary>
/// Screen perception (Week 4, 16 Dec 2026): when the voice session reads a window with OCR, and how
/// much a fuzzy match on an OCR name counts against one on a UI Automation name.
/// </summary>
public sealed record PerceptionConfig
{
    /// <summary>Off: OCR never adds targets (as --no-ocr).</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>"click X" that fits nothing: read with OCR and try once more.</summary>
    public bool SecondChance { get; init; } = true;
    /// <summary>Fewer named clickable controls than this: OCR at the start of speech.</summary>
    public int SparseBelow { get; init; } = 8;
    /// <summary>At least this many unnamed clickable controls: OCR, to name them.</summary>
    public int UnnamedAtLeast { get; init; } = 3;
    /// <summary>Processes always read with OCR ("foo.exe").</summary>
    public IReadOnlySet<string> AlwaysFor { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>A match below 1.0 on OCR text is multiplied by this (an exact one is not).</summary>
    public double OcrFactor { get; init; } = 0.85;
    /// <summary>The same for an unnamed element OCR named.</summary>
    public double UiaOcrFactor { get; init; } = 0.95;
    /// <summary>An OCR read that takes longer is given up (the command goes on without it).</summary>
    public int TimeoutMs { get; init; } = 800;
    /// <summary>The same window read again within this many ms, with the same UI Automation controls, reuses the last read.</summary>
    public int CacheMs { get; init; } = 2000;

    /// <summary>The factor for a control's source ("ocr", "uia_ocr"); 1 for UI Automation's own.</summary>
    public double FactorFor(string? source) => source switch
    {
        "ocr" => OcrFactor,
        "uia_ocr" => UiaOcrFactor,
        _ => 1.0,
    };
}

public sealed record MatchingConfig
{
    public bool Enabled { get; init; }
    /// <summary>Words skipped on both sides ("a", "the", "please").</summary>
    public IReadOnlySet<string> GlueWords { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    /// <summary>Word -> its group's first word ("begin" -> "start", "bulleted" -> "bullet").</summary>
    public IReadOnlyDictionary<string, string> Canonical { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    /// <summary>Score lost per glue word skipped and per word swapped for an equivalent.</summary>
    public double GlueCost { get; init; } = 0.05;
    public double SwapCost { get; init; } = 0.05;
    /// <summary>A tolerant match runs at this score or above.</summary>
    public double Accept { get; init; } = 0.8;
    /// <summary>Only patterns with at least this many words (after glue words) match tolerantly: "the indent" stays text.</summary>
    public int MinWords { get; init; } = 2;
    /// <summary>Canonical words that may lead a whole command and are then skipped ("start a new paragraph").</summary>
    public IReadOnlySet<string> OptionalLeadWords { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    /// <summary>Layer 2: words beyond the command's own (not glue words) a near miss may have.</summary>
    public int NearMissExtraWords { get; init; } = 2;
    /// <summary>Layer 2: a near miss is at most routing.max_command_words + this many words.</summary>
    public int NearMissWordsOver { get; init; } = 2;
}

public sealed record DictationStyleRules(DictationStyle Default, AppSet Clean, AppSet Verbatim)
{
    /// <summary>What the apps that the file calls clean get: something else when the user chose so (24 Dec 2026).</summary>
    public DictationStyle CleanIs { get; init; } = DictationStyle.Clean;

    /// <summary>The same for those it calls verbatim.</summary>
    public DictationStyle VerbatimIs { get; init; } = DictationStyle.Verbatim;

    public DictationStyle Now(DictationStyle inTheFile) => inTheFile == DictationStyle.Clean ? CleanIs : VerbatimIs;
}

/// <param name="Tokens">The marker split into normalised words ("i mean" -> [i, mean]).</param>
public sealed record CorrectionMarker(IReadOnlyList<string> Tokens, double Conf);

/// <param name="Name">As the bar writes it ("YouTube"); spaces and capitals do not matter when it is said.</param>
/// <param name="Address">What is typed into the address bar.</param>
/// <param name="Search">The address its search words go after ("youtube.com/results?search_query="), or null.</param>
public sealed record Website(string Name, string Address, string? Search = null);

/// <summary>Everything in data/understand.yaml, validated.</summary>
public sealed record UnderstandConfig
{
    public required Thresholds Thresholds { get; init; }
    /// <summary>"literal" / "type": the rest of the utterance is always dictation.</summary>
    public required IReadOnlySet<string> EscapeWords { get; init; }
    /// <summary>"command": the rest of the utterance is always a command (kind none if it does not match).</summary>
    public required IReadOnlySet<string> ForceCommandWords { get; init; }
    /// <summary>A command phrase between internal gaps this long is split out of a dictated utterance.</summary>
    public required int CommandPauseMs { get; init; }
    /// <summary>
    /// 28 Dec 2026: the silence that ends a command while the talk key is held (Part 1's
    /// EndpointerOptions.HeldCommandPause). 0: the ordinary 300 ms, as before.
    /// </summary>
    public int HeldCommandPauseMs { get; init; } = 1200;
    /// <summary>The same for a command heard hands-free (EndpointerOptions.HandsFreeCommandPause). 0: the ordinary 300 ms, as before.</summary>
    public int HandsFreeCommandPauseMs { get; init; } = 700;
    /// <summary>The silence that ends a command that is clearly not finished, "open a new tab and" (EndpointerOptions.UnfinishedCommandPause). 0: no longer than any other.</summary>
    public int UnfinishedCommandPauseMs { get; init; } = 2500;
    /// <summary>"and" / "then": join chained commands in command mode (dropped).</summary>
    public IReadOnlySet<string> ChainConnectors { get; init; } = new HashSet<string>();
    /// <summary>Installed apps from Block 12's app index (simplified spoken names): the &lt;app&gt; slot accepts them too. Empty unless a host adds them.</summary>
    public IReadOnlySet<string> InstalledApps { get; init; } = new HashSet<string>();
    /// <summary>The most commands one utterance may chain; below 2 turns chaining off.</summary>
    public int MaxChainedCommands { get; init; }
    /// <summary>
    /// 29 Dec 2026: "open notepad, write a poem about rain and save it": an order of several that the app cannot read by itself is planned
    /// by the model alone, when its turn comes, on the screen as it is then. False: the model plans the whole sentence at once, as before.
    /// </summary>
    public bool AskPerOrder { get; init; }
    /// <summary>"please": skipped at the start of a command, like fillers.</summary>
    public required IReadOnlySet<string> PoliteWords { get; init; }
    /// <summary>"on" / "in" before the focused app's name at the end of a command.</summary>
    public required IReadOnlySet<string> AppSuffixPrepositions { get; init; }
    /// <summary>"the", optional between the preposition and the app's name.</summary>
    public required IReadOnlySet<string> AppSuffixArticles { get; init; }
    public required IReadOnlySet<string> DeicticWords { get; init; }
    /// <summary>
    /// App names the grammar's &lt;app&gt; slot accepts, simplified ("visual studio code"): known_apps
    /// plus the dictation_style apps. Any other name goes to block 6b, which may still name it.
    /// </summary>
    public required IReadOnlySet<string> KnownApps { get; init; }
    /// <summary>
    /// Other spoken names for an app (understand.yaml app_aliases, practice-run gap 6, 10 Dec 2026):
    /// simplified alias ("vs code") -> the name args.app gets ("Visual Studio Code"). The &lt;app&gt; slot
    /// accepts the aliases; they are not known_apps, so 6b's other-app guard does not see "code".
    /// </summary>
    public IReadOnlyDictionary<string, string> AppAliases { get; init; } = new Dictionary<string, string>();
    /// <summary>
    /// The app names that words which only sound like one may stand for: once it is known what is installed, a known app
    /// that is not there ("skype") is never what was meant (28 Dec 2026). The names of <see cref="AppAliases"/> are not in it.
    /// </summary>
    public IReadOnlySet<string> AppsHere() => InstalledApps.Count == 0 ? KnownApps
        : InstalledApps.Concat(KnownApps.Where(a => InstalledApps.Any(i => $" {i} ".Contains($" {a} ", StringComparison.Ordinal)))).ToHashSet(StringComparer.Ordinal);
    /// <summary>
    /// understand.yaml use_website_list (30 Dec 2026): whether <see cref="WebsiteList"/> counts. Off: the user wants no rules for single sites (17 Dec 2026).
    /// "Open youtube" is then the model's, and the site is found among the results of a search (<see cref="Assist.SitePages"/>).
    /// </summary>
    public bool UseWebsiteList { get; init; }

    /// <summary>understand.yaml websites (28 Dec 2026): what "open youtube" and "search amazon for a kettle" mean when no app of that name is installed.</summary>
    public IReadOnlyList<Website> WebsiteList { get; init; } = [];

    /// <summary>The websites known by name: none while <see cref="UseWebsiteList"/> is off.</summary>
    public IReadOnlyList<Website> Websites => UseWebsiteList ? WebsiteList : [];
    /// <summary>
    /// For Block 9, not Part 2: an invoke on a control whose name holds one of these (simplified)
    /// words or phrases always asks first ("send", "sign out").
    /// </summary>
    public IReadOnlySet<string> RiskWords { get; init; } = new HashSet<string>();
    public required int MaxRepeatWordLength { get; init; }
    public required int MaxFragmentLength { get; init; }
    public required DictationStyleRules DictationStyle { get; init; }
    public required IReadOnlySet<string> Fillers { get; init; }
    /// <summary>Real words that look like a stretched filler ("err" = "er" + r): never fillers.</summary>
    public IReadOnlySet<string> NotFillers { get; init; } = new HashSet<string>();
    public required bool ProtectNumbers { get; init; }
    public required bool ProtectProperNouns { get; init; }
    public required IReadOnlySet<string> Negations { get; init; }
    public required IReadOnlyList<CorrectionMarker> CorrectionMarkers { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlySet<string>> ClosedClasses { get; init; }
    /// <summary>Class membership by shape (digits, clock times), matched on <see cref="Text.TextNorm.ClassToken"/>.</summary>
    public required IReadOnlyDictionary<string, System.Text.RegularExpressions.Regex> ClosedClassPatterns { get; init; }
    /// <summary>Closed classes whose words get a capital letter in clean style (weekdays, months).</summary>
    public IReadOnlyList<string> CapitalizeClasses { get; init; } = [];
    /// <summary>Of those, words that are also ordinary words ("may"): capitalised only next to a number.</summary>
    public IReadOnlySet<string> CapitalizeOnlyNextToNumber { get; init; } = new HashSet<string>();
    public SlmConfig Slm { get; init; } = new();
    /// <summary>understand.yaml routing.</summary>
    public RoutingConfig Routing { get; init; } = new();
    /// <summary>Feedback experiment 1 (understand.yaml feedback:): used only with Assistant.Voice --feedback.</summary>
    public FeedbackConfig Feedback { get; init; } = new();
    /// <summary>Feedback round 3 (understand.yaml hotwords.extra): used only with Assistant.Voice --feedback --extra-hotwords.</summary>
    public IReadOnlyList<string> ExtraHotwords { get; init; } = [];
    /// <summary>understand.yaml matching (tolerant command matching); off when absent.</summary>
    public MatchingConfig Matching { get; init; } = new();
    /// <summary>understand.yaml perception (Week 4): when OCR runs and how much its names count.</summary>
    public PerceptionConfig Perception { get; init; } = new();
    /// <summary>understand.yaml act (Phase 1, 17 Dec 2026).</summary>
    public ActConfig Act { get; init; } = new();
    /// <summary>understand.yaml speech (23 Dec 2026).</summary>
    public SpeechConfig Speech { get; init; } = new();
    /// <summary>understand.yaml dictation (20 Dec 2026).</summary>
    public DictationConfig Dictation { get; init; } = new();
    /// <summary>understand.yaml chat (21 Dec 2026): answers and written text beside the commands.</summary>
    public ChatConfig Chat { get; init; } = new();
    public required string NumberedMarker { get; init; }
    public required string BulletMarker { get; init; }

    /// <summary>
    /// True if a simplified word is a filler, or a filler with letters held longer: "ummmm",
    /// "uhhh" and "hmmmm" count; "hm" (shorter than "hmm") and anything in <see cref="NotFillers"/> do not.
    /// </summary>
    public bool IsFiller(string simplified)
    {
        if (Fillers.Contains(simplified)) return true;
        if (NotFillers.Contains(simplified)) return false;
        var word = Runs(simplified);
        foreach (var filler in Fillers)
        {
            var f = Runs(filler);
            if (f.Count == word.Count && f.Zip(word).All(p => p.First.Letter == p.Second.Letter && p.Second.Length >= p.First.Length))
                return true;
        }
        return false;
    }

    /// <summary>"hmmm" -> [(h,1), (m,3)].</summary>
    private static List<(char Letter, int Length)> Runs(string s)
    {
        var runs = new List<(char Letter, int Length)>();
        foreach (var c in s)
        {
            if (runs.Count > 0 && runs[^1].Letter == c) runs[^1] = (c, runs[^1].Length + 1);
            else runs.Add((c, 1));
        }
        return runs;
    }
}

/// <summary>understand.yaml slm.planner (19 Dec 2026).</summary>
public enum PlannerVersion { V1, V2 }

/// <summary>understand.yaml slm.recent_commands (Phase 1, 17 Dec 2026).</summary>
public enum RecentCommandsMode
{
    /// <summary>Every request carries the last commands (before 17 Dec).</summary>
    Always,
    /// <summary>Only when the words point back ("again", "that", "undo", "the same"): the same words on the same screen then give the same prompt.</summary>
    WhenReferenced,
    Never,
}

/// <summary>
/// understand.yaml slm.sampling (Phase 1, 17 Dec 2026). Qwen3.5's model card suggests, for
/// non-thinking use, temperature 0.7, top_p 0.8, top_k 20, presence_penalty 1.5; the app has
/// used temperature 0 (greedy). Null: not sent, the server's own value.
/// </summary>
public sealed record SamplingConfig
{
    public double Temperature { get; init; }
    public double? TopP { get; init; }
    public int? TopK { get; init; }
    public double? PresencePenalty { get; init; }
    /// <summary>A fixed seed, for runs that sample (temperature above 0) yet should repeat.</summary>
    public int? Seed { get; init; }
}

/// <summary>understand.yaml speech (23 Dec 2026): switches for the speech recogniser, set on VoicePcOptions by the app.</summary>
public sealed record SpeechConfig
{
    /// <summary>A short clip is decoded with and without hotwords at the same time, not one after the other.</summary>
    public bool RecheckSideBySide { get; init; } = true;

    /// <summary>The recogniser, by its name in ModelCatalog (28 Dec 2026); null: Parakeet TDT v2.</summary>
    public string? Model { get; init; }
}

/// <summary>understand.yaml act (Phase 1, 17 Dec 2026): switches for Blocks 9 + 10, set on ActPlatform by the app.</summary>
public sealed record ActConfig
{
    /// <summary>press_keys is checked: the window in front, its title, the focused control and its value, and the clipboard are read before and after; a change marks the step checked.</summary>
    public bool CheckKeys { get; init; }

    /// <summary>23 Dec 2026: a small picture of the window before a click and after it. When nothing changed, the planner takes one more look and the ending says so.</summary>
    public bool CheckPicture { get; init; } = true;

    /// <summary>23 Dec 2026: after a step, the next one waits until the screen is still; false: a fixed 350 ms.</summary>
    public bool WaitUntilStill { get; init; } = true;

    /// <summary>23 Dec 2026: a plan that clicked a text field and then types does so only when that field has the cursor.</summary>
    public bool CheckField { get; init; } = true;

    /// <summary>23 Dec 2026: a plan's browser, Ctrl+T, words and Enter run as one step.</summary>
    public bool OneStepSearch { get; init; } = true;

    /// <summary>23 Dec 2026: "pause", or taking the mouse, keeps the rest of a plan for "continue"; false: it is dropped.</summary>
    public bool PausePlans { get; init; } = true;
}
