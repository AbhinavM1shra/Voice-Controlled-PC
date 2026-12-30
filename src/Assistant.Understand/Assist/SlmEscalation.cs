using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// Block 6b. In command mode, when the grammar gives kind none for a reason worth a second
/// opinion, ask the SLM. The model proposes; this class decides: an answer becomes an intent
/// only if every action is in commands.yaml, every control is on screen, enabled and supports
/// the action, and the step count and confidence are in range. Anything else falls back to the
/// grammar's kind none with a reason. It never throws and never waits longer than timeout_ms.
/// </summary>
public sealed partial class SlmEscalation
{
    public const string ReasonInvalid = "slm_invalid";
    public const string ReasonUnavailable = "slm_unavailable";
    public const string ReasonNotACommand = "slm_not_a_command";
    /// <summary>
    /// 28 Dec 2026: nothing to run, and the user knows why: they said stop while it was worked out, or <see cref="ChatNotice"/>
    /// has told them. No hint on the bar, which would say that "stop" or "no" is not a command it knows.
    /// </summary>
    public const string ReasonTold = "slm_told";
    /// <summary>A valid plan, carried in args.steps: contract v1 has no kind "plan" yet.</summary>
    public const string ReasonPlanNeedsV2 = "slm_plan_needs_v2";
    /// <summary>The model picked something, but with confidence below slm.min_answer_confidence. Silent.</summary>
    public const string ReasonNotConfident = "slm_not_confident";
    /// <summary>The words name an app that is not the focused one ("click send on whatsapp" in Outlook): the pick would act on the wrong app.</summary>
    public const string ReasonOtherApp = "slm_other_app";

    private readonly SlmConfig _config;
    private readonly ILanguageAssist _assist;
    private readonly ActionCatalog _actions;
    private readonly SlmPrompt _prompt;
    private readonly IReadOnlySet<string> _knownApps;
    private readonly IReadOnlySet<string> _installed;
    /// <summary>routing.goal_verbs, each as its words.</summary>
    private readonly IReadOnlyList<string[]> _goalVerbs;
    /// <summary>routing.request_openers ("can you", "please"), allowed before a fast click's verb.</summary>
    private readonly IReadOnlySet<string> _requestOpeners;
    /// <summary>known_apps and the installed apps (Block 12's index), as the &lt;app&gt; slot takes them.</summary>
    private readonly IReadOnlySet<string> _appNames;
    private readonly SlmPlanner _planner;
    private readonly V2.ShortPlanner _short;
    private readonly WebWords _web;
    private readonly bool _knowsSites, _knowsLayout;
    private readonly PlainWords _plain;

    /// <summary>The short planner (slm.planner: v2), for the bench.</summary>
    public V2.ShortPlanner ShortPlanner => _short;
    /// <summary>understand.yaml chat (21 Dec 2026).</summary>
    private readonly ChatConfig _chat;
    /// <summary>The grammar's control matcher, for vision on demand's "does the click name a control" check.</summary>
    private readonly IControlMatcher _matcher;
    /// <summary>thresholds.held_ask_from: with the talk key held the model is asked from this confidence up.</summary>
    private readonly double _heldAskFrom;
    /// <summary>thresholds.hands_free_ask_from: hands-free it is asked too when the mean of the words is this high.</summary>
    private readonly double _handsFreeAskFrom;

    public SlmEscalation(UnderstandData data, ILanguageAssist assist, IControlMatcher? matcher = null)
    {
        _config = data.Config.Slm;
        _act = data.Config.Act;
        _assist = assist;
        _actions = new ActionCatalog(data.Commands);
        _prompt = new SlmPrompt(_actions, _config);
        _knownApps = data.Config.KnownApps;
        _installed = data.Config.InstalledApps;
        _goalVerbs = [.. data.Config.Routing.GoalVerbs.Select(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(v => v.Length > 0)];
        _requestOpeners = data.Config.Routing.RequestOpeners;
        _appNames = data.Config.InstalledApps.Count == 0
            ? data.Config.KnownApps
            : data.Config.KnownApps.Union(data.Config.InstalledApps).ToHashSet(StringComparer.Ordinal);
        var t = data.Config.Thresholds;
        _heldAskFrom = Math.Min(t.HeldAskFrom, _config.MinConfidence);
        _handsFreeAskFrom = t.HandsFreeAskFrom;
        _matcher = matcher ?? new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore, data.Config.Perception.FactorFor);
        _planner = new SlmPlanner(_config, _prompt, _matcher, t, data.Config.AppAliases)
        {
            Settings = data.Settings,
            IsKnownApp = _appNames.Contains,
            Retrieval = new Context.Retrieval(data.Settings, data.Config.KnownApps.Concat(data.Config.InstalledApps), data.Examples),
            WebEndings = data.Formatting.EmailTlds,
        };
        _web = new WebWords(data.Config.Websites, data.Config.KnownApps, _installed);
        _knowsSites = data.Config.Websites.Count > 0;
        _knowsLayout = data.Commands.Commands.Any(c => c.Action == IntentAction.Format);
        _plain = new PlainWords(data.Config.KnownApps, _installed, data.Config.AppAliases) { Settings = data.Settings };
        _chat = data.Config.Chat;
        _short = new V2.ShortPlanner(_config, data.Settings, data.ShortExamples, data.ShortApps, _appNames, _chat);
        _short.JustWrote = screen => LastWrittenIn(screen) is { } last ? string.Join(" ", last.Blocks.Select(b => b.Text)) : null;
    }

    public ILanguageAssist Assist => _assist;

    /// <summary>The planner itself, for tests that call Pin/Bind directly.</summary>
    public SlmPlanner PlannerForTests => _planner;

    /// <summary>Phase 3: the state line's "volume 20%, not muted, brightness 100%" (the host's capability registry, cached).</summary>
    public Func<string?>? SystemStatus
    {
        get => _planner.SystemStatus;
        set => _planner.SystemStatus = value;
    }

    public SlmPrompt Prompt => _prompt;

    /// <summary>Turned off by :slm off, or by slm.enabled: false.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Vision lane (18 Dec 2026): words never sent to the model when said alone, normalised as
    /// <see cref="TextNorm.Simplify"/> does: Assistant.Voice --gesture puts its own phrases here ("camera off",
    /// "click this"). Empty otherwise, so nothing changes without --gesture.
    /// </summary>
    public IReadOnlySet<string> ExcludedPhrases { get; set; } = new HashSet<string>();

    /// <summary>One line per call: what was asked, what came back, what was rejected and why.</summary>
    public event Action<string>? Log;

