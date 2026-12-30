using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.ViewModels;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Voice;
using VoiceSettings = Assistant.App.Engine.VoiceSettings;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 3, step 6: our own windows by voice. The window is read as the engine reads it, and each sentence goes through the
/// engine's own understanding: this is the control it would click. Nothing is clicked.
/// </summary>
public class OwnVoiceTests
{
    private static readonly Lazy<UnderstandData> Data = new(() =>
    {
        var data = UnderstandData.Load().WithApps(Apps.Spoken);
        return data with { Config = data.Config with { AppAliases = Apps.WithOtherNames(data.Config.AppAliases) } }; // as EngineParts.LoadSettings
    });

    private static AppIndex Apps => AppIndex.Build(["Notepad", "Voice Recorder"], new Dictionary<string, string> { ["Notepad"] = "n.lnk", ["Voice Recorder"] = "r.lnk" })
        .With(new HostProgram(AppInfo.Name, () => { }));

    [Theory]
    [InlineData("settings/01-home", "click General", IntentAction.Invoke, "General", "RadioButton")]
    [InlineData("settings/01-home", "click pause", IntentAction.Invoke, "Pause", "Button")]
    [InlineData("settings/01-home", "click help with commands", IntentAction.Invoke, "Help with commands", "Button")]
    [InlineData("settings/01-home", "click search settings", IntentAction.Invoke, "Search settings", "Edit")]
    [InlineData("settings/01-home", "show numbers", IntentAction.ShowNumbers, null, null)]
    [InlineData("settings/01-home", "scroll down", IntentAction.Scroll, "Cue", "Window")]
    [InlineData("settings/01-home", "close this window", IntentAction.CloseWindow, "Cue", "Window")]
    [InlineData("settings/01-home", "open Cue", IntentAction.OpenApp, null, null)]
    [InlineData("settings/01-home", "switch to Cue", IntentAction.SwitchApp, null, null)]
    // 30 Dec 2026: what the speech model writes for "Cue", and what it was called before.
    [InlineData("settings/01-home", "Open Q.", IntentAction.OpenApp, null, null)]
    [InlineData("settings/01-home", "open queue", IntentAction.OpenApp, null, null)]
    [InlineData("settings/01-home", "Switch to Q.", IntentAction.SwitchApp, null, null)]
    [InlineData("settings/01-home", "open voice control", IntentAction.OpenApp, null, null)]
    [InlineData("settings/01-home", "switch to voice control", IntentAction.SwitchApp, null, null)]
    [InlineData("settings/04-general", "click hands-free", IntentAction.Toggle, "Hands-free", "CheckBox")]
    [InlineData("settings/04-general", "click ignore other people's voices", IntentAction.Toggle, "Ignore other people’s voices", "CheckBox")]
    [InlineData("settings/04-general", "click dark", IntentAction.Invoke, "Dark", "RadioButton")]
    [InlineData("settings/03-features", "click longer requests", IntentAction.Toggle, "Longer requests", "CheckBox")]
    [InlineData("settings/06-your-words", "click home", IntentAction.Invoke, "Home", "RadioButton")]
    // Stage 4: the pages that work now, and the windows they open.
    [InlineData("settings/04-general", "click change", IntentAction.Invoke, "Change", "Button")]
    [InlineData("settings/04-general", "click test", IntentAction.Invoke, "Test", "Button")]
    [InlineData("settings/04-general", "click sounds", IntentAction.Toggle, "Sounds", "CheckBox")]
    [InlineData("settings/05-dictation", "click start by itself in a text box", IntentAction.Toggle, "Start by itself in a text box", "CheckBox")]
    [InlineData("settings/05-dictation", "click learn names you correct", IntentAction.Toggle, "Learn names you correct", "CheckBox")]
    [InlineData("settings/06-your-words", "click add", IntentAction.Invoke, "Add", "Button")]
    [InlineData("settings/06-your-words", "click name or word", IntentAction.Invoke, "Name or word", "Edit")]
    [InlineData("settings/06-your-words", "click import", IntentAction.Invoke, "Import", "Button")]
    [InlineData("settings/06-your-words", "click apps", IntentAction.Invoke, "Apps", "TabItem")]
    [InlineData("settings/12-your-words-apps", "click add an app", IntentAction.Invoke, "Add an app", "Button")]
    [InlineData("settings/02-activity", "click keep this list", IntentAction.Toggle, "Keep this list", "CheckBox")]
    [InlineData("settings/02-activity", "click save", IntentAction.Invoke, "Save", "Button")]
    [InlineData("settings/02-activity", "click delete", IntentAction.Invoke, "Delete", "Button")]
    [InlineData("talk-key", "click right control", IntentAction.Invoke, "Right Control", "RadioButton")]
    [InlineData("talk-key", "click caps lock", IntentAction.Invoke, "Caps Lock", "RadioButton")]
    [InlineData("talk-key", "click F9", IntentAction.Invoke, "F9", "RadioButton")]
    [InlineData("talk-key", "click save", IntentAction.Invoke, "Save", "Button")]
    [InlineData("app-name", "click short name", IntentAction.Invoke, "Short name", "Edit")]
    [InlineData("app-name", "click search your apps", IntentAction.Invoke, "Search your apps", "Edit")]
    [InlineData("app-name", "click spotify", IntentAction.Invoke, "Spotify", "ListItem")]
    [InlineData("app-name", "click cancel", IntentAction.Invoke, "Cancel", "Button")]
    [InlineData("import", "click add", IntentAction.Invoke, "Add", "Button")]
    [InlineData("edit", "click how it sounds", IntentAction.Invoke, "How it sounds", "Edit")]
    public void Each_sentence_finds_its_control(string page, string said, IntentAction action, string? name, string? type)
    {
        var intent = Understand(page, said);
        Assert.Equal((action, name, type), (intent.Action, intent.Target?.Name, intent.Target?.ControlType));
        if (action is IntentAction.OpenApp or IntentAction.SwitchApp) Assert.Equal("Cue", (string)intent.Args["app"]!, ignoreCase: true);
    }

