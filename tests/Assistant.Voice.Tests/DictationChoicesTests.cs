using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Voice.Tests;

/// <summary>Stage 4, step 3: how the user wants dictation typed, in place of what data/ says. The settings are the real ones.</summary>
public class DictationChoicesTests
{
    private static readonly UnderstandData Data = UnderstandData.Load();
    private static readonly DictationChoices AtFirst = new(TidyDocuments: true, TidyEditors: false, IndianNumbers: false, LearnCorrections: true);

    [Theory]
    [InlineData("WINWORD.EXE", "Word", FieldKind.RichText)]
    [InlineData("OUTLOOK.EXE", "Outlook", FieldKind.RichText)]
    [InlineData("chrome.exe", "Chrome", FieldKind.PlainText)]
    [InlineData("notepad.exe", "Notepad", FieldKind.PlainText)] // everything data/ doesn't name
    public void Documents_are_tidied_or_word_for_word(string process, string app, FieldKind field)
    {
        const string said = "um send the report on um Friday";
        const string tidy = "Send the report on Friday.", exact = "um send the report on um Friday";
        Assert.Equal(tidy, Typed(AtFirst, said, process, app, field));
        Assert.Equal(exact, Typed(AtFirst with { TidyDocuments = false }, said, process, app, field));
        // The other choice is not theirs, and both at once are possible.
        Assert.Equal(tidy, Typed(AtFirst with { TidyEditors = true }, said, process, app, field));
        Assert.Equal(exact, Typed(AtFirst with { TidyDocuments = false, TidyEditors = true }, said, process, app, field));
    }

    [Theory]
    [InlineData("Code.exe", "Visual Studio Code", FieldKind.Code, "Send the report on Friday.")]
    [InlineData("devenv.exe", "Visual Studio", FieldKind.Code, "Send the report on Friday.")]
    [InlineData("chrome.exe", "Chrome", FieldKind.Code, "Send the report on Friday.")] // an editor on a web page
    [InlineData("WindowsTerminal.exe", "Windows Terminal", FieldKind.Terminal, "send the report on Friday")] // never a full stop or a capital
    public void Editors_are_word_for_word_or_tidied(string process, string app, FieldKind field, string tidy)
    {
        const string said = "um send the report on um Friday";
        Assert.Equal(said, Typed(AtFirst, said, process, app, field));
        Assert.Equal(said, Typed(AtFirst with { TidyDocuments = false }, said, process, app, field));
        Assert.Equal(tidy, Typed(AtFirst with { TidyEditors = true }, said, process, app, field));
        Assert.Equal(tidy, Typed(AtFirst with { TidyDocuments = false, TidyEditors = true }, said, process, app, field));
    }

    [Theory]
    [InlineData(false, "We sold 1,250,000 units.")]
    [InlineData(true, "We sold 12,50,000 units.")]
    public void Large_numbers_are_grouped_as_the_user_wants(bool indian, string typed)
    {
        Assert.Equal(typed, Typed(AtFirst with { IndianNumbers = indian }, "we sold one million two hundred and fifty thousand units", "WINWORD.EXE", "Word", FieldKind.RichText));
        // Rupees always the Indian way.
        Assert.Equal("It costs ₹12,50,000.", Typed(AtFirst with { IndianNumbers = indian }, "it costs one million two hundred and fifty thousand rupees", "WINWORD.EXE", "Word", FieldKind.RichText));
    }

    [Fact]
    public void Without_a_choice_and_with_the_first_ones_everything_is_as_in_data()
    {
        var chosen = AtFirst.In(Data);
        Assert.Equal(Data.Config.DictationStyle, chosen.Config.DictationStyle);
        Assert.Equal(Data.Config.Dictation, chosen.Config.Dictation);
        Assert.Equal(Data.Formatting.IndianGrouping, chosen.Formatting.IndianGrouping);
        Assert.Equal(Data.Formatting.Modes, chosen.Formatting.Modes);
        Assert.Equal(Data.Config.Routing, chosen.Config.Routing);
        Assert.False((AtFirst with { LearnCorrections = false }).In(Data).Config.Dictation.LearnCorrections);
        Assert.Null(VoiceOptions.Parse([]).Dictation); // the console
    }

    /// <summary>The switch "Start by itself in a text box": with it a sentence is typed there, and only there. Off, it takes "dictation mode".</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_text_box_starts_dictation_only_when_the_user_wants_that(bool wanted)
    {
        const string sentence = "send the report on Friday";
        var pipeline = new UnderstandPipeline((AtFirst with { StartsInTextBoxes = wanted }).In(Data), new SystemClock());
        Assert.Equal(wanted ? "Send the report on Friday." : null, Text(sentence, "Text"));
        Assert.Null(Text(sentence, null)); // no text box
        // A command is still a command there.
        Assert.Equal(IntentAction.OpenApp, Said("open notepad", "Text").Action);
        // "Dictation mode" is as it was: said anywhere, and in every app when only it decides.
        Assert.Equal(IntentAction.SetMode, Said("dictation mode", null).Action);
        Assert.Equal("Send the report on Friday.", Text(sentence, null));
        Assert.Equal("Send the report on Friday.", Text(sentence, "Text"));
        Assert.Equal(IntentAction.SetMode, Said("command mode", "Text").Action);
        Assert.Null(Text(sentence, "Text"));
        // Another text box: there it starts by itself again.
        Assert.Equal(wanted ? "Send the report on Friday." : null, Text(sentence, "Subject"));

        string? Text(string said, string? box) => Said(said, box) is { Kind: IntentKind.Dictation } typed ? typed.Args["text"]!.GetValue<string>() : null;
        Intent Said(string said, string? box) => pipeline.Process(Speech(said), On("notepad.exe", "Notepad", FieldKind.PlainText, box)).intent!;
    }

    /// <summary>Dictation is off in Features: then no text box starts it, and what is said there stays a command.</summary>
    [Fact]
    public void Without_dictation_no_text_box_starts_it()
    {
        var data = new FeatureChoices(Dictation: false).In((AtFirst with { StartsInTextBoxes = true }).In(Data));
        Assert.False(data.Config.Routing.ModeFollowsFocus);
        Assert.Equal(Mode.Command, new UnderstandPipeline(data, new SystemClock()).State.ListeningMode(On("notepad.exe", "Notepad", FieldKind.PlainText)));
    }

    private static ScreenSnapshot On(string process, string app, FieldKind field, string? box = "Text") => ScreenReading.Empty(1, 0) with
    {
        FocusedApp = new FocusedApp(process, app, app),
        FocusedField = box is null ? null : new FocusedField(box, "Edit", field, false),
    };

    private static SpeechResult Speech(string said) => new()
    {
        TMs = 1000, UtteranceId = 1, Text = said, Confidence = 0.97, Words = [.. said.Split(' ').Select((w, i) => new WordInfo(w, i * 200, i * 200 + 180, 0.97))], Activation = Activation.PushToTalk,
        EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "typed",
    };

    private static string Typed(DictationChoices choices, string said, string process, string app, FieldKind field)
    {
        var pipeline = new UnderstandPipeline(choices.In(Data), new SystemClock()) { State = { ModeFollowsFocus = true } }; // a text field: dictation
        return pipeline.Process(Speech(said), On(process, app, field)).intent!.Args["text"]!.GetValue<string>();
    }
}