    /// <summary>Block 6b: each intent Part 2 did not send to the model, with <see cref="WhyNotEscalate"/>'s reason.</summary>
    public event Action<Intent, string>? NotAsked;

    internal void ReportNotAsked(Intent intent, string why) => NotAsked?.Invoke(intent, why);

    /// <summary><see cref="WhyNotEscalate"/>: the user has turned it off.</summary>
    public const string NotAskedOff = "6b is off (:slm off)";

    /// <summary><see cref="WhyNotEscalate"/>: it is on, and the model doesn't answer: it is still loading, has stopped, or is not on this PC.</summary>
    public const string NotAskedNoModel = "the model is not running";

    /// <summary><see cref="WhyNotEscalate"/> said that the words were heard too unclearly to be given to the model.</summary>
    public static bool WasUnclear(string notAsked) => notAsked.StartsWith("speech confidence ", StringComparison.Ordinal);

    /// <summary>
    /// 27 Dec 2026 (17 minutes with the switch off, and nobody noticed): clear words in command mode that the grammar doesn't know, which are what the model
    /// is there for. True also while it is off or not running, so that the user can be told what is missing.
    /// </summary>
    public bool IsForTheModel(ModeDecision decision, Intent? intent, SpeechResult speech) =>
        decision.Mode == Mode.Command && intent is { Kind: IntentKind.None } && intent.Args["reason"]?.GetValue<string>() is { } reason && _config.EscalateReasons.Contains(reason)
        && Score.AtLeast(SpeechConfidence(speech), _config.MinConfidence);

    /// <summary>
    /// The escalation rule. All of: command mode; the grammar gave kind none; its reason is in
    /// escalate_reasons (never not_valid_in_state); speech confidence at least min_confidence;
    /// not asleep; the model is available; and the pre-filter passes.
    /// </summary>
    public bool ShouldEscalate(ModeDecision decision, Intent? intent, SpeechResult speech, ScreenSnapshot screen, PipelineState state) =>
        WhyNotEscalate(decision, intent, speech, screen, state) is null;

    /// <summary>How <see cref="WhyNotEscalate"/> starts when the words were heard too unsurely; Block 11 says so on the bar.</summary>
    public const string NotAskedUnsure = "speech confidence";

    /// <summary>28 Dec 2026: words without an action word that the goal check took for no request: they ended with nothing in the log.</summary>
    public const string NotAskedNoGoal = "no action word and no on-screen control name in the words, and the goal check said no";

    /// <summary>
    /// Block 6b: why <see cref="ShouldEscalate"/> says no, in a few words (no words heard), or null
    /// when it says yes. The checks run in the same order, so the model's availability is only
    /// asked about when everything before it passed.
    /// </summary>
    public string? WhyNotEscalate(ModeDecision decision, Intent? intent, SpeechResult speech, ScreenSnapshot screen, PipelineState state)
    {
        if (!Enabled) return NotAskedOff;
        if (!_config.Enabled) return "6b is off (slm.enabled: false)";
        if (WhyNotHere(decision, intent, state) is { } here) return here;
        if (ExcludedPhrases.Count > 0 && ExcludedPhrases.Contains(TextNorm.Simplify(speech.Text))) return "a gesture phrase (--gesture): never sent to the model";
        var heardConfidence = SpeechConfidence(speech);
        // Talk and act (field log, 21 Dec 2026): hands-free questions came in at 0.23-0.51 and never reached the model.
        // A question-shaped sentence goes on from chat.question_min_confidence: an answer is only shown, and any
        // step planned from it carries the low confidence to Block 9, which asks first or drops it.
        if (ChatOn && IsForChat(TextNorm.Parts(Heard(intent!))) && Score.AtLeast(heardConfidence, _chat.QuestionMinConfidence)
            && !Score.AtLeast(heardConfidence, _config.MinConfidence))
        {
            if (!_assist.IsAvailable) return NotAskedNoModel;
            SlmRepairs.Hit($"chat: question-shaped words asked at speech confidence {heardConfidence.ToString("0.00", CultureInfo.InvariantCulture)}");
            return null;
        }
        // 28 Dec 2026: with the talk key held it is asked from thresholds.held_ask_from, and hands-free also with a few unsure words
        // among sure ones (hands_free_ask_from). Below slm.min_confidence Block 9 asks before the plan runs.
        if (TooUnsure(speech) is { } unsure) return unsure;
        if (!_assist.IsAvailable) return NotAskedNoModel;
        if (!PassesPreFilter(Heard(intent!), screen) && !OnlyAsGoal(Heard(intent!), screen)) return "no action word and no on-screen control name in the words";
        return null;
    }

    /// <summary>The model is there to plan what the grammar leaves over.</summary>
    public bool CanPlan => Enabled && _config.Enabled && UsesPlanner && _assist.IsAvailable;

    /// <summary>Why these words are nobody's but the grammar's: not a command, asleep, matched already, or not valid now.</summary>
    private string? WhyNotHere(ModeDecision decision, Intent? intent, PipelineState state)
    {
        if (decision.Mode != Mode.Command) return "dictation, not a command";
        if (state.Mode != RouterMode.Normal) return $"the router is in {state.Mode.ToString().ToLowerInvariant()} mode";
        if (intent is null) return "no intent";
        if (intent.Kind != IntentKind.None) return "the grammar matched";
        var reason = intent.Args["reason"]?.GetValue<string>();
        return reason is null || !_config.EscalateReasons.Contains(reason) ? $"grammar reason {reason ?? "(none)"} is not sent to the model" : null;
    }