    /// <summary>What is turned off is not clicked.</summary>
    [Fact]
    public void A_setting_that_comes_later_is_not_clicked() => Assert.Equal(IntentKind.None, Understand("settings/04-general", "click start with windows").Kind);

    [Fact]
    public void The_app_is_known_by_its_name_and_the_others_still_are()
    {
        Assert.Equal(HostProgram.Shortcut, Apps.Apps.Find("Cue")!.Shortcut);
        Assert.Equal("n.lnk", Apps.Apps.Find("notepad")!.Shortcut);
        Assert.Equal("r.lnk", Apps.Apps.Find("voice recorder")!.Shortcut);
        Assert.Contains("Cue", Apps.DisplayNames);
    }

    /// <summary>The user's own nickname and an app that is really called that come first, and without our window there is nothing to open.</summary>
    [Fact]
    public void Its_other_names_take_nothing_away()
    {
        var own = Apps.WithOtherNames(new Dictionary<string, string> { ["q"] = "Notepad" });
        Assert.Equal(("Notepad", "Cue", "Cue"), (own["q"], own["queue"], own["voice control"]));
        var without = AppIndex.Build(["Queue"], new Dictionary<string, string> { ["Queue"] = "q.lnk" });
        Assert.Empty(without.WithOtherNames(new Dictionary<string, string>()));
        var with = without.With(new HostProgram(AppInfo.Name, () => { }));
        Assert.False(with.WithOtherNames(new Dictionary<string, string>()).ContainsKey("queue"));
        Assert.Equal("q.lnk", with.Apps.Find("queue")!.Shortcut);
    }

    [Fact]
    public void An_open_list_is_left_to_ui_automation() => Wpf.Run(() => Hands.InWindow(new MainWindow(new MainView("settings/04-general")), () =>
    {
        var window = Application.Current.Windows.OfType<MainWindow>().Single(w => w.IsVisible);
        var handle = new WindowInteropHelper(window).Handle;
        Assert.NotNull(OwnWindowReader.Read(handle));
        var list = Look.All<ComboBox>(window.View).First();
        // It opens and closes with a short movement.
        list.IsDropDownOpen = true;
        LiveAppTests.Until(() => OwnWindowReader.Read(handle) is null);
        list.IsDropDownOpen = false;
        LiveAppTests.Until(() => OwnWindowReader.Read(handle) is not null);
        Assert.Null(OwnWindowReader.Read(0));
    }));

    /// <summary>Rule 5: the engine doesn't wait for a window that is busy.</summary>
    [Fact]
    public void A_busy_window_is_left_to_ui_automation()
    {
        var (ours, handle, window) = Wpf.Run(() =>
        {
            var shown = new MainWindow(new MainView());
            shown.Show();
            return (shown.Dispatcher, new WindowInteropHelper(shown).Handle, shown);
        });
        using var done = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        try
        {
            Assert.NotNull(OwnWindowReader.Read(ours, handle));
            ours.InvokeAsync(() =>
            {
                busy.Set();
                done.Wait(5000);
            });
            Assert.True(busy.Wait(5000));
            var watch = Stopwatch.StartNew();
            Assert.Null(OwnWindowReader.Read(ours, handle));
            Assert.InRange(watch.ElapsedMilliseconds, 400, 3000);
        }
        finally
        {
            done.Set();
            Wpf.Run(window.Close);
        }
    }

