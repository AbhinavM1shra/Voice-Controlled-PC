using System.Diagnostics;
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
public sealed class SlmEscalation
{
    public const string ReasonInvalid = "slm_invalid";
    public const string ReasonUnavailable = "slm_unavailable";
    public const string ReasonNotACommand = "slm_not_a_command";
    /// <summary>A valid plan, carried in args.steps: contract v1 has no kind "plan" yet.</summary>
    public const string ReasonPlanNeedsV2 = "slm_plan_needs_v2";

    private readonly SlmConfig _config;
    private readonly ILanguageAssist _assist;
    private readonly ActionCatalog _actions;
    private readonly SlmPrompt _prompt;

    public SlmEscalation(UnderstandData data, ILanguageAssist assist)
    {
        _config = data.Config.Slm;
        _assist = assist;
        _actions = new ActionCatalog(data.Commands);
        _prompt = new SlmPrompt(_actions, _config);
    }

    public ILanguageAssist Assist => _assist;

    public SlmPrompt Prompt => _prompt;

    /// <summary>Turned off by :slm off, or by slm.enabled: false.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>One line per call: what was asked, what came back, what was rejected and why.</summary>
    public event Action<string>? Log;

    /// <summary>
    /// The escalation rule. All of: command mode; the grammar gave kind none; its reason is in
    /// escalate_reasons (never not_valid_in_state); speech confidence at least min_confidence;
    /// not asleep; the model is available; and the pre-filter passes.
    /// </summary>
    public bool ShouldEscalate(ModeDecision decision, Intent? intent, SpeechResult speech, ScreenSnapshot screen, PipelineState state) =>
        Enabled && _config.Enabled
        && decision.Mode == Mode.Command
        && state.Mode == RouterMode.Normal
        && intent is { Kind: IntentKind.None }
        && intent.Args["reason"]?.GetValue<string>() is { } reason && _config.EscalateReasons.Contains(reason)
        && Score.AtLeast(speech.Confidence, _config.MinConfidence)
        && _assist.IsAvailable
        && PassesPreFilter(Heard(intent), screen);

    /// <summary>
    /// Worth asking only if the words contain an action word (click, open, send...) or a word
    /// close to a word of a control name on screen. "thanks for the update" has neither.
    /// </summary>
    public bool PassesPreFilter(string heard, ScreenSnapshot screen)
    {
        var words = TextNorm.Parts(heard);
        if (words.Any(_config.ActionWords.Contains)) return true;
        var controlWords = screen.Controls.Where(c => c.Enabled)
            .SelectMany(c => TextNorm.Parts(c.Name)).Where(w => w.Length >= 3).Distinct().ToList();
        return words.Where(w => w.Length >= 3).Any(w =>
            controlWords.Any(c => Score.AtLeast(LevenshteinControlMatcher.Similarity(w, c), _config.ControlWordSimilarity)));
    }

    /// <summary>Ask, validate, map. Returns the intent to send instead of <paramref name="grammar"/>.</summary>
    public async Task<Intent> EscalateAsync(Intent grammar, ModeDecision decision, SpeechResult speech, ScreenSnapshot screen,
        PipelineState state, IClock clock, CancellationToken ct = default)
    {
        var heard = Heard(grammar);
        var reason = grammar.Args["reason"]!.GetValue<string>();
        var request = new SlmRequest(
            _prompt.System,
            _prompt.User(heard, reason, grammar.Args["matched_phrase"]?.GetValue<string>(), screen, state),
            _prompt.OutputSchema(), heard, reason);

        var watch = Stopwatch.StartNew();
        SlmResponse? answer;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_config.TimeoutMs);
            answer = await _assist.InterpretCommandAsync(request, timeout.Token)
                .WaitAsync(TimeSpan.FromMilliseconds(_config.TimeoutMs), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or HttpRequestException)
        {
            Log?.Invoke($"slm: \"{heard}\" -> no answer ({e.GetType().Name}) after {watch.ElapsedMilliseconds} ms");
            return Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, "", null, clock);
        }
        catch (Exception e)
        {
            Log?.Invoke($"slm: \"{heard}\" -> runtime error {e.GetType().Name}: {e.Message}");
            return Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, "", null, clock);
        }

        var latency = answer?.LatencyMs is > 0 ? answer.LatencyMs : watch.ElapsedMilliseconds;
        if (answer is null)
        {
            Log?.Invoke($"slm: \"{heard}\" -> no usable answer after {latency} ms");
            return Fallback(grammar, ReasonUnavailable, latency, "", null, clock);
        }

        var problem = Validate(answer, screen);
        if (problem is not null)
        {
            Log?.Invoke($"slm: \"{heard}\" -> rejected ({problem}): {Describe(answer)}");
            return Fallback(grammar, ReasonInvalid, latency, answer.Model, problem, clock);
        }
        Log?.Invoke($"slm: \"{heard}\" -> {Describe(answer)} in {latency} ms");
        return Map(answer, grammar, speech, screen, latency, clock);
    }

    // ---- Validation: the model can never invent an action or a control --------------------

    /// <summary>Null if the answer may become an intent, else what is wrong with it.</summary>
    public string? Validate(SlmResponse answer, ScreenSnapshot screen)
    {
        if (answer.Confidence is < 0 or > 1 || double.IsNaN(answer.Confidence)) return $"confidence {answer.Confidence} is not 0 to 1";
        if (answer.Steps.Count > _config.MaxSteps) return $"{answer.Steps.Count} steps, more than {_config.MaxSteps}";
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
            if (!spec.TakesAmount || amount.GetValueKind() != JsonValueKind.Number || amount.GetValue<double>() is < 1 or > 999)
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

    private Intent Fallback(Intent grammar, string reason, long latency, string model, string? rejected, IClock clock)
    {
        var args = NoneArgs(grammar, reason);
        if (rejected is not null) args["slm_rejected"] = rejected;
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

    private static string Heard(Intent intent) => intent.Args["heard"]?.GetValue<string>() ?? "";

    private static string Describe(SlmResponse a) =>
        a.Result + (a.Steps.Count == 0 ? "" : " " + string.Join(" > ", a.Steps.Select(s => $"{s.Action}({s.ControlId ?? s.ControlName}{(s.Args.Count > 0 ? " " + s.Args.ToJsonString() : "")})")))
        + $" conf {a.Confidence}";
}
