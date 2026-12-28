using System.Text.RegularExpressions;
using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;
using Assistant.Voice;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Part A, step 6: "Check again" and "Set up" on Home, and About with the licences.</summary>
public sealed class HomeTests() : PageTest("settings/01-home")
{
    [Theory]
    [InlineData(true, true, true, nameof(Permission.Allowed), "Microphone: works. Talk key: works. Longer requests: work. Camera: allowed.")]
    [InlineData(true, true, null, nameof(Permission.TurnedOff), "Microphone: works. Talk key: works. Longer requests: not in use. Camera: turned off in Windows.")]
    [InlineData(false, true, false, nameof(Permission.BlockedByCompany), "Microphone: doesn’t answer. Talk key: works. Longer requests: don’t answer. Camera: blocked by your company. It starts again to fix that.")]
    [InlineData(true, false, null, nameof(Permission.Unknown), "Microphone: works. Talk key: doesn’t answer. Longer requests: not in use. It starts again to fix that.")]
    public void Check_again_says_each_result(bool microphone, bool key, bool? model, string camera, string words) => Page((page, voice) =>
    {
        var check = Called(page, "Check again");
        Click(check);
        Assert.Equal((false, true), (check.IsEnabled, Says(page, "Checking. This takes a few seconds.")));
        voice.Finds.SetResult(new CheckResult(microphone, key, model, Enum.Parse<Permission>(camera)));
        Wait(() => Says(page, words));
        Assert.True(check.IsEnabled);
        // The next news is about another moment.
        voice.Now = voice.Now with { State = VoiceState.Paused, IsPaused = true };
        Stage.Wait();
        voice.Now = voice.Now with { State = VoiceState.Ready, IsPaused = false };
        Stage.Wait();
        Assert.True(Says(page, "Hold Right Shift and say what you need."));
    });

    [Fact]
    public void It_can_only_be_checked_while_it_runs() => Page((page, voice) =>
    {
        Assert.True(Called(page, "Check again").IsEnabled);
        voice.Now = voice.Now with { IsRestarting = true };
        Stage.Wait();
        Assert.False(Called(page, "Check again").IsEnabled);
        voice.Now = voice.Now with { IsRestarting = false, State = VoiceState.Starting };
        Stage.Wait();
        Assert.False(Called(page, "Check again").IsEnabled);
    });

