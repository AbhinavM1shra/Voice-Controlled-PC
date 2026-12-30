using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <param name="Body">Tokens after a leading escape or force-command word (all tokens if there was none).</param>
/// <param name="Escaped">Started with an escape word ("literal", "type"): always dictation. Also set when a
/// recovery forces the words to dictation and they start with an escape or "command" word: that
/// first word is not typed.</param>
/// <param name="Match">The best phrase match, when the decision is command (null if nothing matched).</param>
/// <param name="AllPass">All four checks passed, so a command decision can run. False in
/// command mode for an utterance that is not a usable command: Block 6 reports kind none.</param>
/// <param name="AskTypeOrDo">Phase 4: in a text field, unsure whether the words were text or a command
/// (<see cref="FieldCall.Ask"/>): routed as a command, and Block 9 asks first.</param>
/// <param name="CommandListening">Command mode (no focused field, "command mode") or a leading
/// "command": the user cannot be dictating, so nothing is ever typed.</param>
/// <param name="Near">The near-command match (<see cref="NearPhrases"/>): the words as heard and how
/// close the phrase in <see cref="Body"/> is to them; null when the words matched as heard.</param>
public sealed record RouteResult(
    ModeDecision Decision,
    NormalizedUtterance Normalized,
    IReadOnlyList<NormToken> Body,
    bool Escaped,
    PhraseMatch? Match,
    bool AllPass = true,
    bool CommandListening = false,
    bool AskTypeOrDo = false,
    (string Heard, double Score)? Near = null)
{
    /// <summary>Layer 2 (15 Dec 2026): not a command as said, but close to one; Block 9 asks, and a yes teaches the wording.</summary>
    public bool NearMiss { get; init; }

    /// <summary>
    /// 15 Dec 2026 (soft speech): the whole utterance is a command phrase word for word, found by the
    /// exact grammar (not the tolerant layer, not a near miss), valid now, and any slot as heard (no
    /// sounds-like app). Such a phrase is judged confident at thresholds.exact_command_confident.
    /// </summary>
    public bool ExactPhrase { get; init; }

    /// <summary>
    /// 15 Dec 2026: the confidence a command is judged on: the weakest word that carries meaning
    /// (glue words, polite words and fillers skipped), never below the speech confidence; with stammer
    /// fragments merged away, the mean of those words. See <see cref="ModeRouter.CommandConfidence"/>.
    /// </summary>
    public double CommandConfidence { get; init; }

    /// <summary>
    /// 28 Dec 2026: heard too unsurely to run, but most likely meant for the app: Block 9 asks about it, whatever it
    /// is (thresholds.held_ask_from, hands_free_ask_from). See <see cref="Commands.CommandEngine.AskFirstArg"/>.
    /// </summary>
    public bool AskFirst { get; init; }
}

/// <summary>Phase 4: what words said in a text field are: text, a command, or unsure (ask "Do that, or type it?").</summary>
public enum FieldCall { Text, Command, Ask }

/// <summary>
/// Block 5: is this a command or dictated text? Normalise, run four checks, route.
/// In dictation mode (focus in a text field, or "dictation mode") only an utterance that
/// passes all four checks is a command. In command mode (no focused field, "command mode", or
/// a leading "command") every utterance is a command, and one that fails a check becomes
/// kind none rather than typed text. A leading "literal" / "type" always means dictation.
/// </summary>
public sealed class ModeRouter
{
    private enum Lead { None, Escape, ForceCommand }

    private readonly UnderstandConfig _config;
    private readonly CommandCatalog _commands;
    private readonly Normalizer _normalizer;
    private readonly IReadOnlySet<string> _appNames;
    private readonly AppNames _soundsLikeApps;
    private readonly NearPhrases _near;

    public ModeRouter(UnderstandConfig config, CommandCatalog commands)
    {
        _config = config;
        _commands = commands;
        _normalizer = new Normalizer(config.MaxRepeatWordLength, config.MaxFragmentLength);
        // The <app> slot: known_apps plus any installed apps a host added (UnderstandData.WithApps).
        // Plus app_aliases ("vs code", 10 Dec), which Block 6 turns into the app they name.
        var names = config.InstalledApps.Count == 0 ? config.KnownApps : config.KnownApps.Union(config.InstalledApps).ToHashSet(StringComparer.Ordinal);
        _appNames = config.AppAliases.Count == 0 ? names : names.Union(config.AppAliases.Keys).ToHashSet(StringComparer.Ordinal);
        _soundsLikeApps = new AppNames(_appNames, config.Thresholds.ControlAccept, config.Thresholds.PhoneticScore, config.AppsHere().Union(config.AppAliases.Keys).ToHashSet(StringComparer.Ordinal));
        _near = new NearPhrases(_appNames, config.DeicticWords, config.Thresholds.NearPhraseAccept, config.Thresholds.NearPhraseLead);
        Tolerant = config.Matching.Enabled ? new TolerantMatcher(config.Matching, commands.Commands.Where(c => !c.Hidden)) : null;
    }

