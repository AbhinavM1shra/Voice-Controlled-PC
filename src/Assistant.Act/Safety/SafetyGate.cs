using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Contracts;

namespace Assistant.Act.Safety;

/// <summary>What Block 9 decides for one intent.</summary>
public enum GateDecision
{
    /// <summary>Act now.</summary>
    Run,
    /// <summary>Ask the user first (status needs_confirm).</summary>
    Ask,
    /// <summary>Do nothing, silently (status dropped).</summary>
    Drop,
}

/// <summary>Why Block 9 asks first: confirm.ask's <c>args.reason</c>, and the act log's note.</summary>
public static class GateReasons
{
    /// <summary>A command between <see cref="SafetyOptions.AskAt"/> and the confidence its kind runs at, or marked <see cref="SafetyGate.AskFirstArg"/>.</summary>
    public const string Confidence = "confidence";
    /// <summary>close_window: unsaved work may go.</summary>
    public const string CloseWindow = "close_window";
    /// <summary>An invoke on a control named in <see cref="SafetyOptions.RiskWords"/> ("Send", "Delete").</summary>
    public const string RiskyControl = "risky_control";
    /// <summary>press_keys with a chord in <see cref="SafetyOptions.RiskKeys"/> (Alt+F4, Ctrl+Enter, Delete, ...). Added 2026-12-09.</summary>
    public const string RiskyKeys = "risky_keys";
    /// <summary>
    /// Words said in a text field that may be text or a command ("could you open the door to the
    /// garden"): Block 5 marks the intent <c>args.type_or_do</c>; the question is "Do that, or type it?"
    /// (a no leaves it; "type that" types the words). Added 2026-12-10, Phase 4.
    /// </summary>
    public const string TypeOrDo = "type_or_do";
    /// <summary>
    /// The words matched no phrase as heard and Block 5 took the valid phrase spelled closest
    /// ("make that world" -> "make that bold"): <c>args.near_heard</c>. Always asks. Added 2026-12-14.
    /// </summary>
    public const string NearCommand = "near_command";
    /// <summary>
    /// type_text of text the planner wrote itself (args.composed) that is longer than
    /// chat.compose_confirm_over_words: Understand marks it args.confirm_text, and the question is whether
    /// to type it. Added 2026-12-21 (talk and act).
    /// </summary>
    public const string WrittenText = "written_text";
    /// <summary>"Quit voice control": this program itself, and with it the microphone and the camera. Always asks. Added 2026-12-24.</summary>
    public const string QuitHost = "quit_host";
    /// <summary>Dropped: kind none.</summary>
    public const string KindNone = "kind_none";
    /// <summary>Dropped: below <see cref="SafetyOptions.AskAt"/>.</summary>
    public const string LowConfidence = "low_confidence";
}

/// <summary>Block 9's decision and why (null when it simply runs).</summary>
public sealed record GateVerdict(GateDecision Decision, string? Reason);

/// <summary>Block 9 thresholds and risk rules.</summary>
public sealed record SafetyOptions
{
    /// <summary>
    /// A command at or above this confidence runs, also when its target is only the nearest match to what was heard. 0.85 until 29 Dec 2026: between 0.75 and
    /// 0.85 the question was answered with yes 91 times and with no 12 times. What is risky asks at any confidence.
    /// </summary>
    public double RunAt { get; init; } = 0.75;

    /// <summary>The same for an app name that only sounds like what was said ("open nodepad"): it is a guess, so it has to be heard as clearly as before.</summary>
    public double RunSoundsLikeAt { get; init; } = 0.85;

    /// <summary>A command at or above this (and below the confidence it runs at) is asked about; below it, dropped.</summary>
    public double AskAt { get; init; } = 0.60;

    /// <summary>
    /// 28 Dec 2026: a command that matches a command phrase, its control or app named as heard
    /// (<see cref="SafetyGate.IsAsHeard"/>), runs at or above this. Below <see cref="RunAt"/> it was asked
    /// about, and since 13 Dec the answer to those questions was yes 34 times and no once.
    /// </summary>
    public double RunAsHeardAt { get; init; } = 0.60;

