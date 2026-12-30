using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist.Chat;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// Chat (21 Dec 2026, understand.yaml chat:): the parts of a sentence that are not commands. The short planner
/// labels them (reply QUESTION, compose WHAT, rewrite HOW) next to the command steps; here they are carried out.
/// <list type="bullet">
/// <item>reply: answered by its own request, beside the plan, and shown on the bar (<see cref="Answered"/>). It is
/// never a step that runs: "open calculator and tell me a joke" opens Calculator while the joke is written.</item>
/// <item>compose: its own request starts as soon as the plan is read, while the steps before it run ("open notepad"),
/// and the step becomes a type_text with the written text when its turn comes. args.layout carries the title and
/// lists for an app with styles; args.text is the same text as plain lines.</item>
/// <item>rewrite: the last written text, if it is in the window in front and recent, is taken out (as "scratch that")
/// and written again with the change.</item>
/// </list>
/// </summary>
public sealed partial class SlmEscalation
{
    /// <summary>Kind none: the sentence was only something to answer (the answer comes on the bar).</summary>
    public const string ReasonAnswers = "slm_answers";

    /// <summary>On a <see cref="ReasonAnswers"/> intent: true when every reply was held back hands-free, so nothing was shown.</summary>
    public const string ChatHeldArg = "chat_held";

    /// <summary>A compose step's own id for its text, which is being written.</summary>
    public const string ComposeIdArg = "compose_id";

    /// <summary>type_text args: the text was written by the model (compose), not said.</summary>
    public const string ComposedArg = "composed";

    /// <summary>type_text args: ask before typing it (chat.compose_confirm_over_words).</summary>
    public const string ConfirmTextArg = "confirm_text";

    /// <summary>A reply's answer: (utterance id, the answer).</summary>
    public event Action<int, string>? Answered;

    /// <summary>A short line for the bar while chat works: "Writing…", "That took too long".</summary>
    public event Action<int, string>? ChatNotice;

    private ChatHistory? _history;

    /// <summary>The last questions and answers, in memory only.</summary>
    public ChatHistory History => LazyInitializer.EnsureInitialized(ref _history, () => new ChatHistory(_chat, () => Now()));

    /// <summary>The clock for chat history, the follow-on window and rewrites (tests set it).</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;

    private readonly ConcurrentDictionary<string, Task<Written?>> _writing = new();
    private int _writeIds;
    private LastWritten? _lastWritten;

    /// <summary>Text the model wrote, as blocks and as plain lines.</summary>
    private sealed record Written(IReadOnlyList<ComposedBlock> Blocks, string Plain, long Ms, bool Cut);

    /// <summary>The last text typed from a compose step: what rewrite changes.</summary>
    private sealed record LastWritten(IReadOnlyList<ComposedBlock> Blocks, int IntentId, DateTimeOffset At, string App);

    private bool ChatOn => _chat.Enabled && _short.ChatOn;

    /// <summary>
    /// "Think more" (21 Dec 2026): the last sentence planned, with the questions its plan answered and whether it failed.
    /// "Think more" (or "yes" when offered) answers those questions again with the model thinking first; a sentence
    /// that failed, or had no questions, is planned again with thinking on.
    /// </summary>
    private sealed class LastAsk(string heard, int utteranceId, double confidence, string app, DateTimeOffset at, bool thought)
    {
        public string Heard { get; } = heard;
        public int UtteranceId { get; } = utteranceId;
        public double Confidence { get; } = confidence;
        public string App { get; } = app;
        public DateTimeOffset At { get; } = at;
        /// <summary>It was itself a "think more": failing again is not offered again.</summary>
        public bool Thought { get; } = thought;
        public List<string> Questions { get; } = [];
        public bool Wrote { get; set; }
        public bool Failed { get; set; }
    }

    private LastAsk? _lastAsk;

    /// <summary>"Should I think more?" was asked about this, at this time; a yes within chat.think_offer_s thinks it over.</summary>
    private (LastAsk Ask, DateTimeOffset At)? _offer;

    /// <summary>While a sentence is thought over: the planner and its answers think first, with "think more"'s limits.</summary>
    private readonly AsyncLocal<bool> _thinkingHard = new();

    private readonly Lock _thinkGate = new();
    private CancellationTokenSource? _thinkingOver; // under _thinkGate: the sentence being planned again with thinking on
    private int _newestHeard;                       // under _thinkGate

    /// <summary>A sentence is thought over for its steps: until that is done, nothing else that is said can be.</summary>
    public bool IsThinkingOver
    {
        get
        {
            lock (_thinkGate) return _thinkingOver is not null;
        }
    }

