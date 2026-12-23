using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Stage 3, step 5: in the real app, what is not connected yet is turned off and says so, and nothing is made up.</summary>
public sealed class LaterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("settings/10-updates")]
    public void A_page_with_nothing_connected_says_so_and_is_off(string screen) => Real(screen, stage =>
    {
        var page = Look.All<Pages.SettingsPage>(stage.View).Single();
        Assert.Equal("Coming later. This page shows examples and changes nothing yet.", Look.All<Note>(page).First().Text);
        Assert.NotEmpty(Controls(page));
        Assert.All(Controls(page), c => Assert.False(c.IsEnabled, AutomationProperties.GetName(c)));
        // The arrow keys can still scroll it.
        Assert.True(Look.All<ScrollViewer>(page).First(s => s.Name == "Scroller").Focusable);
    });

    [Theory]
    [InlineData("settings/01-home", "")]
    [InlineData("settings/03-features", "Longer requests|Face and hands|Dictation|Point and say “click this”|Lists and bold by voice")]
    [InlineData("settings/07-face-and-hands", "Camera|Turn off when no one’s there|Change gestures|Point with your head|Face gestures|Hand gestures|Click by holding still|Steadiness")]
    [InlineData("settings/08-permissions", "Change|Change")]
    [InlineData("settings/09-privacy", "Words you correct|Save a copy|Forget")]
    [InlineData("settings/02-activity", "Search what it did|All|Commands|Dictation|Keep this list|Save|Delete")]
    [InlineData("settings/06-your-words", "Words|Apps|Fixes|My phrases|Name or word|How it sounds, if it’s unusual|Add|Import|Save")]
    [InlineData("settings/05-dictation", "Tidy|Word for word|Tidy|Word for word|Large numbers|Learn names you correct")]
    [InlineData("settings/04-general", "Test|Microphone|Change|Hands-free|Ignore other people’s voices|Sounds|Windows|Light|Dark")]
    public void Of_the_other_pages_only_what_is_connected_works(string screen, string works) => Real(screen, stage =>
    {
        var page = Look.All<Pages.SettingsPage>(stage.View).Single();
        // With face and hands off, that is why its buttons are.
        var note = Look.All<Note>(page).SingleOrDefault()?.Text;
        Assert.Equal(screen == "settings/07-face-and-hands" ? "Face and hands is off. You can turn it on in Features." : null, note);
        Assert.Equal(works, string.Join('|', Controls(page).Where(c => c is { IsEnabled: true, IsVisible: true }).Select(Hands.NameOf)));
        var off = Controls(page).Where(c => !c.IsEnabled).ToList();
        Assert.Equal(screen == "settings/06-your-words", off.Count == 0);
        // Each of them says why: the row it is in, or a button by itself.
        var rows = Look.All<SettingsRow>(page).Where(r => r.Help is "Coming later" or "When the list is kept").ToList();
        Assert.All(off, c => Assert.True(Hands.HelpOf(c).EndsWith("Coming later", StringComparison.Ordinal) || rows.Any(r => Controls(r).Contains(c)) || note is not null, Hands.NameOf(c)));
        Assert.All(rows, r => Assert.DoesNotContain(Controls(r), c => c.IsEnabled));
    });

    [Fact]
    public void Nothing_on_home_is_made_up() => Real("settings/01-home", stage =>
    {
        var texts = Look.All<TextBlock>(stage.View).Select(t => t.Text).ToList();
        Assert.Contains(texts, t => t is "Good morning" or "Good afternoon" or "Good evening");
        Assert.DoesNotContain("Longer requests", texts);
        Assert.Empty(Look.All<ProgressBar>(stage.View));
        Assert.Contains($"Version {typeof(App).Assembly.GetName().Version!.ToString(3)}", texts);
        Assert.All((string[])["Practise again", "Check again"], words =>
        {
            var button = Hands.Called(stage.View, words);
            Assert.Equal((false, (object)"Coming later", true), (button.IsEnabled, button.ToolTip, ToolTipService.GetShowOnDisabled(button)));
        });
    });

    [Theory]
    [InlineData(3, "Good evening")]
    [InlineData(4, "Good morning")]
    [InlineData(11, "Good morning")]
    [InlineData(12, "Good afternoon")]
    [InlineData(16, "Good afternoon")]
    [InlineData(17, "Good evening")]
    [InlineData(23, "Good evening")]
    public void The_greeting_fits_the_time(int hour, string words) => Assert.Equal(words, HomeViewModel.GreetingAt(new DateTime(2026, 12, 23, hour, 59, 0)));

    /// <summary>Nobody is signed in: no name, no page for it, and the search doesn't find its settings.</summary>
    [Fact]
    public void There_is_no_made_up_person() => Wpf.Run(() =>
    {
        var voice = new FakeVoice(VoiceState.Ready);
        var app = new LiveApp(voice, Settings(voice), null, _ => { });
        try
        {
            var view = app.Window.View;
            using var stage = new Detached(view);
            foreach (var page in view.Shell.Pages)
            {
                view.Shell.Open(page);
                for (var tab = 0; tab < (page.Name == "Your words" ? 4 : 1); tab++)
                {
                    if (page.Name == "Your words") view.Shell.Open(YourWordsViewModel.Screens[tab]);
                    stage.Layout();
                    Assert.DoesNotContain(Look.All<TextBlock>(view), t => t.Text.Contains("Priya", StringComparison.Ordinal));
                }
            }
            Assert.Equal(10, view.Shell.Pages.Count);
            // With pretend data this finds "Use Windows PIN, face or fingerprint" on the profile's page.
            view.Shell.SearchText = "windows pin";
            Assert.Empty(view.Shell.Results);
        }
        finally
        {
            app.Quit();
        }
    });

    private LiveSettings Settings(IVoice voice) => new(SettingsFile.Open(Path.Combine(_folder, "settings.json")), voice);

    private void Real(string screen, Action<Stage> check) => Wpf.Run(() =>
    {
        var voice = new FakeVoice(VoiceState.Ready);
        using var errors = new WpfErrors();
        using var stage = new Stage(new MainView(screen, new PretendApp(), voice, Settings(voice)), 1280, 800);
        check(stage);
        errors.AssertNone();
    });

    /// <summary>What a user can press, choose or type in, where it is on the page.</summary>
    private static List<Control> Controls(DependencyObject inside) =>
        [.. Look.All<Control>(inside).Where(c => c is ButtonBase or TextBox or ComboBox or Slider or TabItem && c is not RepeatButton && c.TemplatedParent is not (ComboBox or ScrollBar or Slider))];

    /// <summary>A window's content, laid out although the window is not shown.</summary>
    private sealed class Detached : IDisposable
    {
        private readonly FrameworkElement _view;

        public Detached(FrameworkElement view) => _view = view;

        public void Layout()
        {
            _view.Measure(new Size(1280, 800));
            _view.Arrange(new Rect(0, 0, 1280, 800));
            _view.UpdateLayout();
            Stage.Wait();
            _view.UpdateLayout();
        }

        public void Dispose()
        {
        }
    }
}
