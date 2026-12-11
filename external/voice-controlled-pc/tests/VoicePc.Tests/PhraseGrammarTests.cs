using NUnit.Framework;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Routing.Text;

namespace VoicePc.Tests;

[TestFixture]
public class PhraseGrammarTests
{
    [TestCase("Open Notepad.", "open notepad")]
    [TestCase("Double-click   OK!", "double click ok")]
    [TestCase("What's on screen?", "whats on screen")]
    [TestCase("Set volume to 30%.", "set volume to 30 percent")]
    [TestCase("scroll down three", "scroll down 3")]
    [TestCase("click twenty five", "click 25")]
    [TestCase("one hundred and two", "102")]
    [TestCase("a hundred", "100")]
    [TestCase("two thousand and five", "2005")]
    [TestCase("one two three", "1 2 3")]
    [TestCase("twenty one twenty two", "21 22")]
    [TestCase("switch to edge", "switch to edge")]
    [TestCase("Open Notepad++", "open notepad++")]
    [TestCase("It costs 1.5 dollars", "it costs 1.5 dollars")]
    public void NormalisesForExactMatching(string text, string expected)
    {
        Assert.That(PhraseNormalizer.Normalize(text).Text, Is.EqualTo(expected));
    }

    [Test]
    public void NormalisedTokensPointBackToTheRecognisedWords()
    {
        var phrase = PhraseNormalizer.Normalize("Type twenty five Apples, please.");
        Assert.That(phrase.Text, Is.EqualTo("type 25 apples please"));
        Assert.That(phrase.OriginalFrom(1), Is.EqualTo("twenty five Apples, please."));
        Assert.That(phrase.Slice(1, 2).Text, Is.EqualTo("25 apples"));
        Assert.That(phrase.Slice(1, 2).OriginalWords, Is.EqualTo(new[] { "twenty", "five", "Apples," }));
    }

    [Test]
    public void TemplatesSupportSlotsOptionalPartsAndAlternatives()
    {
        var slots = new SlotTypes();
        var scroll = new PhraseTemplate("scroll {direction} [{count}] [times]");
        Assert.That(scroll.Match(PhraseNormalizer.Normalize("scroll down"), slots).Count(), Is.EqualTo(1));
        Assert.That(scroll.Match(PhraseNormalizer.Normalize("scroll down 3 times"), slots).Single()["count"], Is.EqualTo((2, 1)));
        Assert.That(scroll.Match(PhraseNormalizer.Normalize("scroll sideways"), slots), Is.Empty);

        var minimize = new PhraseTemplate("(minimize|minimise) [the] window");
        Assert.That(minimize.Match(PhraseNormalizer.Normalize("Minimise the window."), slots), Is.Not.Empty);
        Assert.That(minimize.Match(PhraseNormalizer.Normalize("minimize window"), slots), Is.Not.Empty);
        Assert.That(minimize.LiteralCount, Is.EqualTo(2));

        Assert.Throws<FormatException>(() => _ = new PhraseTemplate("scroll [down"));
    }

    [Test]
    public void TemplatesExpandToTheirLiteralPhrasings()
    {
        var expansions = new PhraseTemplate("(start|begin) [numbered] list {text}").Expand()
            .Select(e => string.Join(' ', e.Select(t => t ?? "{}"))).ToList();
        Assert.That(expansions, Is.EquivalentTo(new[]
        {
            "start numbered list {}", "start list {}", "begin numbered list {}", "begin list {}",
        }));
    }

    [Test]
    public void TheMostSpecificTemplateWins()
    {
        var grammar = BuiltInPhrases.CreateGrammar();
        GrammarMatch? Match(string text, RecognitionMode mode = RecognitionMode.Command) => grammar.Match(PhraseNormalizer.Normalize(text), mode);

        Assert.That(Match("start listening")!.Match.Id, Is.EqualTo("listening.start"));   // not "start {app}"
        Assert.That(Match("go to sleep")!.Match.Id, Is.EqualTo("sleep"));                // not "go to {app}"
        Assert.That(Match("start numbered list")!.Match.Id, Is.EqualTo("dictation.list_numbered"));
        Assert.That(Match("press control s")!.Match.Id, Is.EqualTo("keys.press"));       // keys, not an element
        Assert.That(Match("press save")!.Match.Id, Is.EqualTo("element.click"));
        Assert.That(Match("select all")!.Match.Id, Is.EqualTo("edit.select_all"));       // not "select {words}"
        Assert.That(Match("open settings")!.Match.Id, Is.EqualTo("settings.open"));
        Assert.That(Match("open bluetooth settings")!.Match.Slot("setting"), Is.EqualTo("bluetooth"));
        Assert.That(Match("heading two weekly report")!.Match.Slot("text"), Is.EqualTo("weekly report"));
        Assert.That(Match("scroll down three")!.Match.Slot("count"), Is.EqualTo("3"));
        Assert.That(Match("set volume to thirty percent")!.Match.Slot("number"), Is.EqualTo("30"));
        Assert.That(Match("command mode")!.Match.Id, Is.EqualTo("mode.command"));
        Assert.That(Match("pull up chrome please"), Is.Null);
    }

    [Test]
    public void EntriesOnlyMatchInTheirModes()
    {
        var grammar = BuiltInPhrases.CreateGrammar(spelling: true); // spelling is shelved; its phrases opt in
        var done = PhraseNormalizer.Normalize("done");
        Assert.That(grammar.Match(done, RecognitionMode.Spelling)!.Match.Id, Is.EqualTo("spelling.done"));
        Assert.That(grammar.Match(done, RecognitionMode.Dictation), Is.Null);

        var seven = PhraseNormalizer.Normalize("seven");
        Assert.That(grammar.Match(seven, RecognitionMode.Command)!.Match.Id, Is.EqualTo("element.number"));
        Assert.That(grammar.Match(seven, RecognitionMode.Dictation), Is.Null); // a dictated number stays text

        var wake = PhraseNormalizer.Normalize("wake up");
        Assert.That(grammar.Match(wake, RecognitionMode.Sleep)!.Match.Id, Is.EqualTo("wake"));
        Assert.That(grammar.Match(wake, RecognitionMode.Dictation), Is.Null);
    }

