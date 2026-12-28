using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Stage 4, step 2: the microphone, the talk key and the sounds on the page General.</summary>
public sealed class GeneralTests : IDisposable
{
    private static readonly MicrophoneChoice Headset = new("{h}", "Headset"), BuiltIn = new("{b}", "Microphone Array");

    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_list_follows_what_is_plugged_in() => Page((page, voice) =>
    {
        var list = Look.All<ComboBox>(page).Single();
        Assert.Equal("Windows’ default", Names());
        Plug(BuiltIn, Headset);
        Assert.Equal("Windows’ default|Microphone Array|Headset", Names());
        Assert.Equal("Windows’ default", list.SelectedItem.ToString());
        Assert.Empty(voice.Used);

        list.SelectedIndex = 2;
        Assert.Equal(Headset, Assert.Single(voice.Used).Microphone);
        // Pulled out: it stays chosen, and the row says what is used instead.
        Plug(BuiltIn);
        Assert.Equal(("Windows’ default|Microphone Array|Headset", "Headset"), (Names(), list.SelectedItem.ToString()!));
        Assert.Equal("“Headset” isn’t connected, so it uses Windows’ default", Row(page, "Microphone").Help);
        Plug(Headset, BuiltIn);
        Assert.Equal(("Windows’ default|Headset|Microphone Array", "Headset"), (Names(), list.SelectedItem.ToString()!));
        Assert.Equal("The one it listens to", Row(page, "Microphone").Help);
        Assert.Single(voice.Used); // the engine changes over by itself

        Plug(BuiltIn);
        list.SelectedIndex = 0;
        Assert.Equal(("The one it listens to", null), (Row(page, "Microphone").Help, voice.Used[^1].Microphone));

        string Names() => string.Join('|', list.Items.Cast<object>());

        void Plug(params MicrophoneChoice[] microphones)
        {
            voice.PlugIn(microphones);
            Stage.Wait();
        }
    });

    /// <summary>28 Dec 2026: a hidden bar was hard to get back.</summary>
    [Fact]
    public async Task The_bar_is_shown_and_hidden_here_too()
    {
        var voice = new FakeVoice(VoiceState.Ready);
        voice.Now = voice.Now with { IsBarShown = true };
        Page((page, _) =>
        {
            var rows = Look.All<SettingsRow>(page).Where(r => r.IsVisible).Select(r => r.Title).ToList();
            Assert.Equal(rows.IndexOf("Bar position") - 1, rows.IndexOf("Show the bar"));
            var show = Look.All<CheckBox>(Row(page, "Show the bar")).Single();
            Assert.True(show.IsChecked);
            show.IsChecked = false;
            Assert.Equal(["hide the bar"], voice.Asked);
            Now(voice.Now with { IsBarShown = false });
            Assert.False(show.IsChecked);
            // From the icon's menu, or because it has a question.
            Now(voice.Now with { IsBarShown = true });
            Assert.True(show.IsChecked);
            // The bar has failed, which is nobody's wish.
            Now(voice.Now with { IsBarShown = false, HasBarFailed = true });
            Assert.True(show.IsChecked);
            Assert.Equal(["hide the bar"], voice.Asked); // it only shows what is so already
            // Also when voice control doesn't run.
            Now(voice.Now with { State = VoiceState.Failed, HasBarFailed = false });
            show.IsChecked = false;
            Assert.Equal(["hide the bar", "hide the bar"], voice.Asked);

            void Now(VoiceNow now)
            {
                voice.Now = now;
                Stage.Wait();
            }
        }, voice: voice);
        Assert.Empty(voice.Used); // it needs neither a new start nor the engine
        var file = SettingsFile.Open(Path.Combine(_folder, "settings.json"));
        await file.Saved;
        Assert.False(file.Start.Voice.IsBarShown);
        Page((page, _) => Assert.False(Look.All<CheckBox>(Row(page, "Show the bar")).Single().IsChecked));
        Wpf.Run(() =>
        {
            using var stage = new Stage(new MainView("settings/04-general", new PretendApp()), 1280, 800);
            Assert.DoesNotContain(Look.All<SettingsRow>(stage.View), r => r.IsVisible && r.Title == "Show the bar"); // the design doesn't have it
        });
    }

    [Fact]
    public void One_that_is_missing_at_the_start_says_so_right_away()
    {
        var saved = new AppSettings { Voice = new VoiceSettings { Microphone = Headset } };
        var voice = new FakeVoice(VoiceState.Ready);
        voice.PlugIn(BuiltIn);
        Page((page, _) =>
        {
            Assert.Equal("“Headset” isn’t connected, so it uses Windows’ default", Row(page, "Microphone").Help);
            Assert.Equal("Headset", Look.All<ComboBox>(page).Single().SelectedItem.ToString());
        }, saved, voice);
        // Not yet known is not the same as missing.
        Page((page, _) => Assert.Equal("The one it listens to", Row(page, "Microphone").Help), saved);
    }

