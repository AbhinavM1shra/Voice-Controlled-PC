using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>The page Dictation: "Start by itself in a text box" (24 Dec 2026). What the engine makes of it is tested with the engine (DictationChoicesTests).</summary>
public sealed class DictationTests() : PageTest("settings/05-dictation")
{
    private const string Start = "Start by itself in a text box";
    private const string Help = "You don’t need to say dictation mode. A command can sometimes be typed as text.";

    [Fact]
    public void It_starts_by_itself_only_when_the_user_turns_that_on_and_the_file_keeps_it()
    {
        Page((page, voice) =>
        {
            var box = Box(page, Start);
            Assert.Equal((false, true, Help), (box.IsChecked, box.IsEnabled, Row(page, Start).Help));
            Assert.Equal(Start, Hands.NameOf(box));
            Toggle(box);
            Assert.Equal(new VoiceSettings { StartsInTextBoxes = true }, voice.Used[^1]); // and nothing else
            // It is read when the engine starts, and the row says so.
            Assert.True(voice.Used[^1].NeedsRestartFrom(new VoiceSettings()));
            voice.Now = voice.Now with { IsRestarting = true };
            Stage.Wait();
            Assert.Equal(("Starting again…", false), (Row(page, Start).Help, box.IsEnabled));
            voice.Now = voice.Now with { IsRestarting = false };
            Stage.Wait();
            Assert.Equal((Help, true), (Row(page, Start).Help, box.IsEnabled));
        });
        Page((page, voice) =>
        {
            Assert.True(Box(page, Start).IsChecked);
            Toggle(Box(page, Start));
            Assert.Equal(new VoiceSettings(), voice.Used[^1]);
        });
        Page((page, _) => Assert.False(Box(page, Start).IsChecked));
    }

    /// <summary>With pretend data the pages are the design's, which doesn't have it.</summary>
    [Fact]
    public void With_pretend_data_it_is_not_there() => Wpf.Run(() =>
    {
        using var stage = new Stage(new MainView("settings/05-dictation"), 1280, 800);
        Assert.DoesNotContain(Look.All<SettingsRow>(stage.View), r => r.IsVisible && r.Title == Start);
        var shell = ((MainView)stage.View).Shell;
        shell.SearchText = Start;
        Assert.Empty(shell.Results);
    });

    [Fact]
    public void Home_says_how_to_dictate() => Page((page, _) =>
    {
        Assert.Contains(("“Dictation mode”", "Types what you say, until you say “command mode”"), Ideas(page));
        _live!.Shown.StartInTextBoxes.IsOn = true;
        Stage.Wait();
        Assert.Contains(("“See you at 5”", "In a text box, it types what you say"), Ideas(page));
        Assert.DoesNotContain(Ideas(page), i => i.Say == "“Dictation mode”");
        // Dictation is off in Features: then neither would be true.
        _live.Shown.Dictation.IsOn = false;
        Stage.Wait();
        Assert.DoesNotContain(Ideas(page), i => i.Say is "“Dictation mode”" or "“See you at 5”");
    }, other: "settings/01-home", opened: (_, live) => _live = live);

    private LiveSettings? _live;

    private static List<(string Say, string Does)> Ideas(Pages.SettingsPage page) => [.. Look.All<Idea>(page).Where(i => i.IsVisible).Select(i => (i.Say, i.Does))];
}