    /// <summary>
    /// 28 Dec 2026: a step of a plan (block 6b) runs at or above this. Abhinav's is 0.80 (29 times yes and 13 times no below it); on this
    /// branch it stays with <see cref="RunAt"/>, which the user chose on 29 Dec 2026.
    /// </summary>
    public double RunPlanStepsAt { get; init; } = 0.75;

    /// <summary>
    /// 28 Dec 2026: the same for a step that one word takes back (<see cref="SafetyGate.IsEasilyUndone"/>:
    /// scrolling, the volume, minimising): yes 12 times and no once.
    /// </summary>
    public double RunEasyPlanStepsAt { get; init; } = 0.60;

    /// <summary>False (default): dictation always runs, since typing can be undone. True: dictation gets the command bands.</summary>
    public bool GateDictation { get; init; }

    /// <summary>
    /// Words and phrases (understand.yaml <c>risk_words</c>): an invoke on a control whose name
    /// holds one as whole words always asks first. Empty by default: whoever builds the gate
    /// passes the list from understand.yaml.
    /// </summary>
    public IReadOnlyCollection<string> RiskWords { get; init; } = [];

    /// <summary>
    /// 15 Dec 2026 (soft speech): a command said on its own word for word (args.exact_phrase, see
    /// <see cref="SafetyGate.IsExactPhrase"/>) runs at or above this instead of <see cref="RunAt"/>.
    /// Whispered commands heard right came at 0.4-0.85. Was 0.50 until 28 Dec 2026: of the questions
    /// between 0.30 and 0.50, 9 were answered yes and none no.
    /// </summary>
    public double RunExactPhrasesAt { get; init; } = 0.30;

    /// <summary>
    /// An exact phrase at or above this (and below <see cref="RunExactPhrasesAt"/>) is asked about; below it, dropped. Part 2 has let it through before: one
    /// word from 0.30 (thresholds.exact_command_confident), more words from 0.10 since 28 Dec 2026 (near_phrase_min_confidence), where they were dropped.
    /// </summary>
    public double ExactAskAt { get; init; } = 0.10;

    /// <summary>An exact app name (open_app / switch_app) runs from AskAt up without asking (practice-run gap 5, 10 Dec).</summary>
    public bool RunExactAppNames { get; init; } = true;

    /// <summary>
    /// press_keys chords that always ask first (2026-12-09, review issue 5), as wire names joined
    /// by "+", modifiers first: they close, send or delete. Any chord whose key is delete counts too.
    /// </summary>
    public IReadOnlyCollection<string> RiskKeys { get; init; } =
    [
        "alt+f4", "ctrl+f4", "ctrl+w", "ctrl+q", "ctrl+enter", "alt+s", "ctrl+d", "ctrl+shift+w",
        "win+l", // 29 Dec 2026: it locks the PC now, and nobody can unlock it by voice
    ];
}

/// <summary>
/// Block 9: decides on the intent alone. Kind none is dropped, clarify runs (the executor asks
/// the question), dictation runs unless <see cref="SafetyOptions.GateDictation"/> is set.
/// Commands go by the confidence bands, except that a risky command never runs without a yes:
/// close_window, risky keys, and an invoke on a control named in the risk list ask first
/// at any confidence that would otherwise run. Below <see cref="SafetyOptions.AskAt"/> it is
/// dropped as before, unless Part 2 marked it <see cref="AskFirstArg"/>: then it is asked about.
/// </summary>
public sealed class SafetyGate
{
    // Confidences are rounded to a few decimals; this keeps 0.85 from reading as 0.8499999.
    private const double Epsilon = 1e-9;

    private readonly string[][] _riskPhrases;

    public SafetyGate(SafetyOptions? options = null)
    {
        Options = options ?? new SafetyOptions();
        _riskPhrases = Options.RiskWords.Select(Words).Where(w => w.Length > 0).ToArray();
    }

    public SafetyOptions Options { get; }

    public GateDecision Decide(Intent intent) => Judge(intent).Decision;