    /// <summary>formatting.yaml modes, and the website in front (asked only in a browser, when a mode names a site).</summary>
    public IReadOnlyList<Dictation.Formatting.DictationMode> Modes { get; init; } = [];
    public Func<ScreenSnapshot, string?>? Site { get; set; }

    /// <summary>Tolerant command matching (understand.yaml matching); null when it is off.</summary>
    public TolerantMatcher? Tolerant { get; }

    /// <param name="force">
    /// For the recovery commands (Part 2's Block 6): route these words as dictation ("type that") or
    /// as a command ("make that a command") whatever the listening mode, as a leading escape or
    /// "command" word would. A leading escape or "command" word already in the words is dropped.
    /// </param>
    public RouteResult Route(SpeechResult speech, ScreenSnapshot screen, PipelineState state, IClock clock, Mode? force = null)
    {
        var normalized = _normalizer.Normalize(speech);
        var tokens = normalized.Tokens;
        var commandConfidence = CommandConfidence(speech, normalized);
        var live = _commands.LiveIn(state.Mode).ToList();
        var maxNameWords = screen.Controls.Where(c => c.Enabled).Select(c => TextNorm.NameParts(c.Name).Count).DefaultIfEmpty(0).Max();

        var always = live.Where(c => !c.CommandModeOnly).ToList();
        var lead = state.Mode == RouterMode.Normal ? LeadOf(tokens, always, maxNameWords) : Lead.None;
        var escaped = force switch
        {
            Mode.Dictation => lead != Lead.None,
            Mode.Command => false,
            _ => lead == Lead.Escape,
        };
        var body = lead == Lead.None ? tokens : tokens.Skip(1).ToList();
        // Phase 4: in a text field, judged once: text, a command, or unsure (a command that asks first).
        var field = force is null && lead == Lead.None && state.Mode == RouterMode.Normal && state.ListeningMode(screen) != Mode.Command
            ? JudgeInTextField(tokens, screen) : FieldCall.Text;
        var commandMode = state.Mode == RouterMode.Normal && (force is null
            ? lead == Lead.ForceCommand || (lead == Lead.None && (state.ListeningMode(screen) == Mode.Command || (field != FieldCall.Text
                // Only when the words were heard clearly (on by default since 10 Dec: "c c close this" at 0.55 stays dictation).
                && Score.AtLeast(commandConfidence, _config.Thresholds.Confident))))
            : force == Mode.Command);
        // "back", "click", "louder", a bare number: commands only in command mode; while dictating they are words.
        if (!commandMode) live = always;

        var matches = Matches(body, live, maxNameWords, commandMode, screen);
        // A whole phrase whose only free part is a <control> or <app> slot may have swallowed
        // the extra words ("click bold in word": control "bold in word"), so try without them.
        if (!escaped && !matches.Any(m => m.IsFull && m.Pattern.Slot is not (SlotKind.Control or SlotKind.App)))
        {
            // "umm, click send", "please click send", "click send on outlook": judge the
            // command without the extra words, but only if that leaves a whole phrase.
            var core = Core(body, screen);
            if (core.Count > 0 && core.Count < body.Count)
            {
                var coreMatches = Matches(core, live, maxNameWords, commandMode, screen);
                if (coreMatches.Any(m => m.IsFull)) (body, matches) = (core, coreMatches);
            }
        }
        // 15 Dec 2026: no command as written; said on its own, it may still be one once glue words
        // are skipped and equivalent words made equal ("Begin a bulleted list."): layer 1. In a text
        // field, words that hold one command's words plus a few more ask first: layer 2.
        var nearMiss = false;
        var tolerantHit = false;
        if (Tolerant is not null && !escaped && body.Count > 0 && !matches.Any(m => m.IsFull))
        {
            var core = Core(body, screen);
            if (core.Count > 0)
            {
                if (Tolerant.Match(core, live, screen.ListState, (t, c) => Matches(t, [c], maxNameWords, commandMode, screen)) is { } hit)
                {
                    (body, matches) = (core, [hit.Match]);
                    tolerantHit = true;
                }
                else if (!commandMode && force is null && lead == Lead.None && state.Mode == RouterMode.Normal
                    && screen.FocusedField is not null
                    && core.Count <= _config.Routing.MaxCommandWords + _config.Matching.NearMissWordsOver
                    && Tolerant.NearMiss(core, live, screen.ListState) is { } nearCommand)
                {
                    (body, matches) = (core, [nearCommand.Match]);
                    nearMiss = true;
                }
            }
        }
        var best = PhraseMatcher.Best(matches, screen.ListState);
        // "switch to gmail": an app of that name is known, but none is open, and a tab is called that.
        if (best is { Pattern.Slot: SlotKind.App, Command.Action: IntentAction.SwitchApp } && matches.FirstOrDefault(m => m.IsFull && m.Pattern.Slot == SlotKind.Window) is { } titled
            && (best.SoundsLikeApp is null ? !IsOpen(best.SlotText, screen) : titled.SlotScore > best.SlotScore)) best = titled;
        // 15 Dec 2026 (soft speech): a command said word for word on its own is unlikely to be a
        // mishearing that lands exactly on that phrase, so it needs less confidence than other words.
        // Not while asleep or spelling: there the bar keeps stray words from waking it.
        var exactPhrase = state.Mode == RouterMode.Normal
            && best is { IsFull: true, SoundsLikeApp: null } && Score.AtLeast(best.SlotScore, 1.0)
            && best.Command.IsValidIn(screen.ListState) && !tolerantHit && !nearMiss && !escaped;

        // Command mode, and nothing matched as a whole phrase: the one valid phrase the words are
        // spelled closest to, if any ("make that world" -> "make that bold"). It always asks first.
        (string Heard, double Score)? near = null;
        if (commandMode && !escaped && state.Mode == RouterMode.Normal && best is not { IsFull: true }
            && Near(Core(body, screen), live, maxNameWords, screen) is { } found)
        {
            near = (string.Join(' ', body.Select(t => t.Text)), found.Score);
            (body, matches, best) = (found.Tokens, found.Matches, found.Best);
        }

        // 28 Dec 2026 (Krish's recordings): "Open Claude" at 0.21 and "Make that bold" at 0.14 were heard right and thrown away, while words that are only
        // spelled like a command are asked about from 0.10. Two words or more that are a command word for word are no worse than those: Block 9 asks.
        var softlyExact = commandMode && exactPhrase && _config.Thresholds.NearPhraseAccept > 0 && Core(body, screen).Count >= 2;

        // 17 Dec 2026 merge: judged on the command's own words. Abhinav's CommandConfidence (no glue, polite or filler words) or ours for "type that"-style
        // recovery phrases and fillers before a command, whichever is higher; a near match (ours) and an exact phrase (his, soft speech) each have their own lower bar.
        var ownWords = Math.Max(commandConfidence,
            best is { IsFull: true } && best.Command.Args["recovery"] is not null ? RecoveryConfidence(speech, normalized)
            : best is { IsFull: true } && WithoutLeadingFillers(speech, normalized, body) is double commandWords ? commandWords
            : 0);
        var bar = near is not null ? _config.Thresholds.NearPhraseMinConfidence : exactPhrase ? _config.Thresholds.ExactCommandConfident : _config.Thresholds.Confident;
        var confident = Score.AtLeast(ownWords, bar);
        // 28 Dec 2026: one unsure word dropped a command, and a word that a hotword pushed into the decode scores low
        // even when it is right. With the talk key held the words are the user's and meant for the app: below the bar
        // the mean of the words decides, and what is still unsure is asked about instead of dropped. Hands-free they may be
        // somebody else's: the mean never makes a command run, only be asked about. Not a recovery command or a setting:
        // those take effect here, before Block 9 could ask.
        var askFirst = false;
        if (!confident && near is null && commandMode && best is { IsFull: true })
        {
            var mean = Math.Max(ownWords, MeanConfidence(speech, normalized));
            if (speech.Activation == Activation.PushToTalk)
            {
                commandConfidence = mean;
                confident = Score.AtLeast(mean, bar);
                askFirst = !confident && (exactPhrase || Score.AtLeast(mean, _config.Thresholds.HeldAskFrom));
            }
            else
            {
                askFirst = Score.AtLeast(mean, _config.Thresholds.HandsFreeAskFrom);
            }
            askFirst = (askFirst || !confident && softlyExact && Score.AtLeast(ownWords, _config.Thresholds.NearPhraseMinConfidence))
                && best.Command.Recovery is null && !PipelineState.IsSetting(best.Command.Action);
        }
        var checks = new ModeChecks(
            KnownPhrase: matches.Count > 0,
            // Nothing matched means nothing to be invalid (example B reports true).
            ValidInState: best is null || best.Command.IsValidIn(screen.ListState),
            // v1 simplification: the whole utterance is the phrase, or it is not said alone.
            SaidAlone: best is { IsFull: true },
            Confident: confident || askFirst);
        var allPass = checks is { KnownPhrase: true, ValidInState: true, SaidAlone: true, Confident: true };

        Mode mode;
        if (body.Count == 0) mode = Mode.Ignore;
        else if (state.Mode == RouterMode.Sleep) mode = allPass ? Mode.Command : Mode.Sleep;
        else if (state.Mode == RouterMode.Spelling) mode = allPass ? Mode.Command : Mode.Spelling;
        else if (escaped || force == Mode.Dictation) mode = Mode.Dictation;
        else if (commandMode) mode = Mode.Command;
        else mode = allPass ? Mode.Command : Mode.Dictation;

        var decision = new ModeDecision
        {
            TMs = clock.NowMs,
            UtteranceId = speech.UtteranceId,
            SnapshotId = screen.SnapshotId,
            Mode = mode,
            NormalizedText = normalized.Text,
            Checks = checks,
            DictationStyle = ResolveStyle(screen, state),
        };
        var unsure = (field == FieldCall.Ask || nearMiss) && mode == Mode.Command && !state.ListeningMode(screen).Equals(Mode.Command);
        return new RouteResult(decision, normalized, body, escaped, mode == Mode.Command ? best : null, allPass, commandMode, unsure, near)
        {
            NearMiss = nearMiss && unsure,
            ExactPhrase = exactPhrase && mode == Mode.Command,
            CommandConfidence = commandConfidence,
            AskFirst = askFirst && mode == Mode.Command,
        };
    }

