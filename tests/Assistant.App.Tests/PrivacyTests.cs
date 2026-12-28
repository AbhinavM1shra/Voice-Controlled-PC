using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.Theme;
using Assistant.Voice;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Part A, step 5: the page Privacy. What is in the copy, and what is gone after "Forget", is in MyDataTests.</summary>
public sealed class PrivacyTests() : PageTest("settings/09-privacy")
{
    [Fact]
    public void Two_settings_are_the_same_as_on_the_pages_activity_and_dictation() => Page((page, voice) =>
    {
        var shell = Shell(page);
        Assert.Equal("Learns a name after you correct it the same way twice", Row(page, "Words you correct").Help); // the same words as in set-up
        Assert.Equal(("When the list is kept", false), (Row(page, "What it did").Help, Look.All<ComboBox>(page).Single().IsEnabled));
        Toggle(Box(page, "Words you correct"));
        Assert.False(voice.Used[^1].LearnCorrections);
        shell.Open("settings/05-dictation");
        Stage.Wait();
        Assert.False(Box(shell.Current.View, "Learn names you correct").IsChecked);
        shell.Open("settings/02-activity");
        Stage.Wait();
        Toggle(Box(shell.Current.View, "Keep this list"));
        shell.Open("settings/09-privacy");
        Stage.Wait();
        var days = Look.All<ComboBox>(shell.Current.View).Single();
        Assert.True(days.IsEnabled);
        days.SelectedIndex = days.Items.Count - 1;
        shell.Open("settings/02-activity");
        Stage.Wait();
        Assert.Equal(days.SelectedItem.ToString(), Look.All<ComboBox>(shell.Current.View).Single(c => c.IsVisible && c.Items.Count == days.Items.Count && c.SelectedItem?.ToString()?.EndsWith("days", StringComparison.Ordinal) == true).SelectedItem.ToString());
    });

    [Fact]
    public void Nothing_is_offered_that_is_not_true() => Page((page, _) =>
    {
        Assert.DoesNotContain(Look.All<SettingsRow>(page).Where(r => r.IsVisible), r => r.Title == "Recordings of your voice"); // it makes none
        var train = Look.All<CheckBox>(Row(page, "Use my data to train your models")).Single();
        Assert.Equal((false, false), (train.IsChecked, train.IsEnabled));
        Assert.Equal("Coming later", Row(page, "Use my data to train your models").Help);
        Assert.Equal("Coming later", Row(page, "Update checks").Help);
    });

    [Theory]
    [InlineData(null, "Saved")]
    [InlineData("The disk is full.", "It could not be saved. The disk is full.")]
    public void Save_a_copy_asks_where_and_says_how_it_went(string? problem, string says)
    {
        var (save, asked) = (Files.Save, new List<string>());
        try
        {
            Page((page, voice) =>
            {
                voice.Problem = problem;
                Files.Save = (_, name, _) =>
                {
                    asked.Add(name);
                    return asked.Count == 1 ? null : "x.zip"; // the first time the user changes their mind
                };
                Click(Called(page, "Save a copy"));
                Stage.Wait();
                Assert.Empty(voice.Asked);
                Click(Called(page, "Save a copy"));
                Wait(() => Row(page, "Take a copy").Help == says);
                Assert.Equal(["save a copy in x.zip"], voice.Asked);
                Assert.Equal("Voice control copy.zip", asked[0]);
            });
        }
        finally
        {
            Files.Save = save;
        }
    }

    [Fact]
    public void Forget_says_what_goes_and_asks_first()
    {
        var show = Windows.ShowOnTop;
        try
        {
            Page((page, voice) =>
            {
                var press = "Cancel";
                Windows.ShowOnTop = opened => InWindow(opened, () =>
                {
                    var view = (AskView)opened.Content;
                    var words = string.Join(' ', Look.All<TextBlock>(view).Select(t => t.Text));
                    foreach (var part in (string[])["words", "fixes", "phrases", "short names", "Activity", "head and face", "Your settings stay", "can’t be undone"]) Assert.Contains(part, words);
                    Click(Called(view, press));
                });
                Click(Called(page, "Forget"));
                Stage.Wait();
                Assert.Empty(voice.Asked);
                press = "Forget";
                Click(Called(page, "Forget"));
                Wait(() => Row(page, "Forget everything it learned").Help == "All of it is gone");
                Assert.Equal(["forget everything"], voice.Asked);
            });
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
    }

    /// <summary>The engine has some of it in its memory, so it starts again; the user's settings are the same after it.</summary>
    [Fact]
    public async Task Forgetting_starts_the_engine_again_with_the_same_settings()
    {
        var files = new UserFiles(Folder);
        files.Words.Add("Raunak", ["rownak"]);
        var started = new List<VoiceSettings>();
        var voice = new RealVoice((s, print) =>
        {
            started.Add(s);
            print("heard: my secret words");
            return VoiceTests.Made(print, _ => Task.CompletedTask);
        }, new VoiceSettings { IndianNumbers = true }, files: files) { IsBusy = _ => false };
        voice.Start();
        await VoiceTests.Until(() => voice.Now.State == VoiceState.Ready);
        Assert.Null(await voice.ForgetEverythingAsync());
        await VoiceTests.Until(() => started.Count == 2 && voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        Assert.True(started[1].IndianNumbers);
        Assert.Empty(voice.YourWords.Now.Words);
        Assert.Single(voice.Lines, l => l.Contains("secret", StringComparison.Ordinal)); // only the new engine's own
        await voice.StopAsync();
        Assert.Empty(Directory.GetFiles(Folder));
    }

    private static ViewModels.ShellViewModel Shell(System.Windows.DependencyObject page)
    {
        while (page is not MainView) page = System.Windows.Media.VisualTreeHelper.GetParent(page);
        return ((MainView)page).Shell;
    }
}