    public GateVerdict Judge(Intent intent)
    {
        switch (intent.Kind)
        {
            case IntentKind.None:
                return new(GateDecision.Drop, GateReasons.KindNone);
            case IntentKind.Clarify:
                return new(GateDecision.Run, null);
            case IntentKind.Dictation when !Options.GateDictation:
                return new(GateDecision.Run, null);
        }
        if (intent.Kind == IntentKind.Command && IsFlag(intent, AskFirstArg))
        {
            // 28 Dec 2026: said with the talk key held, but heard unsurely, or a plan with a step to be sure about.
            // "Stop" is never a question: it only cancels.
            return intent.Action == IntentAction.Stop ? new(GateDecision.Run, null) : new(GateDecision.Ask, RiskOf(intent) ?? GateReasons.Confidence);
        }
        if (intent.Kind == IntentKind.Command && IsExactPhrase(intent))
        {
            // 15 Dec 2026 (soft speech): lower bands for a command said word for word. A risky one
            // (close window, Send, Alt+F4) never runs without a yes, at any confidence.
            if (intent.Confidence < Options.ExactAskAt - Epsilon) return new(GateDecision.Drop, GateReasons.LowConfidence);
            if (RiskOf(intent) is { } exactRisk) return new(GateDecision.Ask, exactRisk);
            if (Options.RunExactAppNames && IsExactAppName(intent) && intent.Confidence >= Options.AskAt - Epsilon) return new(GateDecision.Run, null);
            return intent.Confidence >= Options.RunExactPhrasesAt - Epsilon
                ? new(GateDecision.Run, null)
                : new(GateDecision.Ask, GateReasons.Confidence);
        }
        // 28 Dec 2026: "press control s" at 0.38 was heard right and dropped. Its keys were said word for word, so it is asked about, and runs from RunAt as before.
        if (intent.Confidence < Options.AskAt - Epsilon && !(IsFlag(intent, ExactKeysArg) && !IsSlm(intent) && intent.Confidence >= Options.ExactAskAt - Epsilon))
            return new(GateDecision.Drop, GateReasons.LowConfidence);
        if (RiskOf(intent) is { } risk) return new(GateDecision.Ask, risk);
        if (Options.RunExactAppNames && IsExactAppName(intent)) return new(GateDecision.Run, null);
        return intent.Confidence >= RunsAt(intent) - Epsilon
            ? new(GateDecision.Run, null)
            : new(GateDecision.Ask, GateReasons.Confidence);
    }

    /// <summary>The confidence this intent runs at: by where it comes from and what it does (28 Dec 2026).</summary>
    private double RunsAt(Intent intent)
    {
        if (intent.Kind != IntentKind.Command) return Options.RunAt;
        if (IsFlag(intent, AsSaidArg)) return Options.RunAsHeardAt;
        if (IsSlm(intent)) return IsEasilyUndone(intent.Action) || IsWebPage(intent) ? Options.RunEasyPlanStepsAt : Options.RunPlanStepsAt;
        if (intent.Args["heard_app"] is not null) return Math.Max(Options.RunAt, Options.RunSoundsLikeAt);
        return IsAsHeard(intent) ? Options.RunAsHeardAt : Options.RunAt;
    }

    /// <summary>What it acts on was named as heard: not an app that only sounds alike, nor a control that was the nearest match.</summary>
    public static bool IsAsHeard(Intent intent) =>
        intent.Args["heard_app"] is null
        && !(intent.Args["match_score"] is JsonValue v && v.TryGetValue<double>(out var score) && score < 1 - Epsilon);

    /// <summary>Saying one more thing takes it back, and nothing was sent, typed or closed.</summary>
    public static bool IsEasilyUndone(IntentAction action) => action is IntentAction.Scroll or IntentAction.ScrollTo or IntentAction.Focus
        or IntentAction.SystemGet or IntentAction.SystemSet or IntentAction.ShowNumbers
        or IntentAction.MinimizeWindow or IntentAction.MaximizeWindow or IntentAction.RestoreWindow;

    /// <summary>A search or a website in the browser (<see cref="Handlers.WebSearch"/>): a tab to close again.</summary>
    public static bool IsWebPage(Intent intent) => intent.Action == IntentAction.Open && intent.Args[Handlers.WebSearch.Arg] is JsonValue;