    private string? TooUnsure(SpeechResult speech)
    {
        var heardConfidence = SpeechConfidence(speech);
        var held = speech.Activation == Activation.PushToTalk;
        var from = held ? _heldAskFrom : _config.MinConfidence;
        return Score.AtLeast(heardConfidence, from) || !held && Score.AtLeast(MeanConfidence(speech), _handsFreeAskFrom) ? null
            : $"{NotAskedUnsure} {heardConfidence.ToString("0.00", CultureInfo.InvariantCulture)} is below {(held ? "thresholds.held_ask_from" : "slm.min_confidence")} {from.ToString("0.00", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// How sure the words are, for block 6b: the speech confidence (its least sure word), except
    /// that in an utterance of at least slm.ignore_weakest_words + 2 words that many of the least
    /// sure words are skipped. Field run 10 Dec 2026: "switch to Word and go down a bit" was 0.29
    /// because of "Word" alone, every other word 0.94 or more. The model still hears every word,
    /// and Block 9 asks before any 6b pick runs.
    /// <para>28 Dec 2026: with the talk key held, below slm.min_confidence, the mean of the words when that is higher.
    /// Since 13 Dec the mean reached 0.60 in 98 of 100 commands that worked, and in 61 of 100 that were dropped.</para>
    /// </summary>
    public double SpeechConfidence(SpeechResult speech)
    {
        var sure = LeastSure(speech);
        return speech.Activation == Activation.PushToTalk && !Score.AtLeast(sure, _config.MinConfidence) ? Math.Max(sure, MeanConfidence(speech)) : sure;
    }

    /// <summary>
    /// The least sure word, the weakest skipped: what a plan runs on. 28 Dec 2026: the mean lets the model be asked, but of the
    /// plans that only the mean let run, half were wrong ("word shipples Visual Studio Code", 0.22 and 0.70, minimised it).
    /// </summary>
    private double LeastSure(SpeechResult speech)
    {
        var skip = _config.IgnoreWeakestWords;
        var confs = speech.Words.Select(w => w.Conf).OfType<double>().Order().ToList();
        if (confs.Count == 0 || confs.Count != speech.Words.Count || skip <= 0 || confs.Count < skip + 2) return speech.Confidence;
        return Math.Max(speech.Confidence, confs[skip]);
    }

    /// <summary>The mean confidence of an utterance's words, for the plans that may run on it (<see cref="DoesNoHarm"/>).</summary>
    private readonly ConcurrentDictionary<int, double> _means = new();

    /// <summary>The mean of the word confidences; the speech confidence when a word has none.</summary>
    private static double MeanConfidence(SpeechResult speech) =>
        speech.Words.Count > 0 && speech.Words.All(w => w.Conf is not null) ? Score.Round(speech.Words.Average(w => w.Conf!.Value)) : speech.Confidence;

    /// <summary>
    /// Worth asking only if the words contain an action word (click, open, send...), an app name
    /// (known_apps: "hop over to Word"), or a word close to a word of a control name on screen.
    /// "thanks for the update" has none of them.
    /// </summary>
    public bool PassesPreFilter(string heard, ScreenSnapshot screen)
    {
        var words = TextNorm.Parts(heard);
        if (words.Any(_config.ActionWords.Contains)) return true;
        // 19 Dec 2026 (goal bench: "silence everything" never reached the model): what starts with a goal verb,
        // which the router takes for a command even in a text field, is worth asking about too.
        if (_goalVerbs.Any(v => words.Count > v.Length && v.SequenceEqual(words.Take(v.Length), StringComparer.Ordinal))) return true;
        if (words.Count > 0 && V2.ShortPlanner.StepWords.Contains(words[0])) return true; // "stop playing", "screenshot please": starts with a step it can write
        if (ChatOn && IsForChat(words)) return true; // talk and act: "how are you", "computer tell me a joke"
        if (AsksToThinkMore(words) || Offered && Chat.ChatPrompts.YesOrNo(words) is not null) return true; // "think more", or yes to the offer
        if (_config.PrefilterMinWords > 0 && words.Count >= _config.PrefilterMinWords) return true; // a whole sentence: the planner decides
        if (_knownApps.Any(app => ContainsPhrase(words, app.Split(' ')))) return true;
        var controlWords = screen.Controls.Where(c => c.Enabled)
            .SelectMany(c => TextNorm.Parts(c.Name)).Where(w => w.Length >= 3).Distinct().ToList();
        return words.Where(w => w.Length >= 3).Any(w =>
            controlWords.Any(c => Score.AtLeast(LevenshteinControlMatcher.Similarity(w, c), _config.ControlWordSimilarity)));
    }

    /// <summary>
    /// Ask, validate, map. Returns the intent to send instead of <paramref name="grammar"/>.
    /// On a screen with controls, first the commands without a control alone (a short menu,
    /// <see cref="SlmAsk.PickCommand"/>): a pick there at slm.min_answer_confidence or more is
    /// used. Anything else (0, unsure, not a number) asks again with the full menu, controls
    /// included (<see cref="SlmAsk.Pick"/>). One token each; a further short request only when
    /// the picked item needs an app name. An amount comes from the words heard, not from the
    /// model. All requests together get at most slm.timeout_ms.
    /// <para>
    /// Why two (Block 6b, measured 2026-12-09 on real screens, OVMS GPU): with 50 controls the
    /// menu holds 110-130 items and Phi-4-mini is rarely sure of a plain command ("move down a
    /// little" scroll down p 0.42-0.83, "make the window smaller" and "close this window" not
    /// picked at all). On the commands alone (10-25 items) it got 0.97-1.00 for those, and still
    /// answered 0 for talk ("close the deal by friday", "i will send it tomorrow": 0 at p 0.93).
    /// The full menu's first items are the same commands with the same numbers
    /// (<see cref="SlmPrompt.Menu"/>), so the prewarmed full menu also covers the short one.
    /// </para>
    /// </summary>
    public async Task<Intent> EscalateAsync(Intent grammar, ModeDecision decision, SpeechResult speech, ScreenSnapshot screen,
        PipelineState state, IClock clock, CancellationToken ct = default)
    {
        var heard = Heard(grammar);
        var reason = grammar.Args["reason"]!.GetValue<string>();
        var menu = _prompt.Menu(screen);
        var commandCount = menu.TakeWhile(i => i.Control is null).Count();
        var watch = Stopwatch.StartNew();
        var model = _assist.Model;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_config.TimeoutMs);

        SlmReply? reply;
        var note = ""; // for the log: which menu the answer came from
        try
        {
            reply = null;
            if (commandCount > 0 && commandCount < menu.Count)
            {
                var commands = menu.Take(commandCount).ToList();
                var first = await AskAsync(new SlmRequest(_prompt.System, _prompt.User(heard, commands, screen, state), 1, heard, reason, commands, SlmAsk.PickCommand),
                    watch, timeout.Token, ct).ConfigureAwait(false);
                if (first is not null && SlmText.MenuNumber(first.Text) is { } n && n >= 1 && n <= commandCount
                    && (first.Probability ?? 1.0) >= _config.MinAnswerConfidence)
                {
                    reply = first;
                    note = $" (from the {commandCount} commands alone)";
                }
                else
                {
                    note = first is null ? " (the commands alone: no answer)"
                        : $" (the commands alone: \"{first.Text}\"{(first.Probability is { } fp ? string.Create(CultureInfo.InvariantCulture, $" p {fp:0.00}") : "")})";
                }
            }
            reply ??= await AskAsync(new SlmRequest(_prompt.System, _prompt.User(heard, menu, screen, state), 1, heard, reason, menu),
                watch, timeout.Token, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            return Unavailable(e);
        }
        if (reply is null)
        {
            Log?.Invoke($"slm: \"{heard}\" -> no answer after {watch.ElapsedMilliseconds} ms{note}");
            return Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, model, null, clock);
        }
        if (reply.Model.Length > 0) model = reply.Model;

        var said = $"\"{reply.Text}\"" + (reply.Probability is { } pr ? string.Create(CultureInfo.InvariantCulture, $" p {pr:0.00}") : reply.ConfidenceUnknown ? " p unknown" : "");
        if (SlmText.MenuNumber(reply.Text) is not { } number)
        {
            Log?.Invoke($"slm: \"{heard}\" -> rejected (not a menu number): {said}{note}");
            return Fallback(grammar, ReasonInvalid, watch.ElapsedMilliseconds, model, $"answer {said} is not a menu number", clock, "not_a_menu_number");
        }
        var item = number >= 1 && number <= menu.Count ? menu[number - 1] : null;
        said += item is null ? "" : $" = {item.Label}";
        if (number == 0)
        {
            Log?.Invoke($"slm: \"{heard}\" -> not a command ({said}) in {watch.ElapsedMilliseconds} ms{note}");
            return Fallback(grammar, ReasonNotACommand, watch.ElapsedMilliseconds, model, null, clock);
        }
        // Runtimes that never report token probabilities: every pick counts as sure. An answer
        // whose probabilities were refused counts as unknown: below sure, so Block 9 asks.
        var confidence = reply.ConfidenceUnknown ? UnknownAnswerConfidence : reply.Probability ?? 1.0;
        if (confidence < _config.MinAnswerConfidence)
        {
            Log?.Invoke($"slm: \"{heard}\" -> not sure enough ({said}) in {watch.ElapsedMilliseconds} ms{note}");
            return Fallback(grammar, ReasonNotConfident, watch.ElapsedMilliseconds, model, null, clock);
        }

        string? app = null;
        if (item is { Spec.TakesApp: true } && AppFromWords(heard) is { } named)
        {
            app = named; // the words name one app: no second question
            said += $", app \"{app}\" (from the words)";
        }
        else if (item is { Spec.TakesApp: true })
        {
            try
            {
                var appReply = await AskAsync(new SlmRequest(_prompt.AppSystem, _prompt.AppUser(heard), AppNameTokens, heard, reason, menu, SlmAsk.AppName),
                    watch, timeout.Token, ct).ConfigureAwait(false);
                var answered = appReply is null ? null : SlmText.AppName(appReply.Text);
                app = answered is null ? null : CleanAppName(answered, heard);
                said += $", app {(app is null ? "(none)" : $"\"{app}\"")}" + (app != answered ? $" (the model said \"{answered}\")" : "");
            }
            catch (Exception e)
            {
                return Unavailable(e);
            }
        }
        var amount = item is { Spec.TakesAmount: true } ? NumberIn(heard) : null;

        var latency = watch.ElapsedMilliseconds;
        var answer = new SlmAnswer("command", [number], app, amount, confidence);
        var response = Translate(answer, menu, out var problem);
        problem ??= Validate(response!, screen); // the menu only holds valid choices; check anyway
        if (problem is not null)
        {
            Log?.Invoke($"slm: \"{heard}\" -> rejected ({problem}): {said}{note}");
            return Fallback(grammar, ReasonInvalid, latency, model, problem, clock, "invalid_pick");
        }
        if (OtherApp(heard, screen, response!) is { } other)
        {
            Log?.Invoke($"slm: \"{heard}\" -> rejected (names {other}, not the focused app): {said}{note}");
            return Fallback(grammar, ReasonOtherApp, latency, model, $"the words name {other}, not {screen.FocusedApp.Name}", clock);
        }
        Log?.Invoke($"slm: \"{heard}\" -> {said} in {latency} ms{note}");
        return Map(response! with { Model = model }, grammar, speech, screen, latency, clock);

        Intent Unavailable(Exception e)
        {
            var what = e is TimeoutException or OperationCanceledException or HttpRequestException
                ? $"no answer ({e.GetType().Name})"
                : $"runtime error {e.GetType().Name}: {e.Message}";
            Log?.Invoke($"slm: \"{heard}\" -> {what} after {watch.ElapsedMilliseconds} ms{note}");
            return Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, model, null, clock);
        }
    }

    /// <summary>
    /// The answer confidence of a pick whose token probabilities were refused: not sure, but above
    /// slm.min_answer_confidence, so with clear speech (0.8 and up) the intent lands between Block 9's
    /// ask (0.60) and act (0.85) thresholds and is asked about, neither run silently nor dropped.
    /// </summary>
    public const double UnknownAnswerConfidence = 0.75;

    /// <summary>Enough for a multi-word app name ("Visual Studio Code").</summary>
    private const int AppNameTokens = 8;

    // ---- The app name -----------------------------------------------------------------------

    /// <summary>
    /// The one app the words name, from known_apps and the installed apps, as the &lt;app&gt;
    /// slot writes it: "please open google chrome for me" -> "google chrome". Null when they name
    /// none, or two different apps ("move this from chrome to edge"): then the model is asked.
    /// <para>
    /// Block 6b, 2026-12-10: the fine-tuned Phi-4-mini (int4 on the iGPU) often ran on past the
    /// name: "ChromeChristine", "TeamsTEAM", "Outlook-lookahead" (8 of 48 exact on the validation
    /// set; 92% in Colab before the int4 export). The other-app guard then rejected every
    /// "open"/"switch" pick, because the name no longer matched the app the words named. A name
    /// the words already hold needs no model.
    /// </para>
    /// </summary>
    public string? AppFromWords(string heard)
    {
        var words = TextNorm.Parts(heard);
        string? found = null;
        foreach (var app in _appNames.OrderByDescending(a => a.Length).ThenBy(a => a, StringComparer.Ordinal))
        {
            var parts = app.Split(' ');
            if (!ContainsPhrase(words, parts)) continue;
            if (found is null) found = app;
            // "google chrome" then "chrome", "microsoft teams" then "teams": one app, said once.
            else if (!ContainsPhrase(found.Split(' '), parts) && !SameApp(found, app)) return null;
        }
        // "notepad plus" is the start of "notepad plus plus", not Notepad: the model names that one.
        return found is not null && StartsALongerName(words, found) ? null : found;
    }

    /// <summary>The app's words and the next word heard begin a longer app name.</summary>
    private bool StartsALongerName(IReadOnlyList<string> words, string app)
    {
        var parts = app.Split(' ');
        for (var i = 0; i + parts.Length < words.Count; i++)
        {
            var match = true;
            for (var k = 0; k < parts.Length && match; k++) match = words[i + k] == parts[k];
            if (!match) continue;
            var longer = app + " " + words[i + parts.Length];
            return _appNames.Any(a => a == longer || a.StartsWith(longer + " ", StringComparison.Ordinal));
        }
        return false;
    }

    /// <summary>
    /// The model's app name cut back to the longest start of it the words or an app name back up:
    /// "ChromeChristine" for "please open google chrome" -> "Chrome", "Outlook-lookahead" ->
    /// "Outlook". Unchanged when the whole name is backed up ("Notepad++" for "notepad plus",
    /// "Microsoft Store"), or when no start of it is ("PowerPoint" for "ppt").
    /// </summary>
    public string CleanAppName(string answer, string heard)
    {
        var squashed = Squash(answer);
        if (squashed.Length == 0) return answer;
        var backed = new HashSet<string>(_appNames.Select(Squash), StringComparer.Ordinal);
        var words = TextNorm.Parts(heard);
        for (var i = 0; i < words.Count; i++)
        {
            for (var j = i + 1; j <= words.Count; j++) backed.Add(string.Concat(words.Skip(i).Take(j - i)));
        }
        if (backed.Contains(squashed)) return answer;
        var keep = backed
            .Where(b => b.Length >= MinAppNameLetters && b.Length < squashed.Length && squashed.StartsWith(b, StringComparison.Ordinal))
            .Select(b => b.Length)
            .DefaultIfEmpty(0)
            .Max();
        if (keep == 0) return answer;
        var end = 0;
        for (var letters = 0; letters < keep; end++)
        {
            if (char.IsLetterOrDigit(answer[end])) letters++;
        }
        return answer[..end];
    }

    /// <summary>"ms", "to": too short to cut a name back to.</summary>
    private const int MinAppNameLetters = 3;

    /// <summary>"Notepad++" -> "notepad", "Outlook-lookahead" -> "outlooklookahead".</summary>
    private static string Squash(string text) => new([.. text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>One request, within what is left of slm.timeout_ms.</summary>
    private async Task<SlmReply?> AskAsync(SlmRequest request, Stopwatch watch, CancellationToken timeout, CancellationToken ct)
    {
        var left = _config.TimeoutMs - watch.ElapsedMilliseconds;
        if (left <= 0) throw new TimeoutException();
        return await _assist.CompleteAsync(request, timeout).WaitAsync(TimeSpan.FromMilliseconds(left), ct).ConfigureAwait(false);
    }

    /// <summary>The first number in the words, said as digits or words ("go down five" -> 5), or null.</summary>
    private static int? NumberIn(string heard) =>
        NumberWords.ToDigits(TextNorm.Simplify(heard)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => int.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : (int?)null)
            .FirstOrDefault(n => n is not null);

    // ---- The planner, or the menu ------------------------------------------------------------------

    /// <summary>The planner: its prompt, step tools and how a step is bound.</summary>
    public SlmPlanner Planner => _planner;

    /// <summary>A plan's args: the first step's intent_id, this step's number (1-based) and the count. Block 9 asks once for the plan.</summary>
    public const string PlanIdArg = "plan_id";
    public const string PlanStepArg = "plan_step";
    public const string PlanStepsArg = "plan_steps";

    /// <summary>
    /// Block 6b: the intents to send instead of <paramref name="grammar"/>. With the planner, the plan's
    /// first step (the rest are queued, see <see cref="NextAsync"/>). With the menu (the server has no
    /// tool model, or refused tools) one intent.
    /// </summary>
    /// <param name="offer">Whether "Should I think more about it?" is asked when nothing comes of it; not when the caller asks something else then. Asked only then. Null: yes.</param>
    public async Task<IReadOnlyList<Intent>> EscalateAllAsync(Intent grammar, ModeDecision decision, SpeechResult speech, ScreenSnapshot screen,
        PipelineState state, IClock clock, CancellationToken ct = default, Func<bool>? offer = null)
    {
        if (SpokenAddress.Restore(Heard(grammar), speech.Text, _planner.WebEndings) is var withAddresses && withAddresses != Heard(grammar))
        {
            var args = (JsonObject)grammar.Args.DeepClone();
            args["heard"] = withAddresses;
            grammar = grammar with { Args = args };
        }
        if (UsesPlanner)
        {
            // Talk and act (21 Dec 2026): hands-free answers need the address word or a recent answer.
            if (_handsFree.Count > 64) _handsFree.Clear();
            if (speech.Activation == Activation.HandsFree) _handsFree[grammar.UtteranceId] = StartsWithAddress(TextNorm.Parts(speech.Text));
            else _handsFree.TryRemove(grammar.UtteranceId, out _);
            // 17 Dec 2026 (field log): planning had no overall limit (28 s seen: OCR, a plan, a second
            // plan with the image, an aim), and an exception anywhere in it left the utterance with
            // nothing done, no log line and nothing on the bar. Now both end in a kind none with
            // slm_unavailable, which the session logs and shows.
            // "Think more" (21 Dec 2026), or yes to "Should I think more?": the last thing said, with thinking on.
            if (AnswersThinkOffer(speech) || AsksToThinkMore(TextNorm.Parts(TextNorm.Simplify(Heard(grammar)))))
                return await ThinkMoreAsync(grammar, speech, screen, state, clock, ct).ConfigureAwait(false);
            // slm.goal_lane: words the pre-filter would have held back go on only when they are a goal.
            if (OnlyAsGoal(Heard(grammar), screen) && !await IsGoalAsync(Heard(grammar), null, ct).ConfigureAwait(false))
            {
                ReportNotAsked(grammar, NotAskedNoGoal);
                return [grammar];
            }
            _offer = null; // anything else said: the offer is gone
            var sure = LeastSure(speech);
            if (_means.Count > 64) _means.Clear();
            _means[grammar.UtteranceId] = MeanConfidence(speech);
            if (ChatOn) Asking(Heard(grammar), grammar.UtteranceId, sure, screen);
            var watch = Stopwatch.StartNew();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(_config.PlanBudgetMs);
            using var stop = new CancellationTokenSource(); // ended by StopPlanning
            using var linked = stop.Token.Register(budget.Cancel);
            Planning(stop);
            try
            {
                if (await PlanAsync(grammar, sure, screen, state, clock, budget.Token).ConfigureAwait(false) is { } planned)
                {
                    if (stop.IsCancellationRequested)
                    {
                        foreach (var intent in planned) Forget(intent.IntentId);
                        return [Fallback(grammar, ReasonTold, watch.ElapsedMilliseconds, _assist.Model, null, clock)];
                    }
                    if (planned is [var only]) AnswerInstead(only, Heard(grammar), screen);
                    if (offer?.Invoke() ?? true) OfferAfter(planned, Heard(grammar), grammar.UtteranceId);
                    return planned;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                if (stop.IsCancellationRequested) return [Fallback(grammar, ReasonTold, watch.ElapsedMilliseconds, _assist.Model, null, clock)];
                var timedOut = e is OperationCanceledException or TimeoutException;
                var why = timedOut ? $"over slm.plan_budget_ms {_config.PlanBudgetMs}" : $"runtime error {e.GetType().Name}: {e.Message}";
                Log?.Invoke($"slm plan: \"{Heard(grammar)}\" -> gave up after {watch.ElapsedMilliseconds} ms ({why})");
                var none = Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, _assist.Model, why, clock);
                none.Args[RejectedKindArg] = timedOut ? RejectedKind.Timeout : RejectedKind.Error;
                if (offer?.Invoke() ?? true) OfferAfter([none], Heard(grammar), grammar.UtteranceId);
                return [none];
            }
            finally
            {
                Planning(null);
            }
        }
        return [await EscalateAsync(grammar, decision, speech, screen, state, clock, ct).ConfigureAwait(false)];
    }

    /// <summary>
    /// 17 Dec 2026: why block 6b gave nothing to run, as one word for the voice log (no words heard,
    /// no model text): the log had only slm_invalid or slm_unavailable, never which check failed.
    /// </summary>
    public const string RejectedKindArg = "slm_rejected_kind";

    /// <summary>The values of <see cref="RejectedKindArg"/>.</summary>
    public static class RejectedKind
    {
        /// <summary>No answer in time (first call, or the utterance's plan budget).</summary>
        public const string Timeout = "timeout";
        /// <summary>An exception while planning.</summary>
        public const string Error = "error";
        /// <summary>A call the planner cannot read (unknown tool, missing or bad arguments).</summary>
        public const string BadCall = "bad_call";
        /// <summary>Every step was taken out as never asked for (text never said, a window step with no cue).</summary>
        public const string NotSaid = "not_said";
        /// <summary>A numbered mark or point the image does not have.</summary>
        public const string NotSeen = "not_seen";
        /// <summary>Step 1 names a control that is not on screen.</summary>
        public const string NotOnScreen = "not_on_screen";
        /// <summary>More steps than slm.max_plan_steps.</summary>
        public const string TooLong = "too_long";
        /// <summary>The answer ran out of room before one whole step.</summary>
        public const string CutOff = "cut_off";
        /// <summary>ui_find found nothing to plan with.</summary>
        public const string FoundNothing = "found_nothing";
    }

    private static string Short(string text)
    {
        var one = text.ReplaceLineEndings(" ").Trim();
        return one.Length <= 60 ? one : one[..60] + "...";
    }

    // ---- Prewarm: the server reads the menu before anyone speaks ------------------------------

    private string? _prewarmed;

    /// <summary>
    /// Sends the prompt up to the end of the menu, with a one-token answer that is thrown away,
    /// so the server has read it before the next utterance needs it: a screen it has not seen
    /// costs 0.2-0.7 s to read (more controls, longer), one it has read about 40 ms. Called when
    /// a screen snapshot arrives and when speech starts (speech.partial: nothing is acted on).
    /// Only in command mode, only once per distinct menu, errors ignored. Callers need not wait:
    /// the task is returned for the bench and tests.
    /// </summary>
    public Task Prewarm(ScreenSnapshot screen, PipelineState state)
    {
        if (!Enabled || !_config.Enabled || !_assist.IsAvailable || state.Mode != RouterMode.Normal) return Task.CompletedTask;
        if (state.ListeningMode(screen) != Mode.Command) return Task.CompletedTask;
        if (UsesPlanner && _config.Planner == PlannerVersion.V2)
        {
            // Once, so the model is loaded and compiled. A short prompt is read in half a second, and the server
            // reuses only long ones (measured 19 Dec 2026), so a request per screen would only be in the way.
            if (_prewarmed is not null || _assist.IsWarm) return Task.CompletedTask;
            _prewarmed = "v2";
            var warm = ShortRequest("hello there", screen, state) with { Prewarm = true, MaxTokens = 1 };
            return Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await _assist.CallToolsAsync(warm, cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Only a speed-up.
                }
            });
        }
        if (UsesPlanner)
        {
            // The same step tools on every screen, the screen part as the prefix.
            var planPart = _planner.ScreenPart(screen);
            if (planPart == _prewarmed) return Task.CompletedTask;
            _prewarmed = planPart;
            // Vision on demand: the tools a text-only request sends (with look), so the prefix fits it.
            var planRequest = new SlmToolRequest(_planner.System, planPart, TextTools(), 1, "", Prewarm: true);
            return Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await _assist.CallToolsAsync(planRequest, cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Only a speed-up.
                }
            });
        }
        var menu = _prompt.Menu(screen);
        var part = _prompt.ScreenPart(menu, screen);
        if (part == _prewarmed) return Task.CompletedTask;
        _prewarmed = part;
        var request = new SlmRequest(_prompt.System, part, 1, "", "", menu, SlmAsk.Prewarm);
        return Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await _assist.CompleteAsync(request, cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Only a speed-up: a failure just means the next real request reads the menu itself.
            }
        });
    }

    // ---- From menu numbers to actions and controls ------------------------------------------

    /// <summary>
    /// The picks as steps (command, plan) or options (clarify). Null with the problem when a pick
    /// is not on the menu, the count does not fit the result, an &lt;app&gt; item has no app, or a
    /// clarify option has no control to ask about.
    /// </summary>
    public SlmResponse? Translate(SlmAnswer answer, IReadOnlyList<MenuItem> menu, out string? problem)
    {
        problem = null;
        foreach (var n in answer.Picks.Where(n => n < 1 || n > menu.Count)) { problem = $"pick {n} is not on the menu"; return null; }
        if (answer.Picks.Distinct().Count() != answer.Picks.Count) { problem = "the same pick twice"; return null; }
        var items = answer.Picks.Select(n => menu[n - 1]).ToList();
        switch (answer.Result)
        {
            case "command" when items.Count != 1:
                problem = $"command with {items.Count} picks";
                return null;
            case "plan" when items.Count < 2 || items.Count > _config.MaxSteps:
                problem = $"plan with {items.Count} pick(s)";
                return null;
            case "clarify":
                if (items.Count < 2) { problem = "clarify with fewer than 2 picks"; return null; }
                if (items.Any(i => i.Control is null)) { problem = "clarify between items without a control"; return null; }
                if (items.Select(i => i.Control!.Id).Distinct().Count() != items.Count) { problem = "clarify between two actions on one control"; return null; }
                var question = $"Did you mean {string.Join(", or ", items.Select(i => i.Label))}?";
                return new SlmResponse("clarify", [], question, [.. items.Select(i => new SlmOption(i.Control!.Id, i.Control.Name))], answer.Confidence);
            case "command" or "plan":
                break;
            default:
                problem = $"unknown result \"{answer.Result}\"";
                return null;
        }

        var steps = new List<SlmStep>();
        foreach (var item in items)
        {
            var args = (JsonObject)item.Command.Args.DeepClone();
            if (item.Spec.TakesApp)
            {
                if (string.IsNullOrWhiteSpace(answer.App)) { problem = $"\"{item.Label}\" without an app name"; return null; }
                args["app"] = answer.App.Trim();
            }
            // A number only where the command can take one; out of range, the command runs without it.
            if (item.Spec.TakesAmount && answer.Amount is >= 1 and <= 999) args["amount"] = answer.Amount.Value;
            steps.Add(new SlmStep(item.Spec.Wire, item.Control?.Id, args));
        }
        return new SlmResponse(answer.Result, steps, null, [], answer.Confidence);
    }

    // ---- Validation: the model can never invent an action or a control --------------------

    /// <summary>Null if the answer may become an intent, else what is wrong with it.</summary>
    public string? Validate(SlmResponse answer, ScreenSnapshot screen)
    {
        var cap = _config.MaxSteps;
        if (answer.Confidence is < 0 or > 1 || double.IsNaN(answer.Confidence)) return string.Create(CultureInfo.InvariantCulture, $"confidence {answer.Confidence} is not 0 to 1");
        if (answer.Steps.Count > cap) return $"{answer.Steps.Count} steps, more than {cap}";
        switch (answer.Result)
        {
            case "command" when answer.Steps.Count != 1:
                return $"command with {answer.Steps.Count} steps";
            case "plan" when answer.Steps.Count < 2:
                return $"plan with {answer.Steps.Count} step(s)";
            case "clarify":
                if (answer.Steps.Count > 0) return "clarify with steps";
                if (string.IsNullOrWhiteSpace(answer.Question)) return "clarify without a question";
                if (answer.Options.Count < 2) return "clarify with fewer than 2 options";
                foreach (var o in answer.Options)
                {
                    if (Usable(o.ControlId, screen) is null) return $"option {o.ControlId} is not an enabled control on screen";
                }
                return null;
            case "not_a_command":
                return answer.Steps.Count > 0 ? "not_a_command with steps" : null;
            case "command" or "plan":
                break;
            default:
                return $"unknown result \"{answer.Result}\"";
        }

        var offScreen = false; // after switch_app / open_app the next window is not in this snapshot
        foreach (var step in answer.Steps)
        {
            if (_actions.Find(step.Action) is not { } spec) return $"action \"{step.Action}\" is not in commands.yaml";
            if (!offScreen && !spec.IsValidIn(screen.ListState)) return $"{step.Action} is not valid in list state {ContractEnum.ToWire(screen.ListState)}";

            var hasId = !string.IsNullOrEmpty(step.ControlId);
            if (spec.Control == ControlUse.Forbidden && (hasId || !string.IsNullOrEmpty(step.ControlName))) return $"{step.Action} takes no control";
            if (hasId)
            {
                if (offScreen) return $"{step.Action}: control {step.ControlId} is from the old window";
                if (Usable(step.ControlId!, screen) is not { } control) return $"control {step.ControlId} is not an enabled control on screen";
                if (spec.RequiredPattern is { } p && !control.Patterns.Contains(p))
                    return $"{step.Action} needs pattern {ContractEnum.ToWire(p)}, {control.Name} has none";
            }
            else if (spec.Control == ControlUse.Required && !(offScreen && !string.IsNullOrWhiteSpace(step.ControlName)))
            {
                return $"{step.Action} needs a control";
            }

            var argsProblem = CheckArgs(spec, step.Args);
            if (argsProblem is not null) return argsProblem;
            if (spec.ChangesApp) offScreen = true;
        }
        return null;
    }

    private static ControlInfo? Usable(string id, ScreenSnapshot screen) =>
        screen.Controls.FirstOrDefault(c => c.Id == id && c.Enabled);

    /// <summary>The args must be one of the action's fixed arg sets, plus amount / app where a slot allows it.</summary>
    private static string? CheckArgs(ActionSpec spec, JsonObject args)
    {
        var rest = (JsonObject)args.DeepClone();
        if (rest["amount"] is { } amount)
        {
            if (!spec.TakesAmount || amount.GetValueKind() != JsonValueKind.Number || Number(amount) is < 1 or > 999)
                return $"{spec.Wire}: amount not allowed or not 1 to 999";
            rest.Remove("amount");
        }
        if (spec.TakesApp)
        {
            if (rest["app"] is not { } app || app.GetValueKind() != JsonValueKind.String || string.IsNullOrWhiteSpace(app.GetValue<string>()))
                return $"{spec.Wire} needs args.app";
            rest.Remove("app");
        }
        var given = rest.ToJsonString();
        return spec.FixedArgs.Any(f => JsonNode.DeepEquals(f, rest))
            ? null
            : $"{spec.Wire}: args {given} are not one of {string.Join(" / ", spec.FixedArgs.Select(f => f.ToJsonString()))}";
    }

    /// <summary>
    /// The other-app guard: an app (known_apps) the words name that is not the focused app, or
    /// null. "click send on whatsapp" in Outlook names WhatsApp, and the menu only holds this
    /// screen's controls, so any pick would act on the wrong app. A pick that opens or switches
    /// to the app named is what was asked for, and passes.
    /// </summary>
    public string? OtherApp(string heard, ScreenSnapshot screen, SlmResponse pick)
    {
        var words = TextNorm.Parts(heard);
        var focused = TextNorm.Simplify(screen.FocusedApp.Name);
        // The window title ends with the app's name ("Untitled - Paint"): Paint's focused app was
        // "mspaint.exe" and "close ms paint" was rejected (2026-12-10). Packaged apps (Calculator,
        // Photos) run in ApplicationFrameHost: "Application Frame Host", and a title such as
        // "Calculator" ("close calculator" was rejected, 2026-12-09).
        var titleApp = TextNorm.Simplify(LastTitlePart(screen.FocusedApp.WindowTitle));
        IReadOnlyList<string> title = IsFrameHost(screen.FocusedApp) ? TextNorm.Parts(screen.FocusedApp.WindowTitle) : [];
        // Any step of a plan that opens or switches to the app named passes too (issue 7).
        var pickedApps = pick.Steps.Where(s => s.Action is "open_app" or "switch_app")
            .Select(s => s.Args["app"] is JsonValue v && v.TryGetValue<string>(out var a) ? TextNorm.Simplify(a) : null)
            .OfType<string>().ToList();
        foreach (var app in _knownApps.OrderByDescending(a => a.Length))
        {
            var parts = app.Split(' ');
            if (!ContainsPhrase(words, parts)) continue;
            if (SameApp(app, focused) || SameApp(app, titleApp) || ContainsPhrase(title, parts)
                || pickedApps.Any(p => SameApp(app, p))) continue;
            return app;
        }
        return null;
    }

    /// <summary>"Report.docx - Word" -> "Word", "Chat | Microsoft Teams" -> "Microsoft Teams".</summary>
    private static string LastTitlePart(string title)
    {
        var parts = title.Split([" - ", " \u2014 ", " \u2013 ", " | "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? "" : parts[^1];
    }

    private static bool IsFrameHost(FocusedApp app) =>
        app.Process.Contains("applicationframehost", StringComparison.OrdinalIgnoreCase)
        || TextNorm.Simplify(app.Name) == "application frame host";

    /// <summary>"teams" and "microsoft teams", "edge" and "microsoft edge" are one app.</summary>
    private static bool SameApp(string a, string b) =>
        a.Length > 0 && b.Length > 0 && (a == b || a.EndsWith(" " + b, StringComparison.Ordinal) || b.EndsWith(" " + a, StringComparison.Ordinal)
            || a.StartsWith(b + " ", StringComparison.Ordinal) || b.StartsWith(a + " ", StringComparison.Ordinal)); // "visual studio" and "visual studio code" (field run 10 Dec)

    private static bool ContainsPhrase(IReadOnlyList<string> words, string[] phrase)
    {
        for (var i = 0; i + phrase.Length <= words.Count; i++)
        {
            var all = true;
            for (var j = 0; j < phrase.Length && all; j++) all = words[i + j] == phrase[j];
            if (all) return true;
        }
        return false;
    }

    // ---- Mapping back to intents ------------------------------------------------------------

    private Intent Map(SlmResponse answer, Intent grammar, SpeechResult speech, ScreenSnapshot screen, long latency, IClock clock)
    {
        var heard = Heard(grammar);
        switch (answer.Result)
        {
            case "command":
            {
                var (action, target, args) = Step(answer.Steps[0], screen);
                Stamp(args, answer, latency);
                return grammar with
                {
                    TMs = clock.NowMs, Kind = IntentKind.Command, Action = action, Target = target, Args = args,
                    Confidence = Score.Round(speech.Confidence * answer.Confidence),
                };
            }
            case "clarify":
            {
                var options = answer.Options
                    .Select(o => new ClarifyOption(o.ControlId, Usable(o.ControlId, screen)!.Name, Score.Round(answer.Confidence)))
                    .ToList();
                var args = IntentArgs.From(new ClarifyArgs(answer.Question!, options));
                Stamp(args, answer, latency);
                return grammar with
                {
                    TMs = clock.NowMs, Kind = IntentKind.Clarify, Action = IntentAction.AskUser, Target = null, Args = args,
                    Confidence = speech.Confidence,
                };
            }
            case "plan":
            {
                var steps = new JsonArray();
                foreach (var s in answer.Steps)
                {
                    var (action, target, args) = Step(s, screen);
                    var step = new JsonObject
                    {
                        ["action"] = ContractEnum.ToWire(action),
                        ["target"] = target is null ? null : JsonSerializer.SerializeToNode(target, ContractJson.Options),
                        ["args"] = args,
                    };
                    if (target is null && s.ControlName is { } name) step["control_name"] = name;
                    steps.Add(step);
                }
                var planArgs = NoneArgs(grammar, ReasonPlanNeedsV2);
                planArgs["steps"] = steps;
                Stamp(planArgs, answer, latency);
                return grammar with { TMs = clock.NowMs, Args = planArgs };
            }
            default: // not_a_command: silent, nothing for the user
            {
                var args = NoneArgs(grammar, ReasonNotACommand);
                Stamp(args, answer, latency);
                return grammar with { TMs = clock.NowMs, Args = args };
            }
        }
    }

    /// <summary>A validated step as action, target and args (fixed args first, then the model's).</summary>
    private (IntentAction Action, IntentTarget? Target, JsonObject Args) Step(SlmStep step, ScreenSnapshot screen)
    {
        var spec = _actions.Find(step.Action)!;
        IntentTarget? target = !string.IsNullOrEmpty(step.ControlId)
            ? Targets.Of(Usable(step.ControlId!, screen)!, screen)
            : spec.Target switch
            {
                CommandTarget.FocusedWindow => Targets.FocusedWindow(screen),
                CommandTarget.FocusedField => Targets.FocusedField(screen),
                _ => null,
            };
        return (spec.Action, target, (JsonObject)step.Args.DeepClone());
    }

    /// <param name="code">17 Dec 2026: what <paramref name="rejected"/> says as a code with no words in it (args.slm_reject), for the field log.</param>
    private Intent Fallback(Intent grammar, string reason, long latency, string model, string? rejected, IClock clock, string? code = null)
    {
        var args = NoneArgs(grammar, reason);
        if (rejected is not null) args["slm_rejected"] = rejected;
        if (code is not null) args["slm_reject"] = code;
        args["source"] = "slm";
        args["slm_latency_ms"] = latency;
        args["model"] = model;
        return grammar with { TMs = clock.NowMs, Args = args };
    }

    /// <summary>The grammar's kind none args with a new reason; the grammar's own reason is kept.</summary>
    private static JsonObject NoneArgs(Intent grammar, string reason)
    {
        var args = (JsonObject)grammar.Args.DeepClone();
        args["grammar_reason"] = grammar.Args["reason"]?.GetValue<string>();
        args["reason"] = reason;
        return args;
    }

    private static void Stamp(JsonObject args, SlmResponse answer, long latency)
    {
        args["source"] = "slm";
        args["slm_latency_ms"] = latency;
        args["model"] = answer.Model;
    }

    // A JsonValue made from an int will not read as a double, nor one parsed from JSON as an int: go by its text.
    private static double Number(JsonNode n) => double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private static string Heard(Intent intent) => intent.Args["heard"]?.GetValue<string>() ?? "";
}
