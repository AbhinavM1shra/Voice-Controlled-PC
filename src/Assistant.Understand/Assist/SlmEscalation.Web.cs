using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// 28 Dec 2026: requests to a browser, read by <see cref="WebWords"/>, and since 29 Dec to the window in front and to apps, by
/// <see cref="PlainWords"/>: they run at once, also while the model is down.
/// </summary>
public sealed partial class SlmEscalation
{
    /// <summary>On a command read from the words themselves (<see cref="WebWords"/>, <see cref="PlainWords"/>): Block 9 takes it as one the grammar knows.</summary>
    public const string AsSaidArg = "as_said";

    /// <summary>What an intent does, in words, when its steps would not say it: "search YouTube for “cat videos”". For the bar.</summary>
    public const string SaysArg = "says";

    /// <summary>Kind none (29 Dec 2026): the words were understood, and there is nothing to do; args.why says why ("Spotify is not open").</summary>
    public const string ReasonNothingToDo = "nothing_to_do";
    public const string WhyArg = "why";

    /// <summary>On a step of a request with several parts (29 Dec 2026): the words of its part, which is read again when its turn comes; and how many steps they were.</summary>
    internal const string WordsArg = "words", PartStepsArg = "part_steps";

    /// <summary>Reads the words of one part on a screen, and what the grammar makes of them there. Both set by the pipeline.</summary>
    public Func<string, ScreenSnapshot, WebPlan?>? ReadPart { get; set; }
    public Func<string, ScreenSnapshot, BoundStep?>? BindPart { get; set; }

    /// <summary>What was said to be written, as text: a capital first, and nothing after it that is an order.</summary>
    internal static string? ToWrite(string said) => PlainWords.ToWrite(said);

    private BoundStep? Bound(PlannedStep step, ScreenSnapshot screen, out string? problem)
    {
        if (step.Tool != SlmPlanner.AsSaid) return _planner.Bind(step, screen, out problem);
        var bound = BindPart?.Invoke(step.Text(WordsArg)!, screen);
        problem = bound is null ? $"that is not in {screen.FocusedApp.Name}" : null;
        return bound;
    }

    /// <summary>
    /// The command <paramref name="intent"/>'s words are, read from them, or null: they are something else, or the model would not be
    /// asked about them either (dictation, asleep, heard too unsurely).
    /// </summary>
    /// <param name="host">Gives the website in the browser in front, or null.</param>
    /// <param name="alone">The utterance holds no other command.</param>
    /// <param name="several">Reads them as several orders, one after the other, when as a whole they are none.</param>
    public Intent? AsSaid(ModeDecision decision, Intent intent, SpeechResult speech, ScreenSnapshot screen, PipelineState state, IClock clock, Func<string?>? host = null, bool alone = true, Func<WebPlan?>? several = null)
    {
        var deletes = false;
        if (WhyNotHere(decision, intent, state) is not null)
        {
            // "Delete it", with an email open: the grammar's own takes back only what was dictated, and did nothing here (30 Dec 2026).
            deletes = intent is { Kind: IntentKind.Command, Action: IntentAction.Delete } && intent.Args["scope"] is null;
            if (!alone || decision.Mode != Mode.Command || state.Mode != RouterMode.Normal || !deletes && !NamedLoosely(intent) && !BeginsLikeOne(intent)) return null;
            intent = intent with { Kind = IntentKind.None, Action = IntentAction.None, Target = null, Args = new JsonObject { ["heard"] = decision.NormalizedText } };
        }
        // 29 Dec 2026: "home", heard right at 0.26, was dropped. With the talk key held a whole command is asked about however unsure it was.
        var unsure = TooUnsure(speech) is not null;
        if (unsure && (speech.Activation != Activation.PushToTalk || !Score.AtLeast(SpeechConfidence(speech), HeardAtAll))) return null;
        var heard = Heard(intent);
        if ((Reads(speech, heard, screen, host) ?? (unsure ? null : several?.Invoke())) is not { } plan || unsure && (plan.Nothing ?? plan.Answer) is not null) return null;
        if (deletes && plan.Steps is not [{ Tool: SlmPlanner.Click }, ..]) return null;
        if (plan.Answer is { } answer)
        {
            _offer = null;
            History.Add(heard, answer);
            Log?.Invoke($"as said: \"{heard}\" -> {plan.Says}: {answer}");
            Answered?.Invoke(intent.UtteranceId, answer);
            return intent with { Args = new JsonObject { ["heard"] = heard, ["reason"] = ReasonAnswers } };
        }
        if (plan.Nothing is { } why)
        {
            _offer = null;
            Log?.Invoke($"as said: \"{heard}\" -> {plan.Says}: {why}");
            return intent with { Args = new JsonObject { ["heard"] = heard, ["reason"] = ReasonNothingToDo, [WhyArg] = why } };
        }
        if (Bound(plan.Steps[0], screen, out _) is not { } first) return null;
        _offer = null; // anything else said: the offer is gone
        var sure = LeastSure(speech);
        if (_means.Count > 64) _means.Clear();
        _means[intent.UtteranceId] = MeanConfidence(speech);
        var run = new PlanRun(intent.IntentId, intent, sure, [.. plan.Steps]) { Out = intent.IntentId, AsSaid = true, Final = plan.Final, TitleAtSend = screen.FocusedApp.WindowTitle };
        var planned = StepIntent(run, first, intent.IntentId, intent.SnapshotId, 0, "none", clock, screen);
        planned.Args[ReadBackArg] = plan.Says;
        if (run.Together == run.Steps.Count) planned.Args[SaysArg] = plan.Says;
        if (!plan.Sure || unsure) planned.Args[CommandEngine.AskFirstArg] = true;
        lock (_runs) _runs[planned.IntentId] = run;
        Log?.Invoke($"as said: \"{heard}\" -> {plan.Says}");
        return planned;
    }