    /// <summary>A part that doesn't answer is what a new start helps against, as after sleep.</summary>
    [Theory]
    [InlineData("", 1)]
    [InlineData("the microphone", 2)]
    public async Task The_engine_starts_again_when_a_part_does_not_answer(string silent, int starts)
    {
        var started = 0;
        var voice = new RealVoice((_, print) =>
        {
            started++;
            return VoiceTests.Made(print, _ => Task.CompletedTask);
        }, new VoiceSettings()) { IsBusy = _ => false, Check = _ => Task.FromResult<IReadOnlyList<string>>(silent.Length > 0 ? [silent] : []) };
        Assert.Null(await voice.CheckAsync()); // it doesn't run yet
        voice.Start();
        await VoiceTests.Until(() => voice.Now.State == VoiceState.Ready);
        var found = (await voice.CheckAsync())!;
        Assert.Equal((silent.Length == 0, true, (bool?)null), (found.Microphone, found.TalkKey, found.LongerRequests));
        await VoiceTests.Until(() => started == starts && voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        await voice.StopAsync();
        Assert.Equal(starts, started);
    }

    /// <summary>27 Dec 2026: they had been off for three days, and nothing on Home said so.</summary>
    [Fact]
    public void Home_says_that_longer_requests_are_off_and_turns_them_on()
    {
        var voice = new FakeVoice(VoiceState.Ready) { Models = FakeModels.AllByHand() };
        Page((page, _) =>
        {
            Assert.False(SaysOff(page));
            _live!.Shown.LongerRequests.IsOn = false;
            Stage.Wait();
            Assert.True(SaysOff(page));
            Click(Called(page, "Turn on"));
            Stage.Wait();
            Assert.False(SaysOff(page));
        }, voice, opened: (_, live) => _live = live);
        Assert.Equal([(false, "the settings"), (true, "Home")], voice.Used.Zip(voice.ChangedBy, (s, by) => (s.LongerRequests, by)));
        // Without its model it can't just be turned on: Features says how to get it.
        Page((page, _) =>
        {
            _live!.Shown.LongerRequests.IsOn = false;
            Stage.Wait();
            Assert.DoesNotContain(Look.All<Button>(page), b => b.IsVisible && Equals(b.Content, "Turn on"));
            Assert.Contains(Look.All<Button>(page), b => b.IsVisible && Equals(b.Content, "Features"));
        }, new FakeVoice(VoiceState.Ready) { Models = new FakeModels(canDownload: false) }, opened: (_, live) => _live = live);
    }

    /// <summary>28 Dec 2026: only the icon's menu could show a hidden bar again, and nothing said that it had failed.</summary>
    [Fact]
    public void Home_says_that_the_bar_is_hidden_or_has_failed_and_shows_it_again()
    {
        var voice = new FakeVoice(VoiceState.Ready);
        voice.Now = voice.Now with { IsBarShown = true };
        Page((page, _) =>
        {
            Assert.Null(BarRow(page));
            // Its own ✕, or the icon's menu.
            Now(voice.Now with { IsBarShown = false });
            Assert.Equal(("The bar is hidden", false), (BarRow(page)?.Title, _live!.Shown.ShowBar.IsOn));
            Click(Called(page, "Show the bar"));
            Assert.Equal(["show the bar"], voice.Asked);
            Assert.True(_live.Shown.ShowBar.IsOn);
            Now(voice.Now with { IsBarShown = true });
            Assert.Null(BarRow(page));

            // It has failed: nobody wanted that, so the setting stays, and the same button tries again.
            Now(voice.Now with { IsBarShown = false, HasBarFailed = true });
            Assert.Equal(("The bar has stopped working", true), (BarRow(page)?.Title, _live.Shown.ShowBar.IsOn));
            Assert.True(Says(page, "Voice control works, but the bar doesn’t"));
            // The microphone is gone as well: then nothing on the page says that the rest works.
            Now(voice.Now with { State = VoiceState.CantHear });
            Assert.True(Says(page, "It can’t hear you"));
            Assert.Equal("Without it you can’t see what was heard", BarRow(page)?.Help);
            Assert.DoesNotContain(Look.All<TextBlock>(page), t => t.IsVisible && t.Text.Contains(" works", StringComparison.Ordinal));
            Now(voice.Now with { State = VoiceState.Ready });
            Click(Called(page, "Show the bar"));
            Assert.Equal(["show the bar", "show the bar"], voice.Asked);
            Now(voice.Now with { IsBarShown = true, HasBarFailed = false });
            Assert.Null(BarRow(page));

            // While it starts again nothing is known about the bar, and it was not hidden.
            Now(voice.Now with { State = VoiceState.Starting, IsBarShown = false });
            Assert.Null(BarRow(page));
            // Voice control didn't start, and the bar is hidden all the same.
            Now(voice.Now with { State = VoiceState.Failed });
            Assert.Equal("The bar is hidden", BarRow(page)?.Title);

            void Now(VoiceNow now)
            {
                voice.Now = now;
                Stage.Wait();
            }
        }, voice, opened: (_, live) => _live = live);
        Assert.Empty(voice.Used); // the bar's switch is not one of those that go to the engine
    }

    [Fact]
    public void A_bar_that_was_hidden_the_last_time_is_said_from_the_start_and_never_with_pretend_data()
    {
        Page((_, _) => _live!.Shown.ShowBar.IsOn = false, opened: (_, live) => _live = live);
        Page((page, _) => Assert.Equal("The bar is hidden", BarRow(page)?.Title), new FakeVoice(VoiceState.Starting));
        Wpf.Run(() =>
        {
            using var stage = new Stage(new MainView("settings/01-home", new Assistant.App.Pretend.PretendApp()), 1280, 800);
            Assert.DoesNotContain(Look.All<SettingsRow>(stage.View), r => r.IsVisible && r.Title.Contains("bar", StringComparison.Ordinal));
        });
    }

    private static SettingsRow? BarRow(Assistant.App.Pages.SettingsPage page) => Look.All<SettingsRow>(page).SingleOrDefault(r => r.IsVisible && r.Title.StartsWith("The bar ", StringComparison.Ordinal));

    private static bool SaysOff(Assistant.App.Pages.SettingsPage page) => Look.All<SettingsRow>(page).Any(r => r is { Title: "Longer requests are off", IsVisible: true });

    private LiveSettings? _live;

    [Fact]
    public void Its_buttons_open_the_parts_of_set_up() => Page((page, voice) =>
    {
        var opened = new List<string>();
        using (new Catch(opened, []))
        {
            foreach (var words in (string[])["Set up", "Practise again", "Go on"]) Click(Called(page, words));
        }
        Assert.Equal(["face-and-hands/01-choose-what-to-use", "set-up/18-practise-a-command-waiting", "set-up/01-welcome"], opened);
    }, new FakeVoice(VoiceState.Ready) { SetUp = new SetUpParts(new SetUpProgress(null), new OwnProfile(null, 1000), new Assistant.App.Engine.WindowsUser(), () => throw new NotSupportedException()) });

    [Fact]
    public void Without_the_models_for_it_face_and_hands_comes_later() => Page((page, _) =>
    {
        var button = Called(page, "Set up");
        Assert.Equal((false, "Coming later", "Use your face and hands. Coming later"), (button.IsEnabled, button.ToolTip, HelpOf(button)));
    }, new FakeVoice(VoiceState.Ready) { Models = new FakeModels(canDownload: false) });

    /// <summary>Without its speech model it can't start, and Home is what opens then.</summary>
    [Fact]
    public void Home_offers_a_folder_for_the_speech_model()
    {
        var models = new FakeModels(canDownload: false);
        models.Set(ModelOf.Talking, m => m with { IsHere = false, IsOurs = false });
        models.NotInFolder[ModelOf.Talking] = "“tokens.txt” is missing in that folder.";
        var ask = Files.Folder;
        try
        {
            Files.Folder = _ => @"E:\kit";
            Page((page, _) =>
            {
                Click(Called(page, "Get from a folder"));
                Wait(() => Says(page, "“tokens.txt” is missing in that folder."));
                models.NotInFolder.Clear();
                Click(Called(page, "Get from a folder"));
                Wait(() => Says(page, "Talking and typing") && !Says(page, "“tokens.txt” is missing in that folder.")); // the card with its progress
                Assert.DoesNotContain(Look.All<Button>(page), b => b.IsVisible && Equals(b.Content, "Get from a folder"));
            }, new FakeVoice(VoiceState.Failed) { Models = models });
        }
        finally
        {
            Files.Folder = ask;
        }
    }

    /// <summary>A model has come or gone: the engine starts again, and stays quiet when the user had asked for that.</summary>
    [Fact]
    public async Task Other_models_do_not_end_a_pause()
    {
        var started = 0;
        var voice = new RealVoice((_, print) =>
        {
            started++;
            return VoiceTests.Made(print, _ => Task.CompletedTask);
        }, new VoiceSettings()) { IsBusy = _ => false };
        voice.OnModels(); // before the first start there is nothing to do
        voice.Start();
        await VoiceTests.Until(() => voice.Now.State == VoiceState.Ready);
        Assert.Equal(1, started);
        voice.OnModels();
        await VoiceTests.Until(() => started == 2 && voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        await voice.StopAsync();
    }

    [Fact]
    public void A_report_is_saved_where_the_user_wants_it()
    {
        var save = Files.Save;
        try
        {
            Page((page, voice) =>
            {
                Files.Save = (_, _, _) => null;
                Click(Called(page, "Save"));
                Files.Save = (_, name, _) => $"D:\\{name}.zip";
                Click(Called(page, "Save"));
                Wait(() => Row(page, "Something not working?").Help == "Saved. Look into it before you give it to anybody");
                Assert.Matches(@"^report D:\\Voice control report \d{4}-\d\d-\d\d\.zip$", Assert.Single(voice.Asked));
                voice.Problem = "The disk is full.";
                Click(Called(page, "Save"));
                Wait(() => Row(page, "Something not working?").Help == "It could not be saved. The disk is full.");
            }, other: "settings/10-updates");
        }
        finally
        {
            Files.Save = save;
        }
    }

    [Fact]
    public void About_has_the_real_version_and_every_licence()
    {
        var show = Windows.ShowOnTop;
        var opened = new List<string>();
        try
        {
            Windows.ShowOnTop = window =>
            {
                opened.Add(window.Title);
                InWindow(window, () =>
                {
                    var texts = Look.All<TextBlock>((System.Windows.DependencyObject)window.Content).Select(t => t.Text).ToList();
                    if (window.Title == "About")
                    {
                        Assert.Contains(texts, t => t.StartsWith($"Version {AppInfo.Version}.", StringComparison.Ordinal));
                        Assert.Contains("Parakeet Unified and TDT v2 by NVIDIA", texts);
                        Click(Called((System.Windows.FrameworkElement)window.Content, "See all licences"));
                        return;
                    }
                    foreach (var made in Licences.Models.Concat(Licences.Libraries)) Assert.Contains(made.Name, texts);
                    Assert.Contains(texts, t => t.Contains("creativecommons.org/licenses/by/4.0", StringComparison.Ordinal) && t.Contains("NVIDIA", StringComparison.Ordinal));
                    Assert.Contains(texts, t => t.Contains("Permission is hereby granted, free of charge", StringComparison.Ordinal));
                });
            };
            Page((page, _) => Click(Called(page, "Open")), other: "settings/10-updates");
            Assert.Equal(["About", "Licences"], opened);
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
    }

    /// <summary>A package that is added later has to be in the list.</summary>
    [Fact]
    public void Every_package_has_its_maker_in_the_licences()
    {
        var names = new Dictionary<string, string>
        {
            ["FlaUI.UIA3"] = "FlaUI", ["Microsoft.Windows.CsWin32"] = "C#/Win32", ["NAudio.Core"] = "NAudio", ["NAudio.Wasapi"] = "NAudio", ["OpenVINO.CSharp.API"] = "OpenVINO.CSharp.API",
            ["OpenVINO.runtime.win"] = "OpenVINO", ["YamlDotNet"] = "YamlDotNet", ["org.k2fsa.sherpa.onnx"] = "sherpa-onnx",
            ["Velopack"] = "Velopack", ["System.Drawing.Common"] = ".NET and WPF", ["System.Management"] = ".NET and WPF", ["System.Security.Cryptography.ProtectedData"] = ".NET and WPF",
        };
        var used = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "PackageReference Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.NotEmpty(used);
        Assert.All(used, package => Assert.Contains(names.GetValueOrDefault(package, package), Licences.Libraries.Select(l => l.Name)));
        Assert.All(Licences.Models.Concat(Licences.Libraries), made => Assert.Contains(made.Licence, Licences.Texts.Select(t => t.Name)));
        Assert.All(Licences.Texts, text => Assert.InRange(text.Text.Length, 300, 20_000));
    }

    private static bool Says(System.Windows.DependencyObject page, string words) => Look.All<TextBlock>(page).Any(t => t.IsVisible && t.Text == words);
}