    /// <summary>
    /// The near-command match for <paramref name="heard"/>: the phrase as tokens (each standing for
    /// the heard words at the same place, for timing), its whole-phrase match and score; or null.
    /// </summary>
    private (List<NormToken> Tokens, IReadOnlyList<PhraseMatch> Matches, PhraseMatch Best, double Score)? Near(
        IReadOnlyList<NormToken> heard, IReadOnlyList<CommandDef> live, int maxNameWords, ScreenSnapshot screen)
    {
        if (heard.Count == 0 || _near.Find(string.Join(' ', heard.Select(t => t.Text)), live) is not { } found) return null;
        var words = found.Phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var said = heard.Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
        // Every word of the phrase was heard, with only a request's words more ("please open chrome
        // for me"): not a misheard word, so the core match and Block 6b judge it as before.
        var request = _config.Routing.RequestOpeners.Concat(_config.Routing.RequestClosers)
            .SelectMany(r => r.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        if (words.All(said.Contains) && said.All(w => words.Contains(w) || request.Contains(w) || _config.PoliteWords.Contains(w))) return null;
        // A word that names a different thing ("close this tab" is no "close this app"): no guess.
        var phraseWords = words.ToHashSet(StringComparer.Ordinal);
        if (said.Any(w => !phraseWords.Contains(w) && _config.Routing.ObjectWords.Contains(w))) return null;
        // A command verb the phrase lacks (14 Dec 2026 live run: "close calculator" became "open
        // calculator", one letter-edit closer than any close command): a different command, no guess.
        if (said.Any(w => !phraseWords.Contains(w) && _config.Routing.CommandVerbs.Contains(w))) return null;
        // A word that asks for something else ("pause it" became "paste it", 29 Dec 2026).
        if (said.Any(w => !phraseWords.Contains(w) && Assist.SlmPlanner.SystemWords.Contains(w))) return null;
        // The name of a thing on the screen ("close the chat" with a Chat button became "close this", 29 Dec 2026): meant is that thing, no guess.
        var joined = $" {string.Join(' ', heard.Select(t => t.Text))} ";
        if (screen.Controls.Any(c => c.Enabled && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.SelectionItem or ControlPattern.Toggle)
                && Text.TextNorm.Parts(c.Name) is { Count: > 0 } name && name.Sum(w => w.Length) >= 4 && !name.All(phraseWords.Contains) && joined.Contains($" {string.Join(' ', name)} ", StringComparison.Ordinal))) return null;
        var tokens = words.Select((w, i) => new NormToken(w, heard[Math.Min(heard.Count - 1, i * heard.Count / words.Length)].WordIndex)).ToList();
        tokens[^1] = tokens[^1] with { WordIndex = heard[^1].WordIndex };
        var matches = Matches(tokens, live, maxNameWords, commandMode: true);
        return PhraseMatcher.Best(matches, screen.ListState) is { IsFull: true } best && best.Command == found.Command
            ? (tokens, matches, best, found.Score) : null;
    }

