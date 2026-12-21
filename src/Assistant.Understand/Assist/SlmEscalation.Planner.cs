using System.Diagnostics;
using System.Text.Json.Nodes;
using Assistant.Contracts;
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

    /// <summary>The reason on a kind none intent when the model asked the person something instead (ask_user).</summary>
    public const string ReasonAsks = "slm_asks";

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

    /// <summary>17 Dec 2026: the planner can take a request now: on, served with its tool model, and answering.</summary>
    public bool CanPlan => Enabled && UsesPlanner && _assist.IsAvailable;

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
        var model = _assist.Model;
        // Phase 4: words that strongly name one property or page go with that tool named.
        var route = _planner.Retrieval.Route(heard);
        if (route is not null) Log?.Invoke($"slm plan: \"{heard}\" -> routed to {route}");
        // Phase 4 (streamed): a safe first step starts while the rest decodes.
        var firstCall = heardConfidence >= EarlyStartConfidence
            ? new TaskCompletionSource<SlmToolCall>(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        var asking = AskPlannerAsync(_planner.User(heard, screen, state), heard, watch, ct, route, firstCall is null ? null : c => firstCall.TrySetResult(c));
        if (firstCall is not null && await Task.WhenAny(asking, firstCall.Task).ConfigureAwait(false) == firstCall.Task
            && EarlyStart(grammar, heardConfidence, heard, firstCall.Task.Result, asking, screen, watch.ElapsedMilliseconds, model, clock) is { } started)
        {
            return [started];
        }
        var reply = await asking.ConfigureAwait(false);
        if (reply.Failed) return [Fallback(grammar, ReasonUnavailable, watch.ElapsedMilliseconds, model, null, clock)];
        if (reply.Reply is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> no answer after {watch.ElapsedMilliseconds} ms; trying the menu");
            return null;
        }
        if (reply.Reply.Model.Length > 0) model = reply.Reply.Model;
        var latency = watch.ElapsedMilliseconds;
        var calls = SlmTools.Calls(reply.Reply);
        var said = calls.Count == 0 ? $"\"{Short(reply.Reply.Content)}\"" : string.Join("; ", calls.Select(c => $"{c.Name}({c.RawArguments})"));
        if (reply.Reply.Error is { } error)
        {
            // 16 Dec 2026: the server could not parse a call and ended the stream; the calls before it stand.
            Log?.Invoke($"slm plan: \"{heard}\" -> the server stopped with an error after {latency} ms: {error}");
            if (calls.Count == 0) return [Fallback(grammar, ReasonUnavailable, latency, model, null, clock)];
        }
        if (calls.Count == 0)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> not a command ({said}) in {latency} ms");
            return [Fallback(grammar, ReasonNotACommand, latency, model, null, clock)];
        }
        var steps = _planner.Read(calls, out var problem);
        if (steps is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, problem, clock, "invalid_call")];
        }
        if (steps.FirstOrDefault(s => s.Tool == SlmPlanner.AskUser) is { } ask)
        {
            var question = ask.Text("question")!;
            Log?.Invoke($"slm plan: \"{heard}\" -> asks \"{question}\" in {latency} ms");
            var none = Fallback(grammar, ReasonAsks, latency, model, null, clock);
            none.Args["slm_question"] = question;
            Asked?.Invoke(grammar.UtteranceId, question);
            return [none];
        }
        steps = SlmPlanner.KeepSaid(steps, heard, out var unsaid);
        if (unsaid.Count > 0) Log?.Invoke($"slm plan: \"{heard}\" -> left out, never said: {string.Join("; ", unsaid)}");
        if (steps.Count == 0)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected (only text that was never said): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, "type_text of words never said", clock, "unsaid_text")];
        }
        var aimed = _planner.AimAtApps(steps, screen).ToList();
        if (aimed.Count > _config.MaxPlanSteps)
        {
            problem = $"{aimed.Count} steps, more than slm.max_plan_steps {_config.MaxPlanSteps}";
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, problem, clock, "too_many_steps")];
        }
        // 17 Dec 2026: a search of the website in front runs as its steps, on its search box; none on this page: no plan.
        if (aimed[0].Tool == SlmPlanner.SearchPage)
        {
            if (SlmPlanner.SearchOrWebSearchSteps(aimed[0], screen) is not { } searching)
            {
                Log?.Invoke($"slm plan: \"{heard}\" -> rejected (step 1: no search box on this page): {said}");
                return [Fallback(grammar, ReasonInvalid, latency, model, "step 1: no search box on this page", clock, "no_search_box")];
            }
            aimed = [.. searching, .. aimed.Skip(1)];
        }
        if (SlmPlanner.GoesToWebsite(aimed, 0) && SlmPlanner.AddressBar(screen) is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected (step 1: no browser in front for the website): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, "step 1: no browser in front for the website", clock, "no_address_bar")];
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
            var looking = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId, Cause = "ui_find_first" };
            var next = await RepairAsync(looking, $"ui_find(\"{query}\") ran; plan the request with what it found", screen, state, clock, () => grammar.IntentId, ct,
                replan: true, found: await FoundAsync(query, ct).ConfigureAwait(false)).ConfigureAwait(false);
            if (next.Intents.Count == 0)
            {
                Log?.Invoke($"slm plan: \"{heard}\" -> ui_find(\"{query}\") led nowhere: {said}");
                return [Fallback(grammar, ReasonInvalid, latency, model, $"ui_find \"{query}\" led nowhere", clock, "not_on_screen")];
            }
            next.Intents[0].Args[ReadBackArg] = SlmPlanner.ReadBack(looking.Steps);
            return [next.Intents[0]];
        }
        var readBack = SlmPlanner.ReadBack(aimed);
        // The first step is bound now, on the screen it was heard on; the rest when their turn comes.
        var first = _planner.Bind(aimed[0], screen, out problem);
        if (first is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected (step 1: {problem}): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, $"step 1: {problem}", clock, "step1_not_found")];
        }
        Log?.Invoke($"slm plan: \"{heard}\" -> {aimed.Count} step{(aimed.Count == 1 ? "" : "s")} in {latency} ms: {readBack}");

        // The intent carries how sure the words were.
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId, TitleAtSend = screen.FocusedApp.WindowTitle };
        var intent = StepIntent(run, first, grammar.IntentId, grammar.SnapshotId, latency, model, clock);
        intent.Args[ReadBackArg] = readBack;
        lock (_runs) _runs[intent.IntentId] = run;
        return [intent];
    }

    /// <summary>
    /// After a step of a queued plan has a result: the next step bound to <paramref name="screen"/>
    /// (captured after the step ran), a repair after a failure, or the end of the plan.
    /// </summary>
    /// <param name="recapture">
    /// 17 Dec 2026: reads the screen again. A step whose control is not on <paramref name="screen"/> yet (a website still
    /// loading after the step before) waits for it, up to <see cref="PageWait"/>. Null: bound on <paramref name="screen"/> only.
    /// </param>
    public async Task<PlanNext> NextAsync(ActionResult result, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct = default, Func<CancellationToken, Task<ScreenSnapshot>>? recapture = null)
    {
        PlanRun? run;
        lock (_runs)
        {
            if (!_runs.TryGetValue(result.IntentId, out run)) return PlanNext.Nothing;
            if (result.Status == ActionStatus.NeedsConfirm) return PlanNext.Nothing; // waits for the answer
            _runs.Remove(result.IntentId);
        }
        run.Recapture = recapture;
        if (run.Rest is { } rest)
        {
            // Phase 4: step 1 started early; the rest of the plan is read before going on.
            await rest.ConfigureAwait(false);
            run.Rest = null;
        }
        var step = run.Current + 1;
        var total = run.Steps.Count;
        switch (result.Status)
        {
            case ActionStatus.Done or ActionStatus.Already:
                run.Done.Add(SlmPlanner.Describe(run.Steps[run.Current]));
                run.Current++;
                if (run.Current >= run.Steps.Count && SettingLeftUnchanged(run))
                {
                    // Phase 4 (desktop run, 10 Dec 22:09: "turn on night light" opened the page and said done):
                    // the words asked for a state, the plan only opened the page. Plan the rest on the page now open.
                    var left = run.Steps[^1].Tool == SlmPlanner.Open ? "the Settings page is open, but the setting itself has not been changed yet"
                        : "the menu is open, but what was asked for has not been shown or hidden yet";
                    run.Cause = "setting_unchanged";
                    return await RepairAsync(run, left, screen, state, clock,
                        nextIntentId, ct, replan: true).ConfigureAwait(false);
                }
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
                    return PlanNext.Nothing with { Say = new SayMessage(SayKeys.PlanDone, new JsonObject { ["steps"] = total }) };
                }
                if (run.TitleAtSend is { } title)
                {
                    // An app opened or switched to (not one already in front) can take a moment to come up, as a page does.
                    var expectChange = Submits(run, run.Current - 1)
                        || (result.Status == ActionStatus.Done && run.Steps[run.Current - 1].Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp);
                    screen = await SettleAsync(run, screen, title, expectChange, ct).ConfigureAwait(false);
                }
                return await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            case ActionStatus.Failed when result.Verified == false:
            {
                // Phase 4: the step ran but its after-check failed (Block 10 has already tried its other
                // path). Asking the model again could do it twice: stop and say why.
                var what = SlmPlanner.Describe(run.Steps[run.Current]);
                var reason = result.StateAfter is { Length: > 0 } after ? after : result.Error ?? "it did not take effect";
                var stopped = $"Stopped at step {step} of {total}: {what}: {reason}.";
                Log?.Invoke($"slm plan #{run.Id}: {stopped}");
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
                    ? $"{SlmPlanner.Describe(failed)} did not work: no app called \"{failed.Text("app")}\" is installed on this PC. If it is a website, go_to_website opens it"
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

    private static readonly HashSet<string> StateWords = new(StringComparer.Ordinal) { "on", "off", "enable", "disable", "activate", "deactivate" };

    /// <summary>
    /// The plan ran and only opened a Settings page, but the words asked for a state ("turn on night
    /// light"): nothing changed the setting itself (no ui_toggle, ui_set_value or system_set).
    /// </summary>
    private static bool SettingLeftUnchanged(PlanRun run)
    {
        if (run.Steps.Count == 0 || run.Steps.Any(s => s.Tool is SlmPlanner.UiToggle or SlmPlanner.UiSetValue or SlmPlanner.SystemSet)) return false;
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
        // Phase 3: ui_find searches the window now and the rest is planned again with what it found.
        if (planned.Tool == SlmPlanner.UiFind)
        {
            var query = planned.Text("query")!;
            run.Cause = "ui_find";
            return await RepairAsync(run, $"ui_find(\"{query}\") ran; plan the rest with what it found", screen, state, clock, nextIntentId, ct,
                replan: true, found: await FoundAsync(query, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }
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
        if (SlmPlanner.GoesToWebsite(run.Steps, run.Current))
        {
            // 17 Dec 2026 (the model, 4 of 4 with Outlook in front: open_app("instagram") failed, then the website): the
            // address bar keys and the address went to the app in front, a browser or not. They need a browser's
            // address bar there (waited for: a browser just opened is still drawing).
            (var bar, screen) = await WaitOnScreenAsync(run, screen, SlmPlanner.AddressBar, ct).ConfigureAwait(false);
            if (bar is null) return NoAddressBar(run, run.Steps[run.Current + 1]);
        }
        if (planned.Tool == SlmPlanner.SearchPage)
        {
            (var found, screen) = await ExpandSearchAsync(run, screen, ct).ConfigureAwait(false);
            if (!found) return NoSearchBox(run, planned);
            planned = run.Steps[run.Current];
        }
        var bound = _planner.Bind(planned, screen, out var problem);
        if (bound is null)
        {
            // 17 Dec 2026 (live run): Enter on youtube.com, then "click Search" read 0.35 s later, before the page had
            // drawn: the control the step needs is waited for, on the screen read again, before anything is repaired.
            (bound, screen) = await WaitOnScreenAsync(run, screen, s => _planner.Bind(planned, s, out _), ct).ConfigureAwait(false);
            if (bound is null) _planner.Bind(planned, screen, out problem);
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
        var intent = StepIntent(run, bound, id, screen.SnapshotId, 0, _assist.Model, clock);
        run.Out = id;
        run.TitleAtSend = screen.FocusedApp.WindowTitle;
        lock (_runs) _runs[id] = run;
        Log?.Invoke($"slm plan #{run.Id}: step {run.Current + 1} of {run.Steps.Count}: {SlmPlanner.Describe(planned)} in {screen.FocusedApp.Name}");
        return new PlanNext([intent]);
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
        if ((replan ? run.Replanned : run.Repaired) || !UsesPlanner || !_assist.IsAvailable)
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

    /// <summary>The model asked again for what is left, on the screen now; its first step bound and sent.</summary>
    private async Task<PlanNext> AskAgainAsync(PlanRun run, string what, string stopped, string? found, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct)
    {
        var heard = PlanWords(run.Grammar);
        var user = _planner.User(heard, screen, state)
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
        var reply = await AskPlannerAsync(user, heard, watch, ct, withoutAsking: run.Cause == $"failed:{ActionErrors.AppNotFound}").ConfigureAwait(false);
        var calls = reply.Reply is null ? [] : SlmTools.Calls(reply.Reply);
        // A second ui_find is not followed: one re-plan per plan.
        var steps = calls.Count == 0 ? null : _planner.Read(calls, out _) is { } read ? SlmPlanner.KeepSaid(read, heard, out _).Where(s => s.Tool != SlmPlanner.UiFind).ToList() : null;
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
        if (steps is null || steps.Count == 0 || steps.Any(s => s.Tool == SlmPlanner.AskUser))
        {
            Log?.Invoke($"slm plan #{run.Id}: repair found nothing in {watch.ElapsedMilliseconds} ms (answer: {(calls.Count == 0 ? "no call" : string.Join(", ", calls.Select(c => c.Name)))}{(steps is null && calls.Count > 0 ? ", unusable" : "")}); {stopped}");
            return StopAt(run, stopped, Math.Min(run.Current + 1, run.Steps.Count), SlmPlanner.Describe(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)]), what,
                $"repair_found_nothing:{run.Cause}");
        }
        var aimed = _planner.AimAtApps(steps, screen).ToList();
        run.Steps = [.. run.Steps.Take(run.Current), .. aimed.Take(_config.MaxPlanSteps)];
        Log?.Invoke($"slm plan #{run.Id}: repaired in {watch.ElapsedMilliseconds} ms after \"{what}\": {SlmPlanner.ReadBack(aimed)}");
        var planned = run.Steps[run.Current];
        if (SlmPlanner.GoesToWebsite(run.Steps, run.Current))
        {
            (var bar, screen) = await WaitOnScreenAsync(run, screen, SlmPlanner.AddressBar, ct).ConfigureAwait(false);
            if (bar is null) return NoAddressBar(run, run.Steps[run.Current + 1]);
        }
        if (planned.Tool == SlmPlanner.SearchPage)
        {
            (var searchFound, screen) = await ExpandSearchAsync(run, screen, ct).ConfigureAwait(false);
            if (!searchFound) return NoSearchBox(run, planned);
            planned = run.Steps[run.Current];
        }
        (var bound, screen) = await WaitOnScreenAsync(run, screen, s => _planner.Bind(planned, s, out _), ct).ConfigureAwait(false);
        if (bound is null)
        {
            _planner.Bind(planned, screen, out var problem);
            var end = $"Stopped at step {run.Current + 1}: {SlmPlanner.Describe(planned)}: {problem}.";
            Log?.Invoke($"slm plan #{run.Id}: {end}");
            return StopAt(run, end, run.Current + 1, SlmPlanner.Describe(planned), problem ?? "", $"repair_step_not_found:{run.Cause}");
        }
        var id = nextIntentId();
        var intent = StepIntent(run, bound, id, screen.SnapshotId, watch.ElapsedMilliseconds, reply.Reply!.Model, clock);
        intent.Args["slm_repair"] = true;
        run.Out = id;
        run.TitleAtSend = screen.FocusedApp.WindowTitle;
        lock (_runs) _runs[id] = run;
        return new PlanNext([intent]);
    }

    /// <summary>A plan step as an intent: always with the plan's args, so a later step runs under the plan's one yes.</summary>
    private Intent StepIntent(PlanRun run, BoundStep bound, int intentId, int snapshotId, long latency, string model, IClock clock)
    {
        var args = (JsonObject)bound.Args.DeepClone();
        args["heard"] = Heard(run.Grammar);
        args["source"] = "slm";
        args["slm_mode"] = "planner";
        args["slm_latency_ms"] = latency;
        args["model"] = model;
        args["slm_step"] = run.Steps[run.Current].Tool;
        args[PlanIdArg] = run.Id;
        args[PlanStepArg] = run.Current + 1;
        args[PlanStepsArg] = run.Steps.Count;
        // Phase 4: a later step may be the first that asks; its question reads back what is left.
        if (run.Current > 0) args[ReadBackArg] = SlmPlanner.ReadBack([.. run.Steps.Skip(run.Current)]);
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
            Confidence = Score.Round(run.Confidence),
        };
    }

    /// <summary>Phase 3: ui_find's search (the host's UI Automation tree search); null: ui_find finds nothing.</summary>
    public IControlSearch? Search { get; set; }

    /// <summary>Phase 3: how long ui_find may search.</summary>
    public TimeSpan FindBudget { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Steps after which the window in front may be another one.</summary>
    private static bool ChangesWindow(string tool) => tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp or SlmPlanner.Window or SlmPlanner.Open;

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

    private readonly record struct PlannerReply(SlmToolReply? Reply, bool Failed);

    /// <summary>One planner request. Failed: a timeout or error (slm_unavailable); a null reply alone: the server refused tools.</summary>
    private async Task<PlannerReply> AskPlannerAsync(string user, string heard, Stopwatch watch, CancellationToken ct,
        string? toolChoice = null, Action<SlmToolCall>? onCall = null, bool withoutAsking = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var limit = _assist.IsWarm ? _config.ToolTimeoutMs : _config.ColdToolTimeoutMs; // the first answer compiles the model
            // Streamed, with a budget per step instead of one for the whole plan.
            limit += _config.MaxPlanSteps * _config.StepBudgetMs;
            timeout.CancelAfter(limit);
            var request = new SlmToolRequest(_planner.System, user, withoutAsking ? _planner.ToolsWithout(SlmPlanner.AskUser) : _planner.Tools(), PlannerTokens, heard)
            {
                Stream = true,
                StepBudgetMs = _config.StepBudgetMs,
                ToolChoice = toolChoice,
                OnCall = onCall,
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
            return new(reply, false);
        }
        catch (Exception e)
        {
            var what = e is TimeoutException or OperationCanceledException or HttpRequestException
                ? $"no answer ({e.GetType().Name})"
                : $"runtime error {e.GetType().Name}: {e.Message}";
            Log?.Invoke($"slm plan: \"{heard}\" -> {what} after {watch.ElapsedMilliseconds} ms");
            return new(null, true);
        }
    }

    /// <summary>Phase 4: early start needs words heard as surely as Block 9's run band (SafetyOptions.RunAt).</summary>
    public const double EarlyStartConfidence = 0.85;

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
        ScreenSnapshot screen, long latency, string model, IClock clock)
    {
        var read = _planner.Read([call], out _);
        // The step as the checks leave it, as the whole plan will have it (17 Dec 2026: open_app("New Tab") is Ctrl+T,
        // and was sent as written, for an app that does not exist).
        if (read is not [var written] || SlmPlanner.KeepSaid([written], heard, out _) is not [var step]) return null;
        var safe = EarlySafe.Contains(step.Tool)
            || (step.Tool == SlmPlanner.Window && step.Text("action")?.ToLowerInvariant() is "minimize" or "maximize" or "restore");
        if (!safe) return null;
        var aimed = _planner.AimAtApps([step], screen).ToList();
        if (aimed.Count != 1 || _planner.Bind(aimed[0], screen, out _) is not { } bound) return null;
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId, TitleAtSend = screen.FocusedApp.WindowTitle };
        run.Rest = RestOfPlanAsync(run, asking, heard, screen);
        var intent = StepIntent(run, bound, grammar.IntentId, grammar.SnapshotId, latency, model, clock);
        intent.Args[ReadBackArg] = SlmPlanner.ReadBack(aimed);
        intent.Args["slm_early_start"] = true;
        lock (_runs) _runs[intent.IntentId] = run;
        Log?.Invoke($"slm plan: \"{heard}\" -> step 1 started early in {latency} ms: {SlmPlanner.Describe(aimed[0])}");
        return intent;
    }

    /// <summary>Phase 4: when the stream ends, the whole plan replaces the early step (or it stays the only one if the rest is unusable).</summary>
    private async Task RestOfPlanAsync(PlanRun run, Task<PlannerReply> asking, string heard, ScreenSnapshot screen)
    {
        var reply = await asking.ConfigureAwait(false);
        var calls = reply.Reply is null ? [] : SlmTools.Calls(reply.Reply);
        var read = calls.Count == 0 ? null : _planner.Read(calls, out _);
        if (read is null || read.Any(s => s.Tool is SlmPlanner.AskUser or SlmPlanner.UiFind))
        {
            Log?.Invoke($"slm plan #{run.Id}: the rest of the plan was unusable; step 1 is the whole plan");
            if (calls.Count > 1) run.RestLost = RestUnusable;
            return;
        }
        var kept = SlmPlanner.KeepSaid(read, heard, out _);
        if (kept.Count == 0)
        {
            run.RestLost = RestUnusable;
            return;
        }
        // Matched before AimAtApps, which may leave the whole plan's step 1 out (17 Dec 2026: "open Chrome and ..." with
        // Chrome in front; the plan then started with Ctrl+L, was taken for another plan, and only Chrome came up).
        if (kept[0].Tool != run.Steps[0].Tool)
        {
            // The whole plan starts with another action than the one already running: its later steps
            // were meant to follow that one, so they are not run after this one. Said, not silent.
            Log?.Invoke($"slm plan #{run.Id}: the rest starts with {SlmPlanner.Describe(kept[0])}, not the step already started; step 1 is the whole plan");
            run.RestLost = RestOtherStart;
            return;
        }
        // 14 Dec 2026 live run: "open calculator and maximize it" ran only step 1, because the whole
        // plan's step 1 was written a little differently (the app's name) and the rest was dropped
        // without a word. The step already running stands; the rest follows it.
        if (!JsonNode.DeepEquals(kept[0].Args, run.Steps[0].Args))
            Log?.Invoke($"slm plan #{run.Id}: step 1 in the whole plan reads {SlmPlanner.Describe(kept[0])}; the one started stands");
        // The steps that stand for step 1 (none when it was left out, its app in front already) are the one running.
        var aimed = _planner.AimAtApps(kept, screen, out var fromFirst);
        run.Steps = [run.Steps[0], .. aimed.Skip(fromFirst).Take(_config.MaxPlanSteps - 1)];
        Log?.Invoke($"slm plan #{run.Id}: the rest decoded: {SlmPlanner.ReadBack(run.Steps)}");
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
    private static readonly TimeSpan PageLook = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// What <paramref name="find"/> finds on <paramref name="screen"/>; while it finds nothing after an earlier step of
    /// the plan, the screen is read again every <see cref="PageLook"/> for up to <see cref="PageWait"/>. With the screen
    /// it was found on, or the last one read.
    /// </summary>
    private static async Task<(T? Found, ScreenSnapshot Screen)> WaitOnScreenAsync<T>(PlanRun run, ScreenSnapshot screen, Func<ScreenSnapshot, T?> find,
        CancellationToken ct) where T : class
    {
        var found = find(screen);
        if (found is not null || run.Recapture is not { } recapture || run.Current == 0) return (found, screen);
        var watch = Stopwatch.StartNew();
        while (found is null && watch.Elapsed < PageWait)
        {
            await Task.Delay(PageLook, ct).ConfigureAwait(false);
            screen = await recapture(ct).ConfigureAwait(false);
            found = find(screen);
        }
        return (found, screen);
    }

    /// <summary>17 Dec 2026: the search_page step now out as the steps it runs as, on the page's search box (waited for); false: none.</summary>
    private static async Task<(bool Found, ScreenSnapshot Screen)> ExpandSearchAsync(PlanRun run, ScreenSnapshot screen, CancellationToken ct)
    {
        var planned = run.Steps[run.Current];
        var (steps, now) = await WaitOnScreenAsync(run, screen, s => SlmPlanner.SearchOrWebSearchSteps(planned, s), ct).ConfigureAwait(false);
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
    /// scripts/test-slm.ps1). Keep it in step with PlanAsync.
    /// </summary>
    public async Task<PlanCheck> CheckPlanAsync(string heard, ScreenSnapshot screen, PipelineState state, CancellationToken ct = default)
    {
        heard = SpokenAddress.Join(heard, _planner.WebEndings);
        var user = _planner.User(heard, screen, state);
        var route = _planner.Retrieval.Route(heard);
        var watch = Stopwatch.StartNew();
        PlannerReply asked = default;
        if (_assist.SupportsTools) asked = await AskPlannerAsync(user, heard, watch, ct, route).ConfigureAwait(false);
        var latency = watch.ElapsedMilliseconds;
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
        var steps = _planner.Read(calls, out var problem);
        if (steps is null) return Result(PlanCheck.Rejected, problem, calls);
        if (steps.FirstOrDefault(s => s.Tool == SlmPlanner.AskUser) is { } ask) return Result(PlanCheck.Asks, ask.Text("question"), calls, steps);
        var kept = SlmPlanner.KeepSaid(steps, heard, out var unsaid);
        if (kept.Count == 0) return Result(PlanCheck.Rejected, "every step was left out: none of them was in the words said", calls, steps, unsaid);
        var aimed = _planner.AimAtApps(kept, screen).ToList();
        var readBack = SlmPlanner.ReadBack(aimed);
        if (aimed.Count > _config.MaxPlanSteps)
            return Result(PlanCheck.Rejected, $"{aimed.Count} steps, more than slm.max_plan_steps {_config.MaxPlanSteps}", calls, aimed, unsaid, readBack);
        if (aimed[0].Tool == SlmPlanner.UiFind)
            return Result(PlanCheck.Searches, $"step 1 is ui_find(\"{aimed[0].Text("query")}\"): the app would search the window and plan again", calls, aimed, unsaid, readBack);
        if (aimed[0].Tool == SlmPlanner.SearchPage)
        {
            if (SlmPlanner.SearchOrWebSearchSteps(aimed[0], screen) is not { } searching)
                return Result(PlanCheck.Rejected, "step 1: no search box on this page", calls, aimed, unsaid, readBack);
            aimed = [.. searching, .. aimed.Skip(1)];
        }
        if (SlmPlanner.GoesToWebsite(aimed, 0) && SlmPlanner.AddressBar(screen) is null)
            return Result(PlanCheck.Rejected, "step 1: no browser in front for the website", calls, aimed, unsaid, readBack);
        var first = _planner.Bind(aimed[0], screen, out problem);
        if (first is null && SlmPlanner.ContextToolNames.Contains(aimed[0].Tool))
            return Result(PlanCheck.Searches, $"step 1's control is not on this screen ({problem}): the app would search the window for it and plan again",
                calls, aimed, unsaid, readBack);
        if (first is null) return Result(PlanCheck.Rejected, $"step 1: {problem}", calls, aimed, unsaid, readBack);
        return Result(PlanCheck.Plan, null, calls, aimed, unsaid, readBack, first);
    }
}