    /// <summary>These words are about lists, headings or bold, which the user has turned off (Features).</summary>
    internal bool IsLayoutOff(string said) => !_knowsLayout && LayoutWords.IsMatch(said);

    private static readonly System.Text.RegularExpressions.Regex LayoutWords =
        new(@"\b(?:bold|italics?|underlined?|strike ?through|headings?|bullets?|bulleted|numbered|list)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Below this it may as well be a noise.</summary>
    private const double HeardAtAll = 0.10;

    /// <summary>What can be read from the words themselves: about the window in front and the apps, about a browser, and last a name on the screen.</summary>
    /// <param name="exactly">Only as they stand, in no other wording.</param>
    private WebPlan? Reads(SpeechResult speech, string heard, ScreenSnapshot screen, Func<string?>? host, bool exactly = false)
    {
        var held = speech.Activation == Activation.PushToTalk;
        var said = Polite.Order(WebWords.AsSaid(speech, heard), held);
        // "Lists, headings and bold by voice" is turned off (Features): then those words are no command in any wording.
        if (IsLayoutOff(said)) return null;
        // Without the list of websites (use_website_list) nobody knows here what "flipkart" is, and all of it would be searched for: that is the model's to read.
        if (!_knowsSites && WebWords.NamesAPlace.IsMatch(said.TrimEnd('.', '?', '!', ' '))) return null;
        // 29 Dec 2026: "scroll little down", "off the bluetooth": the same once more in plainer words.
        return Read(said) ?? (!exactly && Reworded.Order(said) is { } other ? Read(Polite.Order(other, held)) : null);

        WebPlan? Read(string words) => _plain.Read(words, screen, held) ?? _web.Read(words, screen, host) ?? _plain.OnScreen(words, screen, held) ?? (held && !exactly ? _web.Plays(words, screen, host) : null);
    }

    /// <summary>"Type cat videos in the search box": a command, though "type" makes text of all that comes after it (<see cref="PlainWords.SaysWhere"/>).</summary>
    public bool TypesInto(SpeechResult speech, ScreenSnapshot screen) => _plain.SaysWhere(speech.Text, screen);

    /// <summary>
    /// The grammar took the words for a control or an app that is only called something like them: "go to next tab" for the
    /// button New Tab, "go to github.com" for a link called GitHub, "open gmail" for Mail.
    /// </summary>
    private static bool NamedLoosely(Intent intent) => intent.Kind switch
    {
        IntentKind.Clarify => intent.Args["options"] is JsonArray { Count: > 0 } options && options.All(o => Loose(o?["match_score"])),
        IntentKind.Command => intent.Args["matched_phrase"] is JsonValue v && v.TryGetValue<string>(out var phrase) && (phrase.Contains("<control>", StringComparison.Ordinal) || phrase.Contains("<app>", StringComparison.Ordinal)) && Loose(intent.Args["match_score"]),
        _ => false,
    };

    /// <summary>"Twelve point five divided by five": the grammar's "point five", which is for a list.</summary>
    private static bool BeginsLikeOne(Intent intent) => intent.Kind == IntentKind.None && intent.Args["reason"]?.GetValue<string>() == "not_valid_in_state";

    private static bool Loose(JsonNode? score) => score is JsonValue v && v.TryGetValue<double>(out var value) && !Score.AtLeast(value, 1);

    /// <summary>These words need no model, so nothing more on the screen has to be found for them.</summary>
    public bool IsReadAsSaid(SpeechResult speech, string heard, ScreenSnapshot screen, Func<string?>? host) => Reads(speech, heard, screen, host) is not null;

    /// <summary>What people call the website at this address ("Gmail"), or null.</summary>
    public string? SiteCalled(string address) => _web.CalledAt(address);

    /// <summary>And the plan that they are, which is not started.</summary>
    /// <param name="exactly">Only as they stand: words that are a guess already are not taken for others once more.</param>
    public WebPlan? ReadAsSaid(SpeechResult speech, string heard, ScreenSnapshot screen, Func<string?>? host, bool exactly = false) => Reads(speech, heard, screen, host, exactly);

    /// <summary>These words are for a browser or for some other window than the one in front, which need not be brought forward for them.</summary>
    public bool IsForAnotherWindow(SpeechResult speech, string heard, ScreenSnapshot screen, Func<string?>? host) => Reads(speech, heard, screen, host) is { Here: false };

    /// <summary>
    /// The model's "open youtube": the website, where no app has that name; "open google" and words to type: a search for them.
    /// Its "open browser" is the one used last.
    /// </summary>
    private IReadOnlyList<PlannedStep> Websites(IReadOnlyList<PlannedStep> steps, ScreenSnapshot screen)
    {
        if (steps.Any(IsAnyBrowser))
        {
            SlmRepairs.Hit("browser: the one used last");
            steps = [.. steps.Select(s => IsAnyBrowser(s) ? new PlannedStep(s.Tool, new JsonObject { ["app"] = NewTab.Browser("", screen, _installed) }) : s)];
        }
        var at = steps.ToList().FindIndex(s => s.Tool == SlmPlanner.OpenApp && s.Text("app") is { } app && !_appNames.Contains(TextNorm.Simplify(app)) && !NewTab.IsBrowser(app) && _web.Open(app, screen) is not null);
        if (at < 0) return steps;
        var (address, name) = _web.Open(steps[at].Text("app")!, screen)!.Value;
        SlmRepairs.Hit("website: opened as a page, not as an app");
        var result = steps.ToList();
        var typed = name == "Google" && at + 1 < steps.Count && steps[at + 1].Tool == SlmPlanner.TypeText;
        List<PlannedStep> visit = [Press("ctrl+t")];
        if (!typed) visit.Add(new PlannedStep(SlmPlanner.TypeText, new JsonObject { ["text"] = address }));
        else visit.Add(steps[at + 1]);
        visit.Add(Press("enter"));
        var enter = typed && at + 2 < steps.Count && KeysOnce(steps[at + 2]) == "enter";
        result.RemoveRange(at, 1 + (typed ? 1 : 0) + (enter ? 1 : 0));
        result.InsertRange(at, visit);
        return result;
    }

    private bool IsAnyBrowser(PlannedStep step) =>
        step.Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && step.Text("app") is { } app && NewTab.IsAnyBrowser(app) && !_installed.Contains(TextNorm.Simplify(app));

    private static PlannedStep Press(string keys) => new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = keys });
}