    /// <summary>
    /// While a text field
    /// has focus, a short utterance whose first word (after fillers and "please") is a command verb
    /// and which names an app the &lt;app&gt; slot knows, or the window ("this", "window"), is a
    /// command, as if no text field were in front. "close notepad", "go to calculator", "restore the
    /// window" are; "open the door to the garden" and "close to the river" are not (no app, no window).
    /// </summary>
    public bool CommandInTextField(IReadOnlyList<NormToken> tokens, ScreenSnapshot screen) => JudgeInTextField(tokens, screen) != FieldCall.Text;

    /// <summary>
    /// Phase 4 (10 Dec 2026, 22:09; "could you shut this notepad tab for me" and "hide the status bar"
    /// were typed into Notepad): words said in a text field are
    /// <list type="bullet">
    /// <item>a command: a command verb first (after fillers and a request form's "could you",
    /// "please"), at most max_command_words, ending at an object (an app, a control on screen, an
    /// object word such as "tab" or "status bar", or "this" / "it"); or a system setting;</item>
    /// <item>a question (<see cref="FieldCall.Ask"/>): a request form ("could you ... for me") with a
    /// command verb, but no such object at the end: Block 9 asks "Do that, or type it?";</item>
    /// <item>text: everything else ("open the door to the garden", "close the window before it
    /// rains", "show this to john tomorrow").</item>
    /// </list>
    /// </summary>
    public FieldCall JudgeInTextField(IReadOnlyList<NormToken> tokens, ScreenSnapshot screen)
    {
        var routing = _config.Routing;
        var words = Core(tokens, screen).Select(t => t.Text).ToList();
        var request = StripRequest(words, routing) || tokens.Any(t => _config.PoliteWords.Contains(t.Text)); // Core already took "please" off
        if (words.Count < 2) return FieldCall.Text;
        var shortEnough = words.Count <= routing.MaxCommandWords;
        if (shortEnough && SystemSetting(words)) return FieldCall.Command;
        if (TextPointing(words, screen) is var pointing and not FieldCall.Text) return pointing;
        if (routing.GoalsInTextFields && words.Count <= routing.MaxCommandWords + 4 && Goal(words)) return FieldCall.Command;
        if (!routing.CommandVerbs.Contains(words[0])) return FieldCall.Text;
        if (shortEnough && EndsAtObject(words, screen)) return FieldCall.Command;
        return request && words.Count <= routing.MaxCommandWords + 4 ? FieldCall.Ask : FieldCall.Text;
    }

