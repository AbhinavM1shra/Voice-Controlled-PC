using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Voice;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 4, step 8: the pages as the real app shows them, with something in each list, and the windows that are not in the
/// design. AccessTests looks at the same things in the design's own screens.
/// </summary>
public sealed class RealPagesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string> Places =>
        ["settings/02-activity", "settings/03-features", "settings/04-general", "settings/05-dictation", "settings/06-your-words", "settings/07-face-and-hands", "settings/08-permissions", "settings/09-privacy", "settings/12-your-words-apps", "settings/13-your-words-fixes", "settings/14-your-words-my-phrases", "talk-key", "app-name", "import", "edit", "gestures"];

    [Theory]
    [MemberData(nameof(Places))]
    public void Everything_has_a_name_and_Tab_reaches_it(string place) => In(place, window =>
    {
        var wrong = new List<string>();
        var controls = Look.All<Control>(window).Where(c => c is ButtonBase or TextBox or ComboBox or TabItem or ListBox && c.IsVisible && c is not RepeatButton && c.TemplatedParent is not (ComboBox or ScrollBar)).ToList();
        Assert.NotEmpty(controls);
        foreach (var control in controls)
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(control);
            if (string.IsNullOrWhiteSpace(peer.GetName())) wrong.Add($"a {control.GetType().Name} has no name");
        }
        // Two buttons that do different things are told apart by their name, or by the row they are in.
        wrong.AddRange(controls.OfType<Button>().GroupBy(b => $"{NameOf(b)}|{HelpOf(b)}").Where(g => g.Count() > 1).Select(g => $"{g.Count()} buttons are \"{g.Key}\""));

        var stops = controls.Where(c => c is { Focusable: true, IsTabStop: true, IsEnabled: true } and not (TabItem { IsSelected: false } or RadioButton { IsChecked: false })).ToList();
        if (Keyboard.FocusedElement is null or Window) Press(Key.Tab);
        var visited = new List<Control>();
        for (var i = 0; i < stops.Count + 8 && Keyboard.FocusedElement is Control now && !visited.Contains(now); i++)
        {
            visited.Add(now);
            Press(Key.Tab);
        }
        wrong.AddRange(stops.Except(visited).Select(c => $"Tab does not reach {NameOf(c)}"));
        Assert.Equal([], wrong);
    });

    [Theory]
    [InlineData("talk-key", "Right Shift")]
    [InlineData("app-name", "Search your apps")]
    [InlineData("import", "Cancel")]
    [InlineData("edit", "How it’s written")]
    public void A_window_starts_at_its_first_control_and_Esc_closes_it(string place, string first)
    {
        var closed = false;
        In(place, window =>
        {
            window.Closed += (_, _) => closed = true;
            Assert.Equal(first, Focused);
            Press(Key.Escape);
        });
        Assert.True(closed);
    }

    /// <summary>All eight talk keys, for a keyboard where Right Alt types nothing. A list in a window may scroll, the window itself does not.</summary>
    [Theory]
    [InlineData("talk-key")]
    [InlineData("app-name")]
    [InlineData("import")]
    [InlineData("edit")]
    public void A_window_is_high_enough(string place) => In(place, window =>
    {
        var whole = Look.All<ScrollViewer>(window).First();
        Assert.True(whole.ScrollableHeight == 0, $"{whole.ScrollableHeight:0} too low");
    });

    [Fact]
    public void A_window_that_is_too_low_for_what_is_in_it_grows() => Wpf.Run(() =>
    {
        var view = new TalkKeyView { DataContext = new TalkKeyViewModel(new Choice([.. TalkKeys.All.Select(k => (k, k))], "F9"), TalkKeys.All) };
        var window = new DialogWindow("talk-key", view, new Size(560, 300));
        InWindow(window, () =>
        {
            Stage.Wait();
            Assert.Equal(0, ((ScrollViewer)view.Inside!).ScrollableHeight);
            Assert.InRange(window.Height, 450, 560);
        });
    });

    /// <summary>A word that is changed while the engine is on its way from one start to the next is not lost, and the next one has it.</summary>
    [Fact]
    public async Task Words_can_be_changed_while_the_engine_starts_again()
    {
        var files = new UserFiles(_folder);
        var starts = 0;
        var go = new TaskCompletionSource();
        var voice = new RealVoice((_, print) =>
        {
            starts++;
            return VoiceTests.Made(print, _ => starts > 1 ? go.Task : Task.CompletedTask);
        }, new VoiceSettings(), files: files) { Quiet = TimeSpan.FromMilliseconds(20), IsBusy = _ => false };
        voice.Start();
        await VoiceTests.Until(() => voice.Now.State == VoiceState.Ready);
        Assert.Null(await voice.YourWords.AddAsync(new Word("Raunak", "rownak")));
        voice.Use(new VoiceSettings(IgnoreOthers: false));
        await VoiceTests.Until(() => starts == 2);
        Assert.Null(await voice.YourWords.AddAsync(new Word("Karthik")));
        Assert.Null(await voice.YourWords.ChangeAsync("Raunak", new Word("Raunaq", "rownak")));
        voice.YourWords.Remove(new Word("Karthik"));
        await VoiceTests.Until(() => voice.YourWords.Now.Words is [{ Text: "Raunaq" }]);
        Assert.True(voice.Now.IsRestarting);
        go.SetResult();
        await VoiceTests.Until(() => voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        await voice.StopAsync();
        Assert.Equal(["Raunaq"], new UserFiles(_folder).Words.Terms.Select(t => t.Term));
    }

    /// <summary>The page, or the window on top, in a real window with the keyboard.</summary>
    private void In(string place, Action<Window> check)
    {
        var files = new UserFiles(_folder);
        files.Words.Add("Raunak", ["rownak"], learned: true);
        files.Words.Add("Karthik", ["car tick"]);
        files.Corrections.Record([new("Deepika", "dipika"), new("Priyanka", "prianka")]);
        files.Phrases.Save("start new number list", "list_start_numbered");
        files.Phrases.Save("make louder", "volume_up");
        files.Apps.Set(null, new("Notepad", "notes"));
        files.Apps.Set(null, new("Word", "letters"));
        files.Activity.Put(new ActivityEntry("a", DateTimeOffset.Now, "Typed 2 words in Notepad", "hello there", Text: "Hello there."));
        files.Activity.Put(new ActivityEntry("b", DateTimeOffset.Now.AddDays(-1), "Typed 1 word in Word", "thanks", Text: "Thanks."));
        var lists = new RealYourWords(files, _ => { }, () => AppIndex.Build([], new Dictionary<string, string>()));
        lists.SavedAsync().Wait();
        Wpf.Run(() =>
        {
            var voice = new FakeVoice(VoiceState.Ready) { YourWords = lists, Activity = new RealActivity(files) };
            voice.PlugIn(new MicrophoneChoice("{b}", "Microphone Array"));
            Window window = place.StartsWith("settings/", StringComparison.Ordinal)
                ? new MainWindow(new MainView(place, new PretendApp(), voice, new LiveSettings(SettingsFile.Open(Path.Combine(_folder, "settings.json")), voice))) : OwnVoiceTests.OnTop(place);
            using var errors = new WpfErrors();
            InWindow(window, () =>
            {
                Stage.Wait();
                check(window);
            });
            errors.AssertNone();
        });
        files.Saved.Wait();
        files.Activity.Dispose();
    }
}
