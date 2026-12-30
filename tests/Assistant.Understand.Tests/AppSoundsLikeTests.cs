using Assistant.Contracts;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Review of 9 Dec, issue 3: on the laptop Parakeet wrote "open nodepad" for "open notepad", and
/// the &lt;app&gt; slot took only exact app names, so the command was dropped. Like control names
/// ("click sand" finds Send), an app name now has a sounds-like fallback in command mode: the one
/// known app the words match but for spacing, sound like (phonetic key) or are spelled close to
/// (similarity at control_accept). A sounds-like app scores phonetic_score, so Block 9 asks first.
/// </summary>
public class AppSoundsLikeTests
{
    private static Run CommandMode(UnderstandData? data = null)
    {
        var run = new Run(data: data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static string App(Intent intent) => intent.Args["app"]!.GetValue<string>();

    [Theory]
    [InlineData("open nodepad | 0.9", "notepad", "nodepad")]        // d for t: the same sound (NTPT)
    [InlineData("open notpad | 0.9", "notepad", "notpad")]          // a letter missing
    [InlineData("switch to world | 0.9", "word", "world")]          // a letter more
    [InlineData("open ward | 0.9", "word", "ward")]                 // the same sound (WRT)
    [InlineData("launch power pint | 0.9", "powerpoint", "power pint")]
    public void A_misheard_app_name_finds_the_app_it_sounds_like(string line, string app, string heard)
    {
        var (decision, intent) = CommandMode().Say(line);

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(app, App(intent));
        Assert.Equal(heard, intent.Args["heard_app"]!.GetValue<string>());
    }

    [Fact]
    public void A_sounds_like_app_scores_phonetic_score_so_Block_9_asks_before_opening()
    {
        var (_, intent) = CommandMode().Say("open nodepad | 0.95");

        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Equal(Run.Data.Config.Thresholds.PhoneticScore, intent.Args["match_score"]!.GetValue<double>());
        Assert.Equal(Math.Round(0.95 * Run.Data.Config.Thresholds.PhoneticScore, 4), intent.Confidence, 4);
        Assert.True(intent.Confidence < 0.85); // Block 9 runs at 0.85 and asks from 0.60
    }

    [Fact]
    public void An_app_name_split_in_two_is_the_app_itself()
    {
        var (_, intent) = CommandMode().Say("open note pad | 0.95");

        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Equal("notepad", App(intent));
        Assert.Equal(0.95, intent.Confidence);
    }

    [Fact]
    public void An_exact_app_name_is_used_as_heard_at_full_score()
    {
        var (_, intent) = CommandMode().Say("open word | 0.95");

        Assert.NotNull(intent);
        Assert.Equal("word", App(intent));
        Assert.Equal(0.95, intent.Confidence);
        Assert.Null(intent.Args["heard_app"]);
    }

    [Theory]
    [InlineData("open your heart | 0.95")] // no app sounds like it
    [InlineData("open obs studio | 0.95")] // an app this machine does not know
    [InlineData("open the door | 0.95")]
    [InlineData("open a new window | 0.95")] // it has the sounds of OneNote (28 Dec 2026)
    [InlineData("open a new note | 0.95")]
    [InlineData("open videos | 0.95")] // and this those of Photos
    [InlineData("switch to files | 0.95")]
    public void Words_that_sound_like_no_app_are_still_not_a_command(string line)
    {
        var (_, intent) = CommandMode().Say(line);

        // A command that is only spelled like it may be asked about ("open a new note": "open a new document"), as Block 9 always does with those.
        Assert.True(intent!.Kind == IntentKind.None || intent.Args[UnderstandPipeline.NearHeardArg] is not null, intent.ToString());
    }

    [Fact]
    public void Two_apps_that_sound_alike_are_not_guessed_between()
    {
        var withApps = Run.Data.WithApps(["Kodi", "Codi"]); // both KT

        var (_, intent) = CommandMode(withApps).Say("open kody | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void An_app_that_is_not_installed_is_only_meant_by_its_name()
    {
        var withApps = Run.Data.WithApps(["Notepad", "Microsoft Word"]);

        var guess = CommandMode(withApps).Say("open sky p | 0.95").Intent!;
        Assert.True(guess.Kind == IntentKind.None || guess.Args[UnderstandPipeline.NearHeardArg] is not null); // asked about at most
        Assert.Equal("skype", App(CommandMode(withApps).Say("open skype | 0.95").Intent!));
        Assert.Equal("onenote", App(CommandMode(withApps).Say("open one note | 0.95").Intent!)); // the name, written another way
        Assert.Equal("word", App(CommandMode(withApps).Say("open ward | 0.95").Intent!)); // "Microsoft Word" is there
    }

    [Fact]
    public void Installed_apps_have_the_fallback_too()
    {
        var withApps = Run.Data.WithApps(["Visual Studio Code"]);

        var (_, intent) = CommandMode(withApps).Say("open visual studio coat | 0.95");

        Assert.Equal("visual studio code", App(intent!));
    }

    [Fact]
    public void While_dictating_only_an_exact_app_name_makes_a_command()
    {
        // The words would otherwise be lost to a question about an app nobody asked for.
        var (decision, intent) = new Run().Say("open nodepad | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Fact]
    public void A_sounds_like_app_works_in_a_chain()
    {
        var results = CommandMode().SayAll("open nodepad and switch to word | 0.95");

        Assert.Equal([IntentAction.OpenApp, IntentAction.SwitchApp], results.Select(r => r.Intent!.Action));
        Assert.Equal("notepad", App(results[0].Intent!));
    }
}