    /// <summary>
    /// OCR text pointing (17 Dec 2026): the words OCR last read in the window in front of
    /// <paramref name="ScreenSnapshot"/>, or null when there is no read of it. Set by the host;
    /// memory only.
    /// </summary>
    public Func<ScreenSnapshot, IReadOnlyList<SlmTextLine>?>? ScreenText { get; set; }

    /// <summary>Most words a pointed-at target may have and still be a command in a text field.</summary>
    private const int MaxPointedWords = 6;

    /// <summary>
    /// OCR text pointing in a text field: "click the word Accuracy", "put the cursor after the word
    /// Costs", "click the second results" ends at its object, a place in the text on screen. A
    /// command when the words start with a slm.vision.click_verbs verb (after the request opener
    /// already taken off), say they mean text (a cue word, a quote, a relation, an ordinal or a line),
    /// nothing else follows ("and", "then"), and the target is on screen in the last OCR read.
    /// With no read to check, only words that name text outright ("the word X", a cursor verb) count.
    /// A bare "click Accuracy" is not judged here.
    /// 17 Dec 2026 (review): only click and cursor verbs make it a command outright. With an
    /// everyday verb ("select the word carefully", "tap the word twice", "choose the first report")
    /// it is dictation, unless the target is on screen in the OCR read: then Block 9 asks first.
    /// </summary>
    private FieldCall TextPointing(IReadOnlyList<string> words, ScreenSnapshot screen)
    {
        var verb = _config.Slm.Vision.ClickVerbs
            .Select(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .OrderByDescending(v => v.Length)
            .FirstOrDefault(v => v.Length < words.Count && v.Select((p, i) => words[i] == p).All(x => x));
        if (verb is null) return FieldCall.Text;
        var rest = words.Skip(verb.Length).ToList();
        if (rest.Any(w => w is "and" or "then")) return FieldCall.Text;
        if (TextAnchor.Parse(string.Join(' ', rest)) is not { Explicit: true } request || request.Target.Count > MaxPointedWords) return FieldCall.Text;
        var cursor = verb.Any(w => w is "cursor" or "caret");
        if (cursor) request = request with { NamesText = true };
        var sure = cursor || verb.Any(w => w is "click");
        if (ScreenText?.Invoke(screen) is { Count: > 0 } lines)
            return TextAnchor.Resolve(request, lines, null, TextAnchor.ContentOf(screen)) is null ? FieldCall.Text : sure ? FieldCall.Command : FieldCall.Ask;
        return request.NamesText && sure ? FieldCall.Command : FieldCall.Text;
    }

    /// <summary>Takes a request form's opening and ending off <paramref name="words"/>; true if there was one.</summary>
    private static bool StripRequest(List<string> words, RoutingConfig routing)
    {
        var found = false;
        foreach (var opener in routing.RequestOpeners.OrderByDescending(o => o.Length))
        {
            var parts = opener.Split(' ');
            if (words.Count > parts.Length && words.Take(parts.Length).SequenceEqual(parts, StringComparer.Ordinal))
            {
                words.RemoveRange(0, parts.Length);
                found = true;
                break;
            }
        }
        foreach (var closer in routing.RequestClosers.OrderByDescending(c => c.Length))
        {
            var parts = closer.Split(' ');
            if (words.Count > parts.Length && words.Skip(words.Count - parts.Length).SequenceEqual(parts, StringComparer.Ordinal))
            {
                words.RemoveRange(words.Count - parts.Length, parts.Length);
                found = true;
                break;
            }
        }
        return found;
    }

    /// <summary>
    /// The words after the verb end at what the command acts on: "this" or "it" (right after a verb,
    /// "maximize it", or in at most three
    /// words: "show this to john" is text), an object word ("notepad tab", "the status bar"), an app,
    /// or a control on screen other than the focused field.
    /// </summary>
    private bool EndsAtObject(IReadOnlyList<string> words, ScreenSnapshot screen)
    {
        var rest = words.Skip(1).ToList();
        if (rest.Count == 0) return false;
        if (_config.Routing.WindowWords.Contains(rest[^1])
            && (rest[^1] is not ("this" or "it") || words.Count <= 3 || _config.Routing.CommandVerbs.Contains(words[^2]))) return true;
        if (_config.Routing.ObjectWords.Any(o => EndsWith(rest, o))) return true;
        if (_appNames.Any(app => app.Length > 0 && EndsWith(rest, app))) return true;
        var field = screen.FocusedField?.Name;
        return screen.Controls.Any(c => c.Enabled && c.Name.Length > 0 && c.Name != field && TextNorm.NameParts(c.Name) is { Count: > 0 } name
            && EndsWith(rest, string.Join(' ', name)));
    }

    /// <summary>
    /// routing.goals_in_text_fields (17 Dec 2026, goal bench: with Notepad in front "get rid of
    /// everything i wrote", "silence everything" and "give the calculator the whole screen" were typed
    /// into the note): a goal verb first, then a goal object or an app named anywhere after it.
    /// </summary>
    private bool Goal(IReadOnlyList<string> words)
    {
        var verb = _config.Routing.GoalVerbs
            .Select(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(v => v.Length < words.Count && v.Select((p, i) => words[i] == p).All(x => x))
            .OrderByDescending(v => v.Length)
            .FirstOrDefault();
        if (verb is null) return false;
        var rest = words.Skip(verb.Length).ToList();
        return _config.Routing.GoalObjects.Any(o => Holds(rest, o)) || _appNames.Any(app => app.Length > 0 && Holds(rest, app));
    }

    private static bool Holds(IReadOnlyList<string> words, string phrase)
    {
        var parts = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        for (var i = 0; i + parts.Length <= words.Count; i++)
            if (parts.Select((p, j) => words[i + j] == p).All(x => x)) return true;
        return false;
    }

    private static bool EndsWith(IReadOnlyList<string> words, string phrase)
    {
        var parts = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && words.Count >= parts.Length && words.Skip(words.Count - parts.Length).SequenceEqual(parts, StringComparer.Ordinal);
    }

    private static readonly HashSet<string> SystemVerbs = new(StringComparer.Ordinal) { "turn", "set", "put", "switch", "make", "mute", "unmute", "change", "increase", "decrease", "raise", "lower" };

    private static readonly HashSet<string> SystemWords = new(StringComparer.Ordinal) { "volume", "sound", "brightness", "dark", "mute", "unmute", "louder", "quieter", "dimmer", "brighter" };

    /// <summary>
    /// Phase 3 (10 Dec 2026 desktop run): "turn the volume down", "mute the sound",
    /// "switch to dark mode" with a browser's address bar or a chat box focused: a short phrase that
    /// starts with a verb and names a system setting is a command, not text.
    /// </summary>
    private static bool SystemSetting(IReadOnlyList<string> core) =>
        core.Count is >= 2 and <= 6 && SystemVerbs.Contains(core[0]) && core.Skip(1).Any(SystemWords.Contains)
        || core.Count <= 3 && core[0] is "volume" or "brightness";

    /// <param name="commandMode">
    /// Only then may an &lt;app&gt; slot hold an app the words merely sound like ("open nodepad"):
    /// while dictating, words like that are text, not a question about an app nobody asked for.
    /// </param>
    private IReadOnlyList<PhraseMatch> Matches(IReadOnlyList<NormToken> tokens, IReadOnlyList<CommandDef> live, int maxNameWords, bool commandMode, ScreenSnapshot? screen = null)
    {
        return PhraseMatcher.FindAll(tokens, live, _config.DeicticWords, _appNames, commandMode ? _soundsLikeApps : null, commandMode && screen is not null ? Titled : null)
            // A generic one-word command counts only said on its own: "back" inside "go back to the start" is text.
            .Where(m => m.IsFull || !m.Command.CommandModeOnly)
            .Select(m => m.IsFull && !SlotFits(m, maxNameWords) ? m with { IsFull = false } : m)
            .ToList();

        double? Titled(CommandPattern pattern, string words) =>
            Commands.WindowTitles.For(pattern, words, screen) is { } found ? found.Exact ? 1 : _config.Thresholds.PhoneticScore : null;
    }

    /// <summary>Whether a window of the app is open; true when that is not known.</summary>
    private bool IsOpen(string app, ScreenSnapshot screen)
    {
        var name = TextNorm.Simplify(_config.AppAliases.GetValueOrDefault(app, app));
        return screen.OpenWindows is not { } open || open.Any(w => $" {TextNorm.Simplify(w.App)} ".Contains($" {name} ", StringComparison.Ordinal));
    }

    /// <summary>
    /// A leading escape ("literal", "type") or force-command word ("command"), unless the
    /// whole utterance is itself a command phrase ("command mode").
    /// </summary>
    private Lead LeadOf(IReadOnlyList<NormToken> tokens, IReadOnlyList<CommandDef> live, int maxNameWords)
    {
        if (tokens.Count == 0) return Lead.None;
        var lead = _config.EscapeWords.Contains(tokens[0].Text) ? Lead.Escape
            : _config.ForceCommandWords.Contains(tokens[0].Text) ? Lead.ForceCommand
            : Lead.None;
        return lead != Lead.None && Matches(tokens, live, maxNameWords, commandMode: false).Any(m => m.IsFull) ? Lead.None : lead;
    }

    /// <summary>
    /// The tokens without leading fillers and polite words ("umm", "please"), trailing polite
    /// words ("click send please"), and a
    /// trailing "on / in [the] &lt;focused app&gt;" ("on outlook" while Outlook has focus).
    /// </summary>
    private List<NormToken> Core(IReadOnlyList<NormToken> tokens, ScreenSnapshot screen)
    {
        var start = 0;
        while (start < tokens.Count && (_config.IsFiller(tokens[start].Text) || _config.PoliteWords.Contains(tokens[start].Text))) start++;

        var end = tokens.Count;
        while (end > start && _config.PoliteWords.Contains(tokens[end - 1].Text)) end--;
        var app = TextNorm.Parts(screen.FocusedApp.Name);
        if (app.Count > 0 && end - start > app.Count
            && tokens.Skip(end - app.Count).Take(app.Count).Select(t => t.Text).SequenceEqual(app, StringComparer.Ordinal))
        {
            var cut = end - app.Count;
            if (cut - 1 > start && _config.AppSuffixArticles.Contains(tokens[cut - 1].Text)) cut--;
            if (cut - 1 > start && _config.AppSuffixPrepositions.Contains(tokens[cut - 1].Text)) end = cut - 1;
        }
        return tokens.Skip(start).Take(end - start).ToList();
    }

    /// <summary>
    /// A &lt;control&gt; slot would otherwise swallow every trailing word ("click send when you
    /// are ready"). "Nothing left over" therefore means the slot is no longer than the longest
    /// control name on screen; anything beyond that is left over.
    /// </summary>
    private static bool SlotFits(PhraseMatch match, int maxNameWords) =>
        match.Pattern.Slot != SlotKind.Control || match.SlotTokens.Count <= maxNameWords || Commands.SpokenName.Words(match.SlotText) <= maxNameWords;

    /// <summary>
    /// Speech confidence, except when stammer fragments were merged away and Part 1 gave word
    /// confidences: then the mean confidence of the words that remain. The fragments are what
    /// pulled the utterance score down, and they are no longer part of the command (example C).
    /// </summary>
    /// <summary>
    /// "make it a command", "type that", "scratch that" said as a whole: the least sure word of 3
    /// letters or more. 14 Dec 2026 live run: "Make it a command." came at 0.95 0.14 1.00 0.99, and
    /// "it" alone made it too unsure, so it was held as unsure dictation. These only act on words
    /// already heard, and what they give is judged on those words' own confidence.
    /// </summary>
    public static double RecoveryConfidence(SpeechResult speech, NormalizedUtterance normalized)
    {
        if (speech.Words.Count == 0) return speech.Confidence;
        var confs = normalized.Tokens
            .Where(t => t.Text.Length >= 3)
            .Select(t => t.WordIndex).Distinct()
            .Select(i => i < speech.Words.Count ? speech.Words[i].Conf : null)
            .ToList();
        if (confs.Count == 0 || confs.Any(c => c is null)) return speech.Confidence;
        return Score.Round(confs.Min(c => c!.Value));
    }

    /// <summary>
    /// A command after fillers only ("Mm-hmm. Command mode."): the least sure of the command's own
    /// words. 15 Dec 2026 live run: "Mm-hmm." at 0.27 before "command mode" at 0.90 and 0.97 made
    /// the command unsure, and it was typed. The fillers were never part of the command. Null when
    /// nothing, or something other than fillers, came before the command's words.
    /// </summary>
    private double? WithoutLeadingFillers(SpeechResult speech, NormalizedUtterance normalized, IReadOnlyList<NormToken> body)
    {
        if (speech.Words.Count == 0 || body.Count == 0) return null;
        var first = body[0].WordIndex;
        var before = normalized.Tokens.Where(t => t.WordIndex < first).ToList();
        if (before.Count == 0 || !before.All(t => _config.IsFiller(t.Text))) return null;
        var confs = body.Select(t => t.WordIndex).Distinct().Select(i => i < speech.Words.Count ? speech.Words[i].Conf : null).ToList();
        if (confs.Any(c => c is null)) return null;
        return Score.Round(confs.Min(c => c!.Value));
    }

    public static double RoutingConfidence(SpeechResult speech, NormalizedUtterance normalized)
    {
        if (!normalized.DroppedStammer || speech.Words.Count == 0) return speech.Confidence;
        var confs = normalized.Tokens
            .Select(t => t.WordIndex).Distinct()
            .Select(i => i < speech.Words.Count ? speech.Words[i].Conf : null)
            .ToList();
        if (confs.Count == 0 || confs.Any(c => c is null)) return speech.Confidence;
        return Score.Round(confs.Average(c => c!.Value));
    }

    /// <summary>
    /// 15 Dec 2026 (soft speech): the confidence a command is judged on. Speech confidence is the
    /// weakest word's, so a mumbled "the" or "please" sank "scroll down the page". This is the
    /// weakest word that is not a glue word (matching.glue_words), a polite word or a filler, never
    /// below <see cref="RoutingConfidence"/>; with stammer fragments merged away, the mean of those
    /// words, as RoutingConfidence does. Falls back to RoutingConfidence when no such word is left
    /// or one has no confidence.
    /// </summary>
    public double CommandConfidence(SpeechResult speech, NormalizedUtterance normalized)
    {
        var routing = RoutingConfidence(speech, normalized);
        if (ContentConfidences(speech, normalized) is not { Count: > 0 } confs) return routing;
        return Score.Round(Math.Max(routing, normalized.DroppedStammer ? confs.Average() : confs.Min()));
    }

    /// <summary>28 Dec 2026: the mean of the same words, for a command said with the talk key held; the speech confidence when there are none.</summary>
    private double MeanConfidence(SpeechResult speech, NormalizedUtterance normalized) =>
        ContentConfidences(speech, normalized) is { Count: > 0 } confs ? Score.Round(confs.Average()) : speech.Confidence;

    /// <summary>The confidences of the words that carry meaning; empty when one of them has none.</summary>
    private List<double> ContentConfidences(SpeechResult speech, NormalizedUtterance normalized)
    {
        if (speech.Words.Count == 0) return [];
        var confs = normalized.Tokens
            .Where(t => !_config.Matching.GlueWords.Contains(t.Text) && !_config.PoliteWords.Contains(t.Text) && !_config.IsFiller(t.Text))
            .Select(t => t.WordIndex).Distinct()
            .Select(i => i < speech.Words.Count ? speech.Words[i].Conf : null)
            .ToList();
        return confs.Any(c => c is null) ? [] : [.. confs.OfType<double>()];
    }

    /// <summary>Clean or verbatim: a voice override for this app, else the per-app rules.</summary>
    public DictationStyle ResolveStyle(ScreenSnapshot screen, PipelineState state)
    {
        if (state.StyleOverrides.TryGetValue(screen.FocusedApp.Process, out var chosen)) return chosen;
        if (Dictation.Formatting.DictationMode.For(Modes, screen, Site)?.Style is { } style) return style;
        var rules = _config.DictationStyle;
        if (rules.Verbatim.Contains(screen)) return rules.VerbatimIs;
        if (rules.Clean.Contains(screen)) return rules.CleanIs;
        return rules.Now(rules.Default);
    }
}