    /// <summary>
    /// A later step of a 6b plan the user said yes to (issue 7): that yes, given with the rest of the
    /// plan read back, covers it. Below <see cref="SafetyOptions.AskAt"/> it is still dropped, unless
    /// the question was asked because of that (<see cref="AskFirstArg"/>).
    /// </summary>
    public GateVerdict JudgeApprovedStep(Intent intent)
    {
        if (intent.Kind != IntentKind.Command) return Judge(intent);
        if (intent.Confidence < Options.AskAt - Epsilon && !IsFlag(intent, AskFirstArg)) return new(GateDecision.Drop, GateReasons.LowConfidence);
        // 22 Dec 2026: the yes was to the plan as read out; a risky step a repair added since asks again.
        if (IsFlag(intent, AddedStepArg) && RiskOf(intent) is { } risk) return new(GateDecision.Ask, risk);
        return new(GateDecision.Run, null);
    }

    /// <summary>Why this command always asks first, or null: close_window, a risky control (invoke or click_number), or risky keys.</summary>
    public string? RiskOf(Intent intent)
    {
        if (intent.Kind != IntentKind.Command) return null;
        if (IsQuitHost(intent)) return GateReasons.QuitHost;
        if (HostSwitch(intent) is not null) return GateReasons.Confidence; // it is only made when the words were not clear
        if (IsTypeOrDo(intent)) return GateReasons.TypeOrDo;
        if (intent.Args[NearHeardArg] is not null) return GateReasons.NearCommand;
        if (intent.Action == IntentAction.TypeText && IsFlag(intent, ConfirmTextArg)) return GateReasons.WrittenText;
        if (intent.Action == IntentAction.CloseWindow) return GateReasons.CloseWindow;
        // A key a person pressed a button for (feedback panel's delete, 15 Dec 2026): the press is the yes.
        if (intent.Action == IntentAction.PressKeys && IsRiskyChord(intent) && intent.Source != IntentSource.Pointer) return GateReasons.RiskyKeys;
        if (intent.Action is IntentAction.Invoke or IntentAction.ClickNumber && intent.Target?.Name is { Length: > 0 } name && IsRisky(name)) return GateReasons.RiskyControl;
        // Vision lane (18 Dec 2026): a click or a drag started at a point (new actions), or a toggle pointed at
        // ("click this" on a toggle button), on a control named in the risk list. Spoken toggles are as before.
        if ((intent.Action is IntentAction.ClickPoint or IntentAction.PointerDown
             || (intent.Action == IntentAction.Toggle && intent.Source is IntentSource.SpeechPointer or IntentSource.VisionGesture))
            && intent.Target?.Name is { Length: > 0 } pointed && IsRisky(pointed)) return GateReasons.RiskyControl;
        return null;
    }

    /// <summary>
    /// open_app or switch_app naming an app exactly as Part 2 knows it (practice-run gap 5, 10 Dec
    /// 2026): no heard_app (which marks a sound-alike, "open nodepad"), not 6b's pick. Such a command
    /// runs from <see cref="SafetyOptions.AskAt"/> up instead of asking below <see cref="SafetyOptions.RunAt"/>:
    /// in the practice run every "open notepad" asked, and opening an app is easy to undo. Since 28 Dec
    /// <see cref="SafetyOptions.RunAsHeardAt"/> says the same of every command named as heard.
    /// </summary>
    public static bool IsExactAppName(Intent intent) =>
        intent is { Kind: IntentKind.Command, Action: IntentAction.OpenApp or IntentAction.SwitchApp }
        && intent.Args["app"] is JsonValue app && app.TryGetValue<string>(out var name) && name.Length > 0
        && intent.Args["heard_app"] is null
        && !(intent.Args["source"] is JsonValue source && source.TryGetValue<string>(out var s) && s == "slm");

    /// <summary>
    /// A command Part 2 marked args.exact_phrase (15 Dec 2026): said on its own as a command phrase
    /// word for word, its slot as heard. Not 6b's pick, not a type-or-do question, not a sound-alike app.
    /// </summary>
    public static bool IsExactPhrase(Intent intent) =>
        intent.Kind == IntentKind.Command
        && intent.Args[ExactPhraseArg] is JsonValue v && v.TryGetValue<bool>(out var exact) && exact
        && !IsSlm(intent) && !IsTypeOrDo(intent) && intent.Args["heard_app"] is null;