    [Test]
    public void OpenSlotsAreExactOnlyWhenTheirVocabularyConfirmsThem()
    {
        var grammar = BuiltInPhrases.CreateGrammar();
        var phrase = PhraseNormalizer.Normalize("Open Notepad");
        Assert.That(grammar.Match(phrase, RecognitionMode.Dictation)!.Exact, Is.False);

        var apps = new AppNameIndex([]);
        grammar.Slots.SetVocabulary("app", apps.Contains);
        Assert.That(grammar.Match(phrase, RecognitionMode.Dictation)!.Exact, Is.True);
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("open the pod bay doors"), RecognitionMode.Dictation)!.Exact, Is.False);

        // Closed slots need no vocabulary; free command text is never exact while dictating.
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("scroll down 3"), RecognitionMode.Dictation)!.Exact, Is.True);
        Assert.That(grammar.Match(PhraseNormalizer.Normalize("search for cheap flights"), RecognitionMode.Dictation)!.Exact, Is.False);
    }

    [Test]
    public void AppNamesCoverTheWaysPeopleSayThem()
    {
        var apps = new AppNameIndex(["Microsoft Edge", "Visual Studio Code", "Spotify", "Uninstall Spotify", "Python 3.13 (64-bit)"], includeWellKnown: false);
        Assert.That(apps.Contains("microsoft edge"), Is.True);
        Assert.That(apps.Contains("edge"), Is.True);
        Assert.That(apps.Contains("spotify"), Is.True);
        Assert.That(apps.Contains("uninstall spotify"), Is.False);
        Assert.That(apps.Contains("python 3.13"), Is.True);
        Assert.That(apps.DisplayNames, Does.Contain("Python 3.13"));

        var wellKnown = new AppNameIndex([]);
        Assert.That(wellKnown.Contains("file explorer"), Is.True);
        Assert.That(wellKnown.Contains("calc"), Is.True);
    }

    [Test]
    public void CommandPhrasesBecomeHotwordsForCommandModeOnly()
    {
        var grammar = BuiltInPhrases.CreateGrammar(spelling: true); // spelling is shelved; its phrases opt in
        var command = GrammarHotwords.ForMode(grammar, RecognitionMode.Command);
        Assert.That(command, Does.Contain("show desktop"));
        Assert.That(command, Does.Contain("Show desktop"));
        Assert.That(command, Does.Contain("switch to"));
        Assert.That(command, Does.Contain("undo"));          // a whole one-word command
        Assert.That(command, Does.Not.Contain("press"));     // a single word cut from "press {element}"
        Assert.That(command, Does.Not.Contain("done"));      // spelling only
        var spelling = GrammarHotwords.ForMode(grammar, RecognitionMode.Spelling);
        Assert.That(spelling, Does.Contain("done"));
    }

    [Test]
    public void WhileDictatingOnlyDictationAndControlPhrasesAreHotwords()
    {
        var grammar = BuiltInPhrases.CreateGrammar();
        var dictation = GrammarHotwords.ForDictation(grammar);
        Assert.That(dictation, Does.Contain("start numbered list"));
        Assert.That(dictation, Does.Contain("Next item"));
        Assert.That(dictation, Does.Contain("bold that"));
        Assert.That(dictation, Does.Contain("command mode"));    // the way out of dictation
        Assert.That(dictation, Does.Contain("go to sleep"));
        Assert.That(dictation, Does.Not.Contain("stop"));        // one word: would pull prose towards it
        Assert.That(dictation, Does.Not.Contain("select"));      // cut from "select {words}"
        Assert.That(dictation, Does.Not.Contain("show desktop")); // a Layer 5 command
        Assert.That(dictation, Does.Not.Contain("switch to"));
        Assert.That(dictation, Does.Not.Contain("done"));        // spelling only

        var asleep = GrammarHotwords.ControlFor(grammar, RecognitionMode.Sleep);
        Assert.That(asleep, Does.Contain("wake up"));
        Assert.That(asleep, Does.Contain("Wake up"));
        Assert.That(asleep, Does.Contain("voice access wake up"));
        Assert.That(asleep, Does.Not.Contain("go to sleep"));
    }

    [TestCase("alpha bravo charlie", "abc")]
    [TestCase("Alpha, Bravo, Charlie.", "abc")]
    [TestCase("cap delta echo", "De")]
    [TestCase("bee see dee", "bcd")]
    [TestCase("one two three", "123")]
    [TestCase("twenty five", "25")]
    [TestCase("A B C", "abc")]
    [TestCase("ABC", "abc")]
    [TestCase("john dot smith at sign example dot com", null)]
    [TestCase("j o h n dot s m i t h at sign", "john.smith@")]
    [TestCase("x ray double you", "xw")]
    [TestCase("space dash underscore question mark", " -_?")]
    [TestCase("Herman", null)]
    public void SpellsLettersDigitsAndSymbols(string text, string? expected)
    {
        string? spelled = SpellingParser.Parse(PhraseNormalizer.Normalize(text), out string? unknown);
        Assert.That(spelled, Is.EqualTo(expected));
        if (expected is null)
        {
            Assert.That(unknown, Is.Not.Null);
        }
    }
}