    /// <summary>These words mean the thinking itself ("yes", "think more") and are no reason to give it up.</summary>
    public bool WantsItThoughtOver(SpeechResult speech)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(speech.Text));
        return ChatPrompts.YesOrNo(words) == true || AsksToThinkMore(words);
    }

    /// <summary>
    /// 28 Dec 2026 (field log: a yes to "Should I think more?" held up every command after it for 146 s): thinking a
    /// sentence over gives way. The host calls this as soon as new words are heard, before they wait for their turn, and
    /// at a stop. <paramref name="heard"/>: their utterance; an older one that has not begun to think does not begin.
    /// True when thinking was ended.
    /// </summary>
    public bool StopThinking(int heard = 0)
    {
        lock (_thinkGate)
        {
            _newestHeard = Math.Max(_newestHeard, heard);
            if (_thinkingOver is not { IsCancellationRequested: false } over) return false;
            _ = over.CancelAsync(); // not Cancel: what waits on it must not run on the caller's thread, under the lock
            return true;
        }
    }

    private CancellationTokenSource? _planning; // under _thinkGate: the words, or a plan's next step, being worked out now

    /// <summary>"stop": what is being worked out ends now, instead of when the model answers (up to slm.plan_budget_ms); thinking too.</summary>
    public bool StopPlanning()
    {
        var thinking = StopThinking();
        lock (_thinkGate)
        {
            if (_planning is not { IsCancellationRequested: false } planning) return thinking;
            _ = planning.CancelAsync();
            return true;
        }
    }

    private void Planning(CancellationTokenSource? stop)
    {
        lock (_thinkGate) _planning = stop;
    }
    /// <summary>"Think more" is on: chat on and chat.think_more_tokens not 0.</summary>
    private bool ThinkMoreOn => ChatOn && _chat.ThinkMoreTokens > 0;

    /// <summary>The words ask for the last thing said to be thought over.</summary>
    internal bool AsksToThinkMore(IReadOnlyList<string> words) => ThinkMoreOn && ChatPrompts.AsksToThinkMore(words, _chat.AddressWords);

    /// <summary>"Should I think more?" is waiting for an answer.</summary>
    private bool Offered => _offer is { } offer && Now() - offer.At <= TimeSpan.FromSeconds(_chat.ThinkOfferS);

    /// <summary>
    /// The words answer "Should I think more?" ("yes", "yes please", "sure", "no"): they go to the model's side even
    /// where a yes or no would not (UnderstandPipeline asks this first).
    /// </summary>
    public bool AnswersThinkOffer(SpeechResult speech) => Offered && ChatPrompts.YesOrNo(TextNorm.Parts(TextNorm.Simplify(speech.Text))) is not null;

    /// <summary>A sentence is about to be planned: it is what "think more" goes back to.</summary>
    private void Asking(string heard, int utteranceId, double confidence, ScreenSnapshot screen, bool thought = false) =>
        _lastAsk = new LastAsk(heard, utteranceId, confidence, screen.FocusedApp.Name, Now(), thought);

    /// <summary>
    /// Something the person asked for could not be done or answered: "Should I think more about it?" goes on the bar
    /// after <paramref name="why"/>, and a yes thinks it over. Not after a "think more" that failed too, and not for
    /// a sentence other than the last one planned. The line, or null when nothing is offered.
    /// </summary>
    private string? OfferThinkMore(int utteranceId, string why)
    {
        if (!ThinkMoreOn || _chat.ThinkOfferS <= 0 || _lastAsk is not { } last || last.UtteranceId != utteranceId) return null;
        lock (last) last.Failed = true;
        if (last.Thought)
        {
            Log?.Invoke($"chat: \"{last.Heard}\" failed after thinking it over too; not offered again");
            return null;
        }
        _offer = (last, Now());
        Log?.Invoke($"chat: \"{last.Heard}\" failed ({why}); offering to think more");
        return $"{why} {ThinkOfferLine}";
    }

    /// <summary>
    /// A plan that came to nothing: offered to be thought over when it failed (invalid, unavailable), or when it was
    /// planned as nothing but was said to the PC (talk key held, the address word) or reads as a question, a request
    /// to write or an order. A remark said hands-free to someone else is not.
    /// </summary>
    private void OfferAfter(IReadOnlyList<Intent> planned, string heard, int utteranceId)
    {
        if (planned is not [{ Kind: IntentKind.None } only] || only.Args["reason"] is not JsonValue r || !r.TryGetValue<string>(out var reason)) return;
        // Text to write that could not be: "make it shorter" with nothing written says so itself; thinking would not help.
        if (_lastAsk is { } last && last.UtteranceId == utteranceId && last.Wrote) return;
        // What it names is not on the screen. Thinking doesn't put it there (28 Dec 2026: 18 and 12 seconds, and the same answer).
        if (only.Args[RejectedKindArg] is JsonValue k && k.TryGetValue<string>(out var kind) && kind == RejectedKind.NotOnScreen) return;
        var words = TextNorm.Parts(TextNorm.Simplify(heard));
        var why = reason switch
        {
            ReasonInvalid or ReasonUnavailable => "I couldn't do that.",
            ReasonNotACommand when !_handsFree.TryGetValue(utteranceId, out var addressed) || addressed || StartsWithAddress(words)
                || ChatPrompts.Shape(words, _chat.AddressWords) is not null || V2.ShortPlanner.IsOrder(heard, _goalVerbs) => "I didn't know what to do with that.",
            _ => null,
        };
        if (why is null || OfferThinkMore(utteranceId, why) is not { } line) return;
        // The bar's own line for a failed plan (VoiceSession.WhyNothing) comes after this one: it carries the offer instead.
        if (reason is ReasonInvalid or ReasonUnavailable) only.Args[ThinkOfferedArg] = true;
        else ChatNotice?.Invoke(utteranceId, line);
    }

    /// <summary>On a kind none intent: "Should I think more about it?" was offered for it (the bar adds it to its line).</summary>
    public const string ThinkOfferedArg = "think_offered";

    /// <summary>What the bar adds after its own line when <see cref="ThinkOfferedArg"/> is set.</summary>
    public const string ThinkOfferLine = "Should I think more about it? Say yes.";

    /// <summary>
    /// "Think more", or yes to "Should I think more?": the questions of the last sentence answered again with thinking
    /// on, or, when it failed or had none, the whole sentence planned again with thinking on (its answers think too).
    /// The answers come on the bar when they are ready; a plan's steps run as any plan's do. "No" only clears the offer.
    /// </summary>
    private async Task<IReadOnlyList<Intent>> ThinkMoreAsync(Intent grammar, SpeechResult speech, ScreenSnapshot screen, PipelineState state, IClock clock, CancellationToken ct)
    {
        var heard = Heard(grammar);
        var offered = Offered ? _offer!.Value.Ask : null;
        _offer = null;
        if (offered is not null && ChatPrompts.YesOrNo(TextNorm.Parts(TextNorm.Simplify(heard))) == false)
        {
            Log?.Invoke($"chat: \"{heard}\": not thinking it over");
            ChatNotice?.Invoke(grammar.UtteranceId, "Okay.");
            return [Fallback(grammar, ReasonTold, 0, _assist.Model, null, clock)];
        }
        var last = offered ?? _lastAsk;
        if (last is null || Now() - last.At > TimeSpan.FromMinutes(_chat.ThinkMoreWithinMin))
        {
            Log?.Invoke($"chat: \"{heard}\" with nothing said in the last {_chat.ThinkMoreWithinMin} min to think over");
            ChatNotice?.Invoke(grammar.UtteranceId, "There's nothing for me to think more about.");
            return [Fallback(grammar, ReasonTold, 0, _assist.Model, null, clock)];
        }
        List<string> questions;
        bool failed, wrote;
        lock (last) (questions, failed, wrote) = ([.. last.Questions], last.Failed, last.Wrote);
        if (!failed && wrote && questions.Count == 0)
        {
            // Written text is changed with "rewrite it ...", which says how; thinking over it would only guess.
            Log?.Invoke($"chat: \"{heard}\" after text was written for \"{last.Heard}\": not thought over");
            ChatNotice?.Invoke(grammar.UtteranceId, "I can think more about answers and commands. To change what I wrote, tell me how, like \"make it shorter\".");
            return [Fallback(grammar, ReasonTold, 0, _assist.Model, null, clock)];
        }
        if (!failed && questions.Count > 0)
        {
            Log?.Invoke($"chat: \"{heard}\" -> thinking over {string.Join("; ", questions.Select(q => $"\"{q}\""))} (said {(int)(Now() - last.At).TotalSeconds} s ago)");
            ChatNotice?.Invoke(grammar.UtteranceId, "Thinking it over… this can take a minute or two.");
            foreach (var question in questions) _ = AnswerAsync(question, grammar.UtteranceId, last.App, think: true);
            var answers = Answers(grammar, 0, _assist.Model, clock, heldBack: false);
            answers.Args[ThinkMoreArg] = true;
            return [answers];
        }
        // Planned again, with thinking on, on the screen as it is now.
        Log?.Invoke($"chat: \"{heard}\" -> planning \"{last.Heard}\" again with thinking on (said {(int)(Now() - last.At).TotalSeconds} s ago)");
        ChatNotice?.Invoke(grammar.UtteranceId, "Thinking it over… Say something else to go on without it.");
        var again = grammar with { Args = (JsonObject)grammar.Args.DeepClone() };
        again.Args["heard"] = last.Heard;
        Asking(last.Heard, grammar.UtteranceId, last.Confidence, screen, thought: true);
        _thinkingHard.Value = true;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var over = new CancellationTokenSource(); // ended by StopThinking
        using var linked = over.Token.Register(budget.Cancel);
        try
        {
            lock (_thinkGate)
            {
                if (_newestHeard > grammar.UtteranceId) over.Cancel(); // something else was said already: that comes first
                else _thinkingOver = over;
            }
            budget.CancelAfter(Math.Min(_chat.ThinkMoreStepsMs, _chat.ThinkMoreTimeoutMs));
            if (over.IsCancellationRequested) return GaveWay();
            var planned = await PlanAsync(again, last.Confidence, screen, state, clock, budget.Token).ConfigureAwait(false)
                ?? [Fallback(again, ReasonUnavailable, 0, _assist.Model, "no plan", clock)];
            if (over.IsCancellationRequested)
            {
                foreach (var intent in planned) Forget(intent.IntentId);
                return GaveWay();
            }
            if (budget.IsCancellationRequested && planned is [{ Kind: IntentKind.None }]) throw new OperationCanceledException(); // the planner says only "no answer"
            foreach (var intent in planned) intent.Args[ThinkMoreArg] = true;
            OfferAfter(planned, last.Heard, grammar.UtteranceId);
            return planned;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (over.IsCancellationRequested) return GaveWay();
            var timedOut = e is OperationCanceledException or TimeoutException;
            Log?.Invoke($"chat: thinking over \"{last.Heard}\" gave up ({(timedOut ? $"over chat.think_more_steps_ms {_chat.ThinkMoreStepsMs}" : e.GetType().Name)})");
            ChatNotice?.Invoke(grammar.UtteranceId, timedOut ? "I thought for too long and gave up." : "Something went wrong while I was thinking.");
            var none = Fallback(again, ReasonUnavailable, 0, _assist.Model, timedOut ? "thinking took too long" : e.Message, clock);
            none.Args[RejectedKindArg] = timedOut ? RejectedKind.Timeout : RejectedKind.Error;
            none.Args[ThinkMoreArg] = true;
            return [none];
        }
        finally
        {
            lock (_thinkGate) _thinkingOver = null;
            _thinkingHard.Value = false;
        }

        IReadOnlyList<Intent> GaveWay()
        {
            Log?.Invoke($"chat: thinking over \"{last.Heard}\" ended: something else was said, or stop");
            ChatNotice?.Invoke(grammar.UtteranceId, "Stopped thinking about it.");
            var none = Fallback(again, ReasonTold, 0, _assist.Model, null, clock);
            none.Args[ThinkMoreArg] = true;
            return [none];
        }
    }

    /// <summary>On an intent from "think more": it came from thinking it over.</summary>
    public const string ThinkMoreArg = "chat_think_more";

    /// <summary>The steps that are carried out here, not by <see cref="SlmPlanner.Bind"/>.</summary>
    public static bool IsChatStep(PlannedStep step) => step.Tool is SlmPlanner.Compose or SlmPlanner.RemoveWritten;

    /// <summary>
    /// The plan's chat steps started: each reply is asked now and leaves the plan; each compose starts writing now;
    /// a rewrite becomes "take out the last text" and a compose that writes it again. The steps left to run.
    /// </summary>
    /// <summary>Utterances said hands-free, while they are planned: true when they start with the address word.</summary>
    private readonly ConcurrentDictionary<int, bool> _handsFree = new();

    /// <summary>The words start with the address word ("computer, how are you") or with a question word.</summary>
    internal bool IsForChat(IReadOnlyList<string> words) =>
        words.Count > 0 && (StartsWithAddress(words) || ChatPrompts.Shape(words, _chat.AddressWords) is not null);

    /// <summary>
    /// Field log, 21 Dec 2026: questions planned as nothing (not a command, typed back, a setting with none named) were
    /// neither answered nor done. A question-shaped sentence whose plan came to nothing is answered instead, when it
    /// may be (<see cref="MayAnswer"/>). True when the answer was started.
    /// </summary>
    internal bool AnswerInstead(Intent planned, string heard, ScreenSnapshot screen)
    {
        if (!ChatOn || !_chat.Repairs || planned.Kind != IntentKind.None || planned.Args["reason"] is not JsonValue r || !r.TryGetValue<string>(out var reason)
            || reason is not (ReasonNotACommand or ReasonInvalid)) return false;
        if (ChatPrompts.Shape(Text.TextNorm.Parts(heard), _chat.AddressWords) != "question" && !StartsWithAddress(Text.TextNorm.Parts(heard))) return false;
        if (!MayAnswer(heard, planned.UtteranceId)) return false;
        SlmRepairs.Hit($"chat: a question that came to nothing ({reason}) is answered");
        Noted(planned.UtteranceId, heard, wrote: false);
        _ = AnswerAsync(heard, planned.UtteranceId, screen.FocusedApp.Name);
        planned.Args["chat_from"] = reason;
        planned.Args["reason"] = ReasonAnswers;
        planned.Args.Remove(RejectedKindArg);
        return true;
    }

    /// <summary>The "only things to answer" outcome; <paramref name="heldBack"/> when every answer was held back.</summary>
    private Intent Answers(Intent grammar, long latency, string model, IClock clock, bool heldBack)
    {
        var answered = Fallback(grammar, ReasonAnswers, latency, model, null, clock);
        if (heldBack) answered.Args[ChatHeldArg] = true;
        return answered;
    }

    /// <summary>
    /// The words start with the address word, after a greeting if any: "computer, ...", "hey computer, ..."
    /// (run log, 21 Dec 2026: "hey computer" was not seen as addressed).
    /// </summary>
    internal bool StartsWithAddress(IReadOnlyList<string> words)
    {
        var address = _chat.AddressWords;
        if (address.Count == 0) return false;
        var start = 0;
        while (start < words.Count && words[start] is "hey" or "hi" or "hello" or "ok" or "okay" or "oh") start++;
        return words.Count - start >= address.Count && address.SequenceEqual(words.Skip(start).Take(address.Count), StringComparer.Ordinal);
    }

    /// <summary>
    /// A question or small talk is answered when the talk key was held; hands-free (where people also talk to
    /// each other) only when it starts with the address word or comes within chat.follow_on_s of an answer.
    /// </summary>
    internal bool MayAnswer(string heard, int utteranceId)
    {
        if (!_chat.HandsFreeNeedsAddress || !_handsFree.TryGetValue(utteranceId, out var addressed)) return true;
        if (addressed || StartsWithAddress(Text.TextNorm.Parts(heard))) return true;
        return _chat.FollowOnS > 0 && History.LastAnswerAt is var last && last != default
            && (Now() - last).TotalSeconds <= _chat.FollowOnS;
    }

    /// <summary>Programs in which nothing can be written (process names): a text for one of them gets a page of its own.</summary>
    private static readonly HashSet<string> NoText = new(StringComparer.OrdinalIgnoreCase)
        { "explorer", "systemsettings", "applicationframehost", "calculatorapp", "calculator", "photos", "taskmgr", "vlc", "microsoft.media.player", "spotify", "snippingtool", "searchhost", "startmenuexperiencehost", "shellexperiencehost" };

    /// <summary>Pages that are written on, whose cursor the screen reader may not see.</summary>
    private static readonly string[] Papers = ["google docs", "google sheets", "google slides", "google keep", "word", "excel", "powerpoint", "onenote", "notion", "overleaf", "canva", "figma", "dropbox paper", "zoho", "replit"];

    /// <summary>No text field has the cursor, and the window in front is of a kind that shows it when one does.</summary>
    internal static bool TakesNoText(ScreenSnapshot screen) =>
        screen.FocusedField is null && (PlainWords.OnDesktop(screen) || NoText.Contains(Path.GetFileNameWithoutExtension(screen.FocusedApp.Process))
            || NewTab.InBrowser(screen) && !Papers.Any(p => $" {TextNorm.Simplify(screen.FocusedApp.WindowTitle)} ".Contains($" {p} ", StringComparison.Ordinal)));

    /// <summary>
    /// 29 Dec 2026: "write a poem about rain" at the desktop, or on a web page with the cursor in no box, was written and had nowhere
    /// to go. It gets a new page: Notepad's in Abhinav's version, Word's on this branch (headings and lists, and Notepad opens with old notes). Word that is
    /// not open yet comes with an empty page, so only one that is gets another (29 Dec 2026: two pages came, and both had to be closed). Where the plan opens
    /// or clicks something first, the text goes there, as before.
    /// </summary>
    private List<PlannedStep> SomewhereToWrite(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen)
    {
        if (!ChatOn || steps.Count == 0 || steps[0].Tool != SlmPlanner.Compose || !TakesNoText(screen)) return [.. steps];
        SlmRepairs.Hit("chat: nothing here takes text, so a new page in Word");
        var word = new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = "Word" });
        var isOpen = (screen.OpenWindows ?? []).Any(w => TextNorm.Parts(w.App).Contains("word")) || (screen.OpenApps ?? []).Any(a => TextNorm.Parts(a).Contains("word"));
        return isOpen ? [word, Press("ctrl+n"), .. steps] : [word, .. steps];
    }

    private List<PlannedStep> StartChat(IReadOnlyList<PlannedStep> steps, string heard, int utteranceId, ScreenSnapshot screen) =>
        StartChat(steps, heard, utteranceId, screen, out _);

    /// <summary>As above; <paramref name="heldBack"/> counts the replies held back hands-free (<see cref="MayAnswer"/>).</summary>
    private List<PlannedStep> StartChat(IReadOnlyList<PlannedStep> steps, string heard, int utteranceId, ScreenSnapshot screen, out int heldBack)
    {
        heldBack = 0;
        if (!steps.Any(s => s.Tool is SlmPlanner.Reply or SlmPlanner.Compose or SlmPlanner.Rewrite)) return [.. steps];
        steps = SomewhereToWrite(steps, screen);
        var left = new List<PlannedStep>();
        // Where the text will go: the app the plan brings forward before it, else the one in front.
        var app = screen.FocusedApp.Name;
        foreach (var step in steps)
        {
            switch (step.Tool)
            {
                case SlmPlanner.OpenApp or SlmPlanner.SwitchApp:
                    app = step.Text("app") ?? app;
                    left.Add(step);
                    break;
                case SlmPlanner.Reply when ChatOn && !MayAnswer(heard, utteranceId):
                    heldBack++;
                    SlmRepairs.Hit("chat: hands-free question held back (no address word, no recent answer)");
                    Log?.Invoke($"chat: hands-free \"{heard}\" is not answered: no \"{_chat.AddressWord}\" and no answer in the last {_chat.FollowOnS} s");
                    break;
                case SlmPlanner.Reply when ChatOn:
                    Noted(utteranceId, step.Text("question") ?? heard, wrote: false);
                    _ = AnswerAsync(step.Text("question") ?? heard, utteranceId, screen.FocusedApp.Name, think: _thinkingHard.Value);
                    break;
                case SlmPlanner.Compose when ChatOn:
                    Noted(utteranceId, null, wrote: true);
                    left.Add(StartWriting(step, heard, app, null));
                    break;
                case SlmPlanner.Rewrite or SlmPlanner.Compose when ChatOn && AsksToAdd(heard) && app == screen.FocusedApp.Name && LastWrittenIn(screen) is { } soFar:
                    SlmRepairs.Hit("chat: something was to be added, and the text stays");
                    Noted(utteranceId, null, wrote: true);
                    left.Add(StartWriting(new PlannedStep(SlmPlanner.Compose, new JsonObject { ["what"] = heard }), heard, app, null, soFar));
                    break;
                case SlmPlanner.Rewrite when ChatOn && AsksForANewText(heard):
                    SlmRepairs.Hit("chat: a new text was asked for, not a change of the last one");
                    Noted(utteranceId, null, wrote: true);
                    left.Add(StartWriting(new PlannedStep(SlmPlanner.Compose, new JsonObject { ["what"] = heard }), heard, app, null));
                    break;
                case SlmPlanner.Rewrite when ChatOn:
                    Noted(utteranceId, null, wrote: true);
                    if (LastWrittenIn(screen) is { } last)
                    {
                        left.Add(new PlannedStep(SlmPlanner.RemoveWritten, new JsonObject { ["intent_id"] = last.IntentId }));
                        left.Add(StartWriting(new PlannedStep(SlmPlanner.Compose, new JsonObject { ["what"] = step.Text("how") ?? heard }), heard, last.App, (last, step.Text("how") ?? heard)));
                    }
                    else
                    {
                        Log?.Invoke($"chat: rewrite with no text of mine in {screen.FocusedApp.Name} in the last {_chat.RewriteWithinMin} min");
                        ChatNotice?.Invoke(utteranceId, "I haven't written anything here to change.");
                    }
                    break;
                case SlmPlanner.Reply or SlmPlanner.Compose or SlmPlanner.Rewrite:
                    break; // chat is off: the step page has no such steps, so a stray one is dropped
                default:
                    left.Add(step);
                    break;
            }
        }
        return left;
    }

    /// <summary>
    /// "Write a thank-you note to my team" is a new text, also when one was written a moment ago (29 Dec 2026: the model took it for a change of that one). "Write
    /// it again" and "write that shorter" point at the one that is there.
    /// </summary>
    public static bool AsksForANewText(string heard)
    {
        var words = TextNorm.Parts(heard).SkipWhile(w => w is "please" or "now" or "can" or "could" or "you" or "computer").ToList();
        return words.Count > 2 && words[0] is "write" or "compose" or "draft" && !words.Any(w => w is "it" or "that" or "this" or "them" or "again" or "version");
    }

    /// <summary>"Now add three facts about it": the text of a moment ago stays as it is, and more comes after it (29 Dec 2026: it was written anew, and half of it was gone).</summary>
    public static bool AsksToAdd(string heard) =>
        TextNorm.Parts(heard).SkipWhile(w => w is "please" or "now" or "then" or "and" or "also" or "can" or "could" or "you" or "computer").ToList() is ["add", _, ..] words
        // "Add a comma after hello", "add it to the start" change what is there.
        && !words.Any(w => w is "before" or "above" or "start" or "beginning" or "between" or "after");

    /// <summary>What the sentence being planned asked: a question answered, or text written.</summary>
    private void Noted(int utteranceId, string? question, bool wrote)
    {
        if (_lastAsk is not { } last || last.UtteranceId != utteranceId) return;
        lock (last)
        {
            if (question is not null) last.Questions.Add(question);
            last.Wrote |= wrote;
        }
    }

    /// <summary>The last written text, if it went into the app in front within chat.rewrite_within_min.</summary>
    private LastWritten? LastWrittenIn(ScreenSnapshot screen) =>
        _lastWritten is { } last && Now() - last.At <= TimeSpan.FromMinutes(_chat.RewriteWithinMin)
            && string.Equals(last.App, screen.FocusedApp.Name, StringComparison.OrdinalIgnoreCase) ? last : null;

    /// <summary>
    /// Asks for the answer and shows it; never throws. <paramref name="think"/> ("think more"): the model thinks first,
    /// within chat.think_more_tokens and chat.think_more_timeout_ms, and the earlier answer to the same question leaves
    /// the history (it is named in the request instead, as one that did not satisfy them).
    /// </summary>
    private async Task AnswerAsync(string question, int utteranceId, string? app, bool think = false)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var timeout = new CancellationTokenSource(think ? _chat.ThinkMoreTimeoutMs : _chat.AnswerTimeoutMs);
            var earlier = think ? History.Forget(question) : null;
            var request = think
                ? new SlmChatRequest(ChatPrompts.AnswerSystem, History.Turns, ChatPrompts.ThinkAgainUser(question, earlier, app, Now()), _chat.AnswerMaxTokens, _chat.Temperature)
                {
                    Purpose = "think",
                    Think = _chat.ThinkMoreTokens,
                }
                : new SlmChatRequest(ChatPrompts.AnswerSystem, History.Turns, ChatPrompts.AnswerUser(question, app, Now()), _chat.AnswerMaxTokens, _chat.Temperature) { Purpose = "answer" };
            var reply = await _assist.ChatAsync(request, timeout.Token).ConfigureAwait(false);
            var answer = reply is null ? "" : Spoken(reply.Text);
            if (answer.Length == 0)
            {
                Log?.Invoke($"chat: no answer after {watch.ElapsedMilliseconds} ms");
                if (think || OfferThinkMore(utteranceId, "I couldn't answer that just now.") is not { } offer) ChatNotice?.Invoke(utteranceId, "I couldn't answer that just now.");
                else ChatNotice?.Invoke(utteranceId, offer);
                return;
            }
            History.Add(question, answer);
            Log?.Invoke($"chat: answered in {watch.ElapsedMilliseconds} ms ({answer.Split(' ').Length} words{(think ? $", thought first, {reply!.CompletionTokens?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} tokens" : "")})");
            Answered?.Invoke(utteranceId, answer);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
        {
            Log?.Invoke($"chat: the answer took too long ({watch.ElapsedMilliseconds} ms{(think ? ", thinking" : "")})");
            ChatNotice?.Invoke(utteranceId, think ? "I thought for too long and gave up."
                : OfferThinkMore(utteranceId, "The answer took too long.") ?? "The answer took too long.");
        }
    }

    /// <summary>An answer as one spoken paragraph: no layout marks, no line breaks.</summary>
    public static string Spoken(string answer) =>
        string.Join(' ', ChatText.Parse(answer).Select(b => b.Text.Replace('\n', ' '))).Trim();

    /// <summary>The compose step with its writing started; its id is in args.compose_id.</summary>
    private PlannedStep StartWriting(PlannedStep step, string heard, string? app, (LastWritten Text, string How)? rewrite, LastWritten? soFar = null)
    {
        var id = $"w{Interlocked.Increment(ref _writeIds)}";
        var what = step.Text("what") ?? heard;
        SlmChatRequest request;
        if (rewrite is { } r)
        {
            var words = ChatPrompts.WordsAsked(r.How) ?? Math.Max(ChatText.Words(r.Text.Blocks) * 2, _chat.ComposeDefaultWords);
            request = new(ChatPrompts.WriteSystem, [], ChatPrompts.RewriteUser(ChatText.Markup(r.Text.Blocks), r.How, heard),
                ChatPrompts.TokensFor(words, _chat.ComposeMaxTokens), _chat.Temperature) { Purpose = "rewrite" };
        }
        else if (soFar is not null)
        {
            request = ChatPrompts.ComposeRequest(_chat, what, heard, app) with { UserPrompt = ChatPrompts.AddUser(ChatText.Markup(soFar.Blocks), what, heard) };
        }
        else
        {
            request = ChatPrompts.ComposeRequest(_chat, what, heard, app);
        }
        if (_thinkingHard.Value) request = request with { Think = _chat.ThinkMoreTokens };
        _writing[id] = WriteAsync(request);
        var args = (JsonObject)step.Args.DeepClone();
        args[ComposeIdArg] = id;
        if (app is { Length: > 0 }) args["into"] = app;
        return step with { Args = args };
    }

    /// <summary>The written text, or null when it took longer than chat.compose_timeout_ms or came back empty; never throws.</summary>
    private async Task<Written?> WriteAsync(SlmChatRequest request)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var timeout = new CancellationTokenSource(request.Think is null ? _chat.ComposeTimeoutMs : _chat.ThinkMoreTimeoutMs);
            var reply = await _assist.ChatAsync(request, timeout.Token).ConfigureAwait(false);
            if (reply is null) return null;
            var blocks = ChatText.Parse(reply.Text).ToList();
            // Out of room: the last block may stop mid-sentence, so it goes, unless it is all there is.
            if (reply.Cut && blocks.Count > 1) blocks.RemoveAt(blocks.Count - 1);
            Log?.Invoke($"chat: {request.Purpose} written in {watch.ElapsedMilliseconds} ms ({ChatText.Words(blocks)} words, {blocks.Count} blocks{(reply.Cut ? ", cut" : "")})");
            return blocks.Count == 0 ? null : new Written(blocks, ChatText.Plain(blocks), watch.ElapsedMilliseconds, reply.Cut);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
        {
            Log?.Invoke($"chat: {request.Purpose} gave up after {watch.ElapsedMilliseconds} ms ({e.GetType().Name})");
            return null;
        }
    }

    /// <summary>
    /// A chat step bound to the screen now: a compose as a type_text of the written text (waiting for it, with
    /// "Writing…" on the bar), or the delete that takes out the last written text. Null with the problem.
    /// </summary>
    private async Task<(BoundStep? Bound, string? Problem)> BindChatAsync(PlannedStep step, ScreenSnapshot screen, string heard, int utteranceId, CancellationToken ct)
    {
        if (step.Tool == SlmPlanner.RemoveWritten)
        {
            return (new BoundStep(IntentAction.Delete, Targets.FocusedField(screen), new JsonObject
            {
                ["scope"] = UnderstandPipeline.ScopeLastDictation,
                ["intent_id"] = step.Number("intent_id"),
                ["recovery"] = "rewrite",
            }), null);
        }
        var task = step.Text(ComposeIdArg) is { } id && _writing.TryRemove(id, out var started) ? started
            : _writing.TryRemove(StartWriting(step, heard, screen.FocusedApp.Name, null).Text(ComposeIdArg)!, out var now) ? now : Task.FromResult<Written?>(null);
        if (!task.IsCompleted) ChatNotice?.Invoke(utteranceId, "Writing…");
        Written? written;
        try
        {
            written = await task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return (null, "stopped while writing");
        }
        if (written is null) return (null, "the text took too long or came back empty");
        var words = ChatText.Words(written.Blocks);
        var args = new JsonObject
        {
            ["text"] = written.Plain,
            ["verbatim"] = written.Plain,
            [ComposedArg] = true,
            ["layout"] = ChatText.Layout(written.Blocks),
            ["composed_words"] = words,
            ["compose_ms"] = written.Ms,
        };
        if (_chat.ComposeConfirmOverWords > 0 && words > _chat.ComposeConfirmOverWords) args[ConfirmTextArg] = true;
        return (new BoundStep(IntentAction.TypeText, Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen), args), null);
    }

    /// <summary>The composed text now on its way: it counts as written when it has been typed (<see cref="WasTyped"/>).</summary>
    private LastWritten? _onItsWay;

    /// <summary>
    /// 29 Dec 2026: another window came in front while a note was written, nothing was typed, and from then on every request to write was taken for a change
    /// of that note, and failed, because it was not there to be taken out.
    /// </summary>
    private void WasTyped(ActionResult result)
    {
        if (_onItsWay is not { } text || text.IntentId != result.IntentId || result.Status == ActionStatus.NeedsConfirm) return;
        _onItsWay = null;
        if (result.Status == ActionStatus.Done) _lastWritten = text;
    }

    /// <summary>A composed type_text was sent: once it is typed, rewrite can change it.</summary>
    private void Wrote(Intent intent, ScreenSnapshot screen)
    {
        if (intent.Action != IntentAction.TypeText || intent.Args[ComposedArg] is not JsonValue c || !c.TryGetValue<bool>(out var composed) || !composed) return;
        var blocks = intent.Args["layout"] is JsonArray layout
            ? [.. layout.OfType<JsonObject>().Select(b => new ComposedBlock(b["style"]?.GetValue<string>() ?? ComposedBlock.Normal, b["text"]?.GetValue<string>() ?? ""))]
            : ChatText.Parse(intent.Args["text"]?.GetValue<string>() ?? "");
        _onItsWay = new LastWritten(blocks, intent.IntentId, Now(), screen.FocusedApp.Name);
    }
}
