using System.Diagnostics;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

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
}

/// <summary>
/// Block 6b as a planner with a FIFO queue (slm.mode planner; the person's redesign of 10 Dec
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

    /// <summary>Whether this escalation plans with step tools: slm.mode planner and the server has the tool model.</summary>
    public bool UsesPlanner => _config.Mode == SlmModes.Planner && _assist.SupportsTools;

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
    }

    private readonly Dictionary<int, PlanRun> _runs = [];

    private bool HasRun(int intentId)
    {
        lock (_runs) return _runs.ContainsKey(intentId);
    }

    /// <summary>Whether <paramref name="intentId"/> is a step of a queued plan: its result goes to <see cref="NextAsync"/>.</summary>
    public bool IsQueued(int intentId) => HasRun(intentId);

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
    /// Ask the planner. Null when the server gave no answer at all (refused tools): the menu is
    /// tried. Otherwise one intent: the plan's first step (the rest are queued), or kind none.
    /// </summary>
    private async Task<IReadOnlyList<Intent>?> PlanAsync(Intent grammar, double heardConfidence, ScreenSnapshot screen, PipelineState state,
        IClock clock, CancellationToken ct)
    {
        var heard = Heard(grammar);
        var watch = Stopwatch.StartNew();
        var model = _assist.Model;
        // Phase 4 (slm.route_settings): words that strongly name one property or page go with that tool named.
        var route = _config.RouteSettings ? _planner.Retrieval.Route(heard) : null;
        if (route is not null) Log?.Invoke($"slm plan: \"{heard}\" -> routed to {route}");
        // Phase 4 (safety.confirm_risky_only, streamed): a safe first step starts while the rest decodes.
        var firstCall = _safety.ConfirmRiskyOnly && _planner.ContextV2 && heardConfidence >= EarlyStartConfidence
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
        if (calls.Count == 0)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> not a command ({said}) in {latency} ms");
            return [Fallback(grammar, ReasonNotACommand, latency, model, null, clock)];
        }
        var steps = _planner.Read(calls, out var problem);
        if (steps is null)
        {
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, problem, clock)];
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
            return [Fallback(grammar, ReasonInvalid, latency, model, "type_text of words never said", clock)];
        }
        var aimed = _planner.AimAtApps(steps, screen).ToList();
        if (aimed.Count > _config.MaxPlanSteps)
        {
            problem = $"{aimed.Count} steps, more than slm.max_plan_steps {_config.MaxPlanSteps}";
            Log?.Invoke($"slm plan: \"{heard}\" -> rejected ({problem}): {said}");
            return [Fallback(grammar, ReasonInvalid, latency, model, problem, clock)];
        }
        // Phase 3: a plan that starts by looking (ui_find), or whose first ui_* step names a control that
        // is not on screen (a header the model took for a control; desktop run, 10 Dec): search the
        // window now, plan again with what was found, then ask.
        var lookFor = !_planner.ContextV2 ? null
            : aimed[0].Tool == SlmPlanner.UiFind ? aimed[0].Text("query")
            : SlmPlanner.ContextToolNames.Contains(aimed[0].Tool) && _planner.Bind(aimed[0], screen, out _) is null
                ? string.Join(' ', Text.TextNorm.Parts(Text.TextNorm.Simplify(heard)).Where(w => w.Length > 2 && w is not ("the" or "and" or "please" or "can" or "you")))
            : null;
        if (lookFor is { } query)
        {
            var looking = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId };
            var next = await RepairAsync(looking, $"ui_find(\"{query}\") ran; plan the request with what it found", screen, state, clock, () => grammar.IntentId, ct,
                replan: true, found: await FoundAsync(query, ct).ConfigureAwait(false)).ConfigureAwait(false);
            if (next.Intents.Count == 0)
            {
                Log?.Invoke($"slm plan: \"{heard}\" -> ui_find(\"{query}\") led nowhere: {said}");
                return [Fallback(grammar, ReasonInvalid, latency, model, $"ui_find \"{query}\" led nowhere", clock)];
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
            return [Fallback(grammar, ReasonInvalid, latency, model, $"step 1: {problem}", clock)];
        }
        Log?.Invoke($"slm plan: \"{heard}\" -> {aimed.Count} step{(aimed.Count == 1 ? "" : "s")} in {latency} ms: {readBack}");

        // Block 9 asks before every 6b plan (GateReasons.Slm): the intent carries how sure the words were.
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId };
        var intent = StepIntent(run, first, grammar.IntentId, grammar.SnapshotId, latency, model, clock);
        intent.Args[ReadBackArg] = readBack;
        lock (_runs) _runs[intent.IntentId] = run;
        return [intent];
    }

    /// <summary>
    /// After a step of a queued plan has a result: the next step bound to <paramref name="screen"/>
    /// (captured after the step ran), a repair after a failure, or the end of the plan.
    /// </summary>
    public async Task<PlanNext> NextAsync(ActionResult result, ScreenSnapshot screen, PipelineState state, IClock clock,
        Func<int> nextIntentId, CancellationToken ct = default)
    {
        PlanRun? run;
        lock (_runs)
        {
            if (!_runs.TryGetValue(result.IntentId, out run)) return PlanNext.Nothing;
            if (result.Status == ActionStatus.NeedsConfirm) return PlanNext.Nothing; // waits for the answer
            _runs.Remove(result.IntentId);
        }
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
                    return await RepairAsync(run, left, screen, state, clock,
                        nextIntentId, ct, replan: true).ConfigureAwait(false);
                }
                if (run.Current >= run.Steps.Count)
                {
                    Log?.Invoke($"slm plan #{run.Id}: all {total} steps done");
                    return PlanNext.Nothing with { Say = new SayMessage(SayKeys.PlanDone, new JsonObject { ["steps"] = total }) };
                }
                return await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            case ActionStatus.Failed when StopsOnFailedCheck(run, result):
            {
                // Phase 4: the step ran but its after-check failed (Block 10 has already tried its other
                // path when act.verify_retry is on). Asking the model again could do it twice: stop and say why.
                var what = SlmPlanner.Describe(run.Steps[run.Current]);
                var reason = result.StateAfter is { Length: > 0 } after ? after : result.Error ?? "it did not take effect";
                var stopped = $"Stopped at step {step} of {total}: {what}: {reason}.";
                Log?.Invoke($"slm plan #{run.Id}: {stopped}");
                return new PlanNext([], stopped) { Say = Stopped(step, total, what, reason) };
            }
            case ActionStatus.Failed or ActionStatus.NotSupported or ActionStatus.Blocked:
                var why = result.Error ?? ContractEnum.ToWire(result.Status);
                return await RepairAsync(run, $"{SlmPlanner.Describe(run.Steps[run.Current])} did not work ({why})", screen, state, clock, nextIntentId, ct)
                    .ConfigureAwait(false);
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
            return await RepairAsync(run, $"ui_find(\"{query}\") ran; plan the rest with what it found", screen, state, clock, nextIntentId, ct,
                replan: true, found: await FoundAsync(query, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }
        var bound = _planner.Bind(planned, screen, out var problem);
        if (bound is null && _planner.ContextV2 && !run.Replanned && run.Current > 0
            && ChangesWindow(run.Steps[run.Current - 1].Tool))
        {
            // Phase 3: a control named for a window that has changed since the plan: plan the rest again on the new one.
            return await RepairAsync(run, $"{SlmPlanner.Describe(planned)}: {problem} (the window changed)", screen, state, clock, nextIntentId, ct, replan: true)
                .ConfigureAwait(false);
        }
        if (bound is null)
        {
            return await RepairAsync(run, $"{SlmPlanner.Describe(planned)}: {problem}", screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
        }
        var id = nextIntentId();
        var intent = StepIntent(run, bound, id, screen.SnapshotId, 0, _assist.Model, clock);
        run.Out = id;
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
            return new PlanNext([], stopped) { Say = Stopped(Math.Min(run.Current + 1, run.Steps.Count), run.Steps.Count, SlmPlanner.Describe(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)]), what) };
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
        var heard = Heard(run.Grammar);
        var user = _planner.User(heard, screen, state)
            + $"PLANNED: {SlmPlanner.ReadBack(run.Steps)}\n"
            + $"DONE: {(run.Done.Count == 0 ? "nothing yet" : string.Join(", ", run.Done))}\n"
            + $"FAILED: {what}\n"
            + (found ?? "")
            + "Call functions only for what is left of the request, on the screen as it is now. If it cannot be done, answer: none\n"
            + (_planner.ContextV2 ? "Do not call again what DONE lists: it has run.\n" : "");
        var watch = Stopwatch.StartNew();
        var reply = await AskPlannerAsync(user, heard, watch, ct).ConfigureAwait(false);
        var calls = reply.Reply is null ? [] : SlmTools.Calls(reply.Reply);
        // A second ui_find is not followed: one re-plan per plan.
        var steps = calls.Count == 0 ? null : _planner.Read(calls, out _) is { } read ? SlmPlanner.KeepSaid(read, heard, out _).Where(s => s.Tool != SlmPlanner.UiFind).ToList() : null;
        // Phase 3: a re-plan that starts over ("open display settings" again, desktop run 10 Dec) loses the steps already done.
        if (steps is not null && _planner.ContextV2)
            steps = [.. steps.SkipWhile(s => run.Steps.Take(run.Current).Any(d => d.Tool == s.Tool && JsonNode.DeepEquals(d.Args, s.Args)))];
        if (steps is null || steps.Count == 0 || steps.Any(s => s.Tool == SlmPlanner.AskUser))
        {
            Log?.Invoke($"slm plan #{run.Id}: repair found nothing in {watch.ElapsedMilliseconds} ms; {stopped}");
            return new PlanNext([], stopped) { Say = Stopped(Math.Min(run.Current + 1, run.Steps.Count), run.Steps.Count, SlmPlanner.Describe(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)]), what) };
        }
        var aimed = _planner.AimAtApps(steps, screen).ToList();
        run.Steps = [.. run.Steps.Take(run.Current), .. aimed.Take(_config.MaxPlanSteps)];
        Log?.Invoke($"slm plan #{run.Id}: repaired in {watch.ElapsedMilliseconds} ms after \"{what}\": {SlmPlanner.ReadBack(aimed)}");
        var planned = run.Steps[run.Current];
        if (_planner.Bind(planned, screen, out var problem) is not { } bound)
        {
            var end = $"Stopped at step {run.Current + 1}: {SlmPlanner.Describe(planned)}: {problem}.";
            Log?.Invoke($"slm plan #{run.Id}: {end}");
            return new PlanNext([], end) { Say = Stopped(run.Current + 1, run.Steps.Count, SlmPlanner.Describe(planned), problem ?? "") };
        }
        var id = nextIntentId();
        var intent = StepIntent(run, bound, id, screen.SnapshotId, watch.ElapsedMilliseconds, reply.Reply!.Model, clock);
        intent.Args["slm_repair"] = true;
        run.Out = id;
        lock (_runs) _runs[id] = run;
        return new PlanNext([intent]);
    }

    /// <summary>A plan step as an intent: always with the plan's args, so a later step runs under the plan's one yes.</summary>
    private Intent StepIntent(PlanRun run, BoundStep bound, int intentId, int snapshotId, long latency, string model, IClock clock)
    {
        var args = (JsonObject)bound.Args.DeepClone();
        args["heard"] = Heard(run.Grammar);
        args["source"] = "slm";
        args["slm_mode"] = SlmModes.Planner;
        args["slm_latency_ms"] = latency;
        args["model"] = model;
        args["slm_step"] = run.Steps[run.Current].Tool;
        args[PlanIdArg] = run.Id;
        args[PlanStepArg] = run.Current + 1;
        args[PlanStepsArg] = run.Steps.Count;
        // Phase 4 (confirm_risky_only): a later step may be the first that asks; its question reads back what is left.
        if (_safety.ConfirmRiskyOnly && run.Current > 0) args[ReadBackArg] = SlmPlanner.ReadBack([.. run.Steps.Skip(run.Current)]);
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
        string? toolChoice = null, Action<SlmToolCall>? onCall = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var limit = _assist.IsWarm ? _config.ToolTimeoutMs : _config.ColdToolTimeoutMs; // the first answer compiles the model
            // Phase 3 (context v2): streamed, with a budget per step instead of one for the whole plan.
            var streamed = _planner.ContextV2;
            if (streamed) limit += _config.MaxPlanSteps * _config.StepBudgetMs;
            timeout.CancelAfter(limit);
            var request = new SlmToolRequest(_planner.System, user, _planner.Tools(), PlannerTokens, heard)
            {
                Stream = streamed,
                StepBudgetMs = streamed ? _config.StepBudgetMs : 0,
                ToolChoice = toolChoice,
                OnCall = onCall,
            };
            var reply = await _assist.CallToolsAsync(request, timeout.Token).WaitAsync(TimeSpan.FromMilliseconds(limit), ct).ConfigureAwait(false);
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

    /// <summary>
    /// Phase 4: a failed step whose after-check read a state it should not have left (verified false)
    /// stops the plan instead of asking the model again: always for type_text (typing again could
    /// double the text), and for every step with act.verify_retry on (Block 10 already tried the other path).
    /// </summary>
    private bool StopsOnFailedCheck(PlanRun run, ActionResult result) =>
        result.Verified == false && (run.Steps[run.Current].Tool == SlmPlanner.TypeText || _act.VerifyRetry);

    /// <summary>Phase 4: early start needs words heard as surely as Block 9's run band (SafetyOptions.RunAt).</summary>
    public const double EarlyStartConfidence = 0.85;

    /// <summary>Phase 4: first steps that never ask and are easy to undo: they may start before the rest of the plan has decoded.</summary>
    private static readonly HashSet<string> EarlySafe = new(StringComparer.Ordinal)
    {
        SlmPlanner.OpenApp, SlmPlanner.SwitchApp, SlmPlanner.Open, SlmPlanner.SystemGet, SlmPlanner.SystemSet,
        SlmPlanner.FocusField, SlmPlanner.Scroll, SlmPlanner.UiScrollTo, SlmPlanner.UiExpand, SlmPlanner.UiSelect,
    };

    /// <summary>
    /// Phase 4 (safety.confirm_risky_only, streamed): the plan's first call has streamed in. When it
    /// is a safe step (<see cref="EarlySafe"/>; a window step only to minimise, maximise or restore)
    /// that binds on this screen, it is sent now, and the rest of the plan is read when the stream
    /// ends (<see cref="PlanRun.Rest"/>). Null: wait for the whole plan as before.
    /// </summary>
    private Intent? EarlyStart(Intent grammar, double heardConfidence, string heard, SlmToolCall call, Task<PlannerReply> asking,
        ScreenSnapshot screen, long latency, string model, IClock clock)
    {
        var read = _planner.Read([call], out _);
        if (read is not [var step]) return null;
        var safe = EarlySafe.Contains(step.Tool)
            || (step.Tool == SlmPlanner.Window && step.Text("action")?.ToLowerInvariant() is "minimize" or "maximize" or "restore");
        if (!safe || SlmPlanner.KeepSaid([step], heard, out _).Count == 0) return null;
        var aimed = _planner.AimAtApps([step], screen).ToList();
        if (aimed.Count != 1 || _planner.Bind(aimed[0], screen, out _) is not { } bound) return null;
        var run = new PlanRun(grammar.IntentId, grammar, heardConfidence, aimed) { Out = grammar.IntentId };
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
            return;
        }
        var aimed = _planner.AimAtApps(SlmPlanner.KeepSaid(read, heard, out _), screen).Take(_config.MaxPlanSteps).ToList();
        if (aimed.Count == 0 || aimed[0].Tool != run.Steps[0].Tool || !JsonNode.DeepEquals(aimed[0].Args, run.Steps[0].Args)) return;
        run.Steps = aimed;
        Log?.Invoke($"slm plan #{run.Id}: the rest decoded: {SlmPlanner.ReadBack(aimed)}");
    }

    private static SayMessage Stopped(int step, int of, string what, string why) =>
        new(SayKeys.PlanStopped, new JsonObject { ["step"] = step, ["of"] = of, ["what"] = what, ["why"] = why });

    /// <summary>Room for max_plan_steps calls with text to type.</summary>
    private const int PlannerTokens = 480;
}
