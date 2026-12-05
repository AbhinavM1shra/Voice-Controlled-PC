using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Routing;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation;

/// <summary>
/// Block 7: dictated text -> a type_text intent.
/// STUB (build step 4): types the verbatim words, dropping only the escape word.
/// Filler/repeat/self-correction cleanup, the meaning guard and punctuation come in step 5.
/// </summary>
public sealed class DictationEngine(UnderstandConfig config)
{
    public Intent Build(RouteResult route, SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock)
    {
        var words = TextNorm.SourceWords(speech);
        var removed = new List<RemovedSpan>();
        var keep = Enumerable.Repeat(true, words.Count).ToArray();
        if (route.Escaped)
        {
            var index = route.Normalized.Tokens[0].WordIndex;
            keep[index] = false;
            removed.Add(new RemovedSpan { Text = words[index], Kind = RemovalKind.EscapeWord, WordIndex = [index, index] });
        }

        var kept = Enumerable.Range(0, words.Count).Where(i => keep[i]).ToList();
        var args = new DictationArgs
        {
            Text = string.Join(' ', kept.Select(i => words[i])),
            Verbatim = speech.Text,
            Removed = removed,
            Highlight = [],
            Format = screen.FocusedField?.Kind ?? FieldKind.Other,
        };
        _ = config; // used by the full engine in step 5
        return IntentFactory.Make(speech, screen, intentId, clock, IntentKind.Dictation, IntentAction.TypeText,
            Targets.FocusedField(screen), IntentArgs.From(args), speech.Confidence, Timing.Span(speech, kept));
    }
}

/// <summary>Spelling mode. STUB: joins the spoken letters ("k r i s" -> "kris").</summary>
public sealed class SpellingEngine
{
    public Intent Build(SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock)
    {
        var words = TextNorm.SourceWords(speech);
        var args = new DictationArgs
        {
            Text = string.Concat(words.SelectMany(TextNorm.Parts)),
            Verbatim = speech.Text,
            Removed = [],
            Highlight = [],
            Format = screen.FocusedField?.Kind ?? FieldKind.Other,
        };
        return IntentFactory.Make(speech, screen, intentId, clock, IntentKind.Dictation, IntentAction.TypeText,
            Targets.FocusedField(screen), IntentArgs.From(args), speech.Confidence,
            Timing.Span(speech, Enumerable.Range(0, words.Count)));
    }
}