    public static TheoryData<int?, string> Heard => new()
    {
        { (int)MicrophoneHears.You, "It hears you" },
        { (int)MicrophoneHears.Little, "Very quiet. Move closer or turn it up in Windows" },
        { (int)MicrophoneHears.Nothing, "No sound" },
        { null, "This needs Voice control, and it isn’t running" },
    };

    [Theory]
    [MemberData(nameof(Heard))]
    public void Test_says_in_the_row_what_it_heard(int? hears, string words) => Page((page, voice) =>
    {
        voice.PlugIn(BuiltIn);
        Stage.Wait();
        var test = Called(page, "Test");
        Click(test);
        Assert.Equal(("Listening. Say something", false), (Row(page, "Microphone").Help, test.IsEnabled));
        Click(test); // once is enough
        voice.Hears.SetResult((MicrophoneHears?)hears);
        Stage.Wait();
        Assert.Equal((words, true), (Row(page, "Microphone").Help, test.IsEnabled));
        // Another microphone is another thing.
        Look.All<ComboBox>(page).Single().SelectedIndex = 1;
        Assert.Equal("The one it listens to", Row(page, "Microphone").Help);
    });

    [Fact]
    public void Change_opens_the_keys_and_only_Save_changes_it() => Page((page, voice) =>
    {
        var show = Windows.ShowOnTop;
        try
        {
            foreach (var (press, used) in ((string, string[])[])[("Cancel", []), ("Save", ["RightCtrl"])])
            {
                Windows.ShowOnTop = opened =>
                {
                    using var errors = new WpfErrors();
                    var window = Assert.IsType<DialogWindow>(opened);
                    Assert.Equal("Talk key", window.Title);
                    InWindow(window, () =>
                    {
                        var view = (TalkKeyView)window.Content;
                        Assert.Contains(Look.All<TextBlock>(view), t => t.Text == "While Voice control is on, this key only talks.");
                        var keys = Look.All<RadioButton>(view).ToList();
                        Assert.Equal(("Right Shift", true), (AutomationProperties.GetName(keys[0]), keys[0].IsChecked));
                        Assert.True(keys[0].IsKeyboardFocused);
                        Press(System.Windows.Input.Key.Down);
                        Assert.Equal((false, true), (keys[0].IsChecked, keys[1].IsChecked));
                        Click(Called(view, press));
                    });
                    errors.AssertNone();
                };
                Click(Called(page, "Change"));
                Stage.Wait();
                Assert.Equal(used, voice.Used.Select(u => u.TalkKey));
            }
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
        Assert.Contains(Look.All<TextBlock>(Row(page, "Talk key")), t => t.Text == "Right Ctrl");
    });

    [Fact]
    public void Right_Alt_is_offered_only_where_it_types_nothing()
    {
        Assert.Equal(["RightShift", "RightCtrl", "CapsLock", "Pause", "F8", "F9", "F10"], TalkKeys.Offered(typesWithRightAlt: true));
        Assert.Equal(TalkKeys.All, TalkKeys.Offered(typesWithRightAlt: false));
        Assert.Equal(["Right Shift", "Right Ctrl", "Right Alt", "Caps Lock", "Pause", "F8", "F9", "F10"], TalkKeys.All.Select(TalkKeys.NameOf));
        // The key that is used now is always there, also when the layout was added later.
        var key = new Choice([.. TalkKeys.All.Select(k => (k, k))], "RightAlt");
        Assert.Contains(new TalkKeyViewModel(key, TalkKeys.Offered(typesWithRightAlt: true)).Keys.Options, o => o.Id == "RightAlt");
    }

    /// <summary>With Windows' own layouts: German types € with AltGr, and English (US) nothing.</summary>
    [Theory]
    [InlineData("00000407", true)]
    [InlineData("00000409", false)]
    public void The_layout_says_whether_it_uses_AltGr(string name, bool uses)
    {
        var before = GetKeyboardLayoutList(0, null);
        var layout = LoadKeyboardLayout(name, 0x80); // don't tell the user's windows
        Assert.NotEqual(0, layout);
        try
        {
            Assert.Equal(uses, TalkKeys.UsesAltGr(layout));
        }
        finally
        {
            // Only when it was not there before: the user's own list stays as it is.
            if (GetKeyboardLayoutList(0, null) > before) UnloadKeyboardLayout(layout);
        }
    }

    [Fact]
    public async Task What_is_set_here_is_saved()
    {
        var file = Path.Combine(_folder, "settings.json");
        SettingsFile? settings = null;
        Page((page, voice) =>
        {
            voice.PlugIn(BuiltIn, Headset);
            Stage.Wait();
            Look.All<ComboBox>(page).Single().SelectedIndex = 2;
            Look.All<CheckBox>(page).Single(c => NameOf(c) == "Sounds").IsChecked = false;
            Assert.Equal((Headset, false), (voice.Used[^1].Microphone, voice.Used[^1].Sounds));
        }, opened: f => settings = f);
        await settings!.Saved;
        Assert.Equal(new VoiceSettings { Microphone = Headset, Sounds = false }, SettingsFile.Open(file).Start.Voice);
        Assert.True(new VoiceSettings { Microphone = Headset }.NeedsRestartFrom(new VoiceSettings()));
        Assert.True(new VoiceSettings { TalkKey = "F9" }.NeedsRestartFrom(new VoiceSettings()));
        Assert.False(new VoiceSettings { Sounds = false }.NeedsRestartFrom(new VoiceSettings()));
    }

    /// <summary>It does not start with the new key: the old one is back, and the row says why.</summary>
    [Fact]
    public void A_key_it_does_not_start_with_goes_back() => Page((page, voice) =>
    {
        ((GeneralViewModel)((System.Windows.FrameworkElement)page).DataContext).TalkKey.SelectId("F8");
        voice.Now = voice.Now with { IsRestarting = true };
        Stage.Wait();
        Assert.Equal(("Starting again…", false), (Row(page, "Talk key").Help, Called(page, "Change").IsEnabled));
        voice.Now = voice.Now with { IsRestarting = false, WentBack = new WentBack(new VoiceSettings(), "No.") };
        Stage.Wait();
        Assert.Equal("Voice control didn’t start with “F8”, so it’s “Right Shift” again. No.", Row(page, "Talk key").Help);
        Assert.Equal("The one it listens to", Row(page, "Microphone").Help);
    });

    private static SettingsRow Row(System.Windows.DependencyObject page, string title) => Look.All<SettingsRow>(page).Single(r => r.Title == title);

    private void Page(Action<Pages.SettingsPage, FakeVoice> check, AppSettings? saved = null, FakeVoice? voice = null, Action<SettingsFile>? opened = null) => Wpf.Run(() =>
    {
        voice ??= new FakeVoice(VoiceState.Ready);
        var path = Path.Combine(_folder, "settings.json");
        if (saved is not null)
        {
            var first = SettingsFile.Open(path);
            first.Save(saved);
            first.Saved.Wait();
        }
        var file = SettingsFile.Open(path);
        opened?.Invoke(file);
        using var errors = new WpfErrors();
        using var stage = new Stage(new MainView("settings/04-general", new PretendApp(), voice, new LiveSettings(file, voice)), 1280, 800);
        check(Look.All<Pages.SettingsPage>(stage.View).Single(), voice);
        errors.AssertNone();
        file.Saved.Wait(); // before the folder goes
    });

    [DllImport("user32.dll", EntryPoint = "LoadKeyboardLayoutW", CharSet = CharSet.Unicode)]
    private static extern nint LoadKeyboardLayout(string name, int how);

    [DllImport("user32.dll")]
    private static extern bool UnloadKeyboardLayout(nint layout);

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int size, nint[]? layouts);