    [Fact]
    public void A_password_is_not_read() => Wpf.Run(() => Hands.InWindow(new SetUpWindow(new SetUpView("set-up/02-sign-in")), () =>
    {
        var window = Application.Current.Windows.OfType<SetUpWindow>().Single(w => w.IsVisible);
        foreach (var box in Look.All<PasswordBox>(window.View)) box.Password = "secret words";
        var passwords = All(OwnWindowReader.Read(new WindowInteropHelper(window).Handle)!).Where(c => c.IsPassword).ToList();
        Assert.NotEmpty(passwords);
        Assert.All(passwords, p => Assert.Null(p.Value));
    }));

    private static IEnumerable<WindowControl> All(WindowControl control) => control.Children.SelectMany(All).Prepend(control);

    /// <summary>What the engine makes of a sentence while our window, with one page open, is in front.</summary>
    private static Intent Understand(string page, string said)
    {
        var folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;
        WindowControl read = null!;
        try
        {
            Wpf.Run(() =>
            {
                var voice = new FakeVoice(VoiceState.Ready);
                Window window = page.StartsWith("settings/", StringComparison.Ordinal)
                    ? new MainWindow(new MainView(page, new PretendApp(), voice, new LiveSettings(SettingsFile.Open(Path.Combine(folder, "settings.json")), voice))) : OnTop(page);
                // Null while a tip is open, and one of the test before can still be there.
                Hands.InWindow(window, () => LiveAppTests.Until(() => OwnWindowReader.Read(new WindowInteropHelper(window).Handle) is { } all && (read = all) == all));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
        var window = EngineParts.Seen(read);
        var screen = ScreenReading.Empty(1, 0) with
        {
            FocusedApp = new FocusedApp("Assistant.App.exe", AppInfo.Name, AppInfo.Name),
            Controls = Landmarks.Choose(new ScreenReading.SeenControl(window.Name, "Window", window.AutomationId, window.Rect, [ControlPattern.Window], true, false), ScreenReading.Seen(window, offscreenToo: false), null, 300, 40),
        };
        var speech = new SpeechResult
        {
            TMs = 1000, UtteranceId = 1, Text = said, Confidence = 0.97, Words = [.. said.Split(' ').Select((w, i) => new WordInfo(w, i * 200, i * 200 + 180, 0.97))], Activation = Contracts.Activation.PushToTalk,
            EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "typed",
        };
        return new UnderstandPipeline(Data.Value, new SystemClock()).Process(speech, screen).intent!;
    }

    /// <summary>The windows of the real app that open on top. They are not in the design.</summary>
    internal static DialogWindow OnTop(string name)
    {
        var lists = new RealYourWords(new Voice.UserFiles(null), _ => { }, () => AppIndex.Build(["Outlook", "Spotify"], new Dictionary<string, string> { ["Outlook"] = "o.lnk", ["Spotify"] = "s.lnk" }));
        DialogView view = name switch
        {
            "talk-key" => new TalkKeyView { DataContext = new TalkKeyViewModel(new Choice([.. TalkKeys.All.Select(k => (k, TalkKeys.NameOf(k)))], "RightShift"), TalkKeys.All) },
            "app-name" => new AppNameView { DataContext = new AppNameViewModel(lists, null) },
            "import" => new ImportView { DataContext = new ImportViewModel(new WordList([new Word("Raunak", "rownak")], [new LeftOut("will", "“will” is an everyday word, so this would change it everywhere.")])) },
            "edit" => new EditWordView { DataContext = new EditWordViewModel(new Word("Raunak", "rownak"), lists) },
            "gestures" => new GesturesView { DataContext = new GesturesViewModel(new GestureSwitches(isReal: true)) },
            "licences" => new LicencesView(),
            _ => throw new ArgumentException(name),
        };
        // As the app opens them.
        return new DialogWindow(name switch { "edit" => "settings/15-edit-a-word", "gestures" => "settings/16-change-gestures", _ => name }, view, view switch { TalkKeyView => TalkKeyView.Size, AppNameView => AppNameView.Size, ImportView => ImportView.Size, LicencesView => LicencesView.Size, _ => null });
    }
}