    /// <summary>The intent arg Part 2 sets on an exact phrase (CommandEngine.ExactPhraseArg).</summary>
    public const string ExactPhraseArg = "exact_phrase";

    /// <summary>The intent arg Part 2 sets on "press ..." said word for word (CommandEngine.ExactKeysArg).</summary>
    public const string ExactKeysArg = "exact_keys";

    /// <summary>Block 5 was unsure whether these words in a text field were text or a command (args.type_or_do).</summary>
    public static bool IsTypeOrDo(Intent intent) => intent.Args[TypeOrDoArg] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>The intent arg Block 5 sets for a near-command match: the words as heard.</summary>
    public const string NearHeardArg = "near_heard";

    /// <summary>The intent arg Block 5 sets when it is unsure: text or a command.</summary>
    public const string TypeOrDoArg = "type_or_do";

    /// <summary>The intent arg Understand sets on written text long enough to ask about first (SlmEscalation.ConfirmTextArg).</summary>
    public const string ConfirmTextArg = "confirm_text";

    /// <summary>The intent arg Part 2 sets on a command to ask about at any confidence, and not to drop (CommandEngine.AskFirstArg).</summary>
    public const string AskFirstArg = "ask_first";

    /// <summary>The intent arg Part 2 sets on a plan it read from the words themselves, without the model (SlmEscalation.AsSaidArg).</summary>
    public const string AsSaidArg = "as_said";

    /// <summary>The intent arg Understand sets on a step planned after the plan was read out (SlmEscalation.AddedArg).</summary>
    public const string AddedStepArg = "plan_added";

    /// <summary>The intent arg on a close_window that means the program all this runs in, whatever window is in front.</summary>
    public const string QuitHostArg = "quit_host";

    public static bool IsQuitHost(Intent intent) => intent.Action == IntentAction.CloseWindow && IsFlag(intent, QuitHostArg);

    /// <summary>The intent arg on a set_mode that turns something of the camera off: its name in gestures.yaml, "camera_off". It always asks.</summary>
    public const string HostSwitchArg = "host_switch";

    public static string? HostSwitch(Intent intent) =>
        intent.Action == IntentAction.SetMode && intent.Args[HostSwitchArg] is JsonValue v && v.TryGetValue<string>(out var command) && command.Length > 0 ? command : null;

    private static bool IsFlag(Intent intent, string arg) => intent.Args[arg] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Block 6b's pick (args.source "slm").</summary>
    public static bool IsSlm(Intent intent) => intent.Args["source"] is JsonValue source && source.TryGetValue<string>(out var s) && s == "slm";

    /// <summary>press_keys: the chord is in <see cref="SafetyOptions.RiskKeys"/>, or its key is delete.</summary>
    public bool IsRiskyChord(Intent intent)
    {
        if (intent.Args["keys"] is not JsonArray keys) return false;
        var names = keys.Select(k => k is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").ToList();
        return names.Contains("delete") || Options.RiskKeys.Contains(string.Join('+', names), StringComparer.Ordinal);
    }

    /// <summary>The name holds a risk word or phrase as whole words: "Send", "Delete all"; not "Sent Items".</summary>
    public bool IsRisky(string controlName)
    {
        var words = Words(controlName);
        return _riskPhrases.Any(phrase => Contains(words, phrase));
    }

    private static bool Contains(string[] words, string[] phrase)
    {
        for (var i = 0; i + phrase.Length <= words.Length; i++)
        {
            if (phrase.AsSpan().SequenceEqual(words.AsSpan(i, phrase.Length))) return true;
        }
        return false;
    }

    /// <summary>
    /// Lower-case words: anything but letters and digits separates them ("Send/Receive" is two),
    /// except apostrophes, which are dropped ("Don't Save" is "dont save"), as TextNorm does to the
    /// risk_words when understand.yaml is loaded.
    /// </summary>
    private static string[] Words(string text) =>
        Regex.Matches(text.ToLowerInvariant().Replace("'", "").Replace("’", ""), @"[\p{L}\p{Nd}]+").Select(m => m.Value).ToArray();
}