    private sealed class FakeStart : Engine.IStartUp
    {
        public bool CanChange { get; set; } = true;

        public bool IsOn { get; set; }

        public bool IsTurnedOffInWindows { get; set; }

        public string? WhyNot { get; set; }

        public string? Set(bool on)
        {
            if (WhyNot is null) IsOn = on;
            return WhyNot;
        }
    }

    /// <summary>Part C, step 5: Windows has this setting, and the switch says what Windows does.</summary>
    [Fact]
    public void Start_with_windows_is_what_windows_says()
    {
        var start = new FakeStart();
        var on = new ViewModels.StartUpSwitch(start);
        on.IsOn = true;
        Assert.Equal((true, "", true), (start.IsOn, on.Says, on.CanChange));
        start.WhyNot = "Windows didn’t allow it.";
        on.IsOn = false;
        Assert.Equal((true, "Windows didn’t allow it."), (on.IsOn, on.Says)); // it is still on
        (start.WhyNot, start.IsOn, start.IsTurnedOffInWindows) = (null, false, true);
        on.Look();
        Assert.Equal((false, false, "Turned off in Windows Settings, under Startup apps"), (on.IsOn, on.CanChange, on.Says));
        Assert.Equal((false, "Only when it is installed"), (new ViewModels.StartUpSwitch(new FakeStart { CanChange = false }).CanChange, new ViewModels.StartUpSwitch(new FakeStart { CanChange = false }).Says));
    }
}
