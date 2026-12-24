using System.Windows;
using System.Windows.Controls;
using Assistant.App.Cards;
using Assistant.App.Dialogs;
using Assistant.App.Pretend;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;
using Assistant.Bar;

namespace Assistant.App.Screens;

/// <summary>Every picture in design/ui-v8, and how to draw ours. --screen, --screens and the tests use this list.</summary>
internal static class ScreenList
{
    public static IReadOnlyList<Screen> All { get; } =
    [
        Sheet("01-button", 444, 168, ControlSheets.Buttons),
        Sheet("02-chip", 352, 92, ControlSheets.Chips),
        Sheet("03-key", 192, 84, ControlSheets.Keys),
        Sheet("04-toggle", 328, 88, ControlSheets.Toggles),
        Sheet("05-tick-box", 248, 82, ControlSheets.TickBoxes),
        Sheet("06-word-mark", 710, 83, null),
        Sheet("07-number-label", 170, 86, ControlSheets.NumberLabels),
        Sheet("08-menu-item", 2640, 280, ControlSheets.MenuItems),
        Sheet("09-choice-card", 1248, 232, ControlSheets.ChoiceCards),
        Sheet("10-gesture", 2144, 719, null),
        Sheet("11-status-bar", 2416, 2152, () => ControlSheets.Sheet(2416, 2152, sheet => Put(sheet, BarScenes.States(AppInfo.Name)))),
        Sheet("13-confirmation-card", 1776, 939, () => ControlSheets.Sheet(1776, 939, sheet => Put(sheet, BarScenes.Questions()))),
        // Ours only: the controls that have no sheet in the design, and the states it does not draw.
        Sheet("our-controls", 1240, 960, ControlSheets.OurControls),
        Sheet("our-states", 1640, 500, ControlSheets.OurStates),

        Main("settings/01-home"),
        Main("settings/02-activity"),
        Main("settings/03-features"),
        Main("settings/04-general"),
        Main("settings/05-dictation"),
        Main("settings/06-your-words"),
        Main("settings/07-face-and-hands"),
        Main("settings/08-permissions"),
        Main("settings/09-privacy"),
        Main("settings/10-updates"),
        Main("settings/11-your-profile"),
        Main("settings/12-your-words-apps"),
        Main("settings/13-your-words-fixes"),
        Main("settings/14-your-words-my-phrases"),
        new("settings/15-edit-a-word", 560, 560, () => new EditWordView { DataContext = EditWord(new PretendApp().YourWords) }),
        new("settings/16-change-gestures", 1280, 800, () => new GesturesView { DataContext = new GesturesViewModel(new GestureSwitches()) }),
        new("settings/17-about", 640, 560, () => new AboutView { DataContext = new AboutViewModel(new PretendApp()) }),

        SetUp("set-up/01-welcome"),
        SetUp("set-up/02-sign-in"),
        SetUp("set-up/03-create-your-profile"),
        SetUp("set-up/04-checking-your-pc"),
        SetUp("set-up/05-pc-check-done"),
        SetUp("set-up/06-choose-features"),
        SetUp("set-up/07-installing"),
        SetUp("set-up/08-your-privacy"),
        SetUp("set-up/09-your-words"),
        SetUp("set-up/10-your-apps"),
        SetUp("set-up/11-permissions"),
        SetUp("set-up/12-windows-permission-messages"),
        SetUp("set-up/13-test-your-microphone"),
        SetUp("set-up/14-test-your-camera"),
        SetUp("set-up/15-talk-key"),
        SetUp("set-up/16-hands-free"),
        SetUp("set-up/17-everything-works"),
        SetUp("set-up/18-practise-a-command-waiting"),
        SetUp("set-up/19-practise-a-command-not-heard"),
        SetUp("set-up/20-practise-a-command-done"),
        SetUp("set-up/21-practise-numbers"),
        SetUp("set-up/22-practise-click-this"),
        SetUp("set-up/23-practise-dictation"),
        SetUp("set-up/24-practise-saying-yes"),
        SetUp("set-up/25-face-and-hands"),
        SetUp("set-up/26-ready"),

        SetUp("set-up-problems/01-wrong-password"),
        SetUp("set-up-problems/02-forgot-your-password"),
        SetUp("set-up-problems/03-not-on-this-pc"),
        SetUp("set-up-problems/04-not-enough-space"),
        SetUp("set-up-problems/05-no-internet"),
        SetUp("set-up-problems/06-download-problem"),
        SetUp("set-up-problems/07-too-slow-on-this-pc"),
        SetUp("set-up-problems/08-microphone-blocked"),
        SetUp("set-up-problems/09-camera-covered"),
        SetUp("set-up-problems/10-blocked-by-your-company"),

        OnScreen("updates/01-update-ready"),
        OnScreen("updates/02-updating"),
        Update("updates/03-whats-new", () => new CardSheet(UpdateCards.PretendNews())),
        Update("updates/04-better-model-ready", () => new CardSheet(UpdateCards.PretendModel())),
        OnScreen("updates/05-still-downloading"),
        Update("updates/06-couldnt-check-for-updates", () => new CardSheet(UpdateCards.PretendNoAnswer())),
        Update("updates/07-update-went-wrong", () => new CardSheet(UpdateCards.PretendWentBack())),
        OnScreen("updates/08-message-from-the-developers"),
        OnScreen("updates/09-feature-not-installed"),
        Update("updates/10-free-up-space", () => new CardSheet(UpdateCards.PretendFreeUp())),
        Update("updates/11-send-a-report"),
        Update("updates/12-remove-voice-control", () => new CardSheet(UpdateCards.PretendRemove())),

        // Stage 6: the bar and its cards on the user's screen.
        OnScreen("commands/01-ready"),
        OnScreen("commands/02-listening"),
        OnScreen("commands/03-working"),
        OnScreen("commands/04-asking-before-it-sends"),
        OnScreen("commands/05-done"),
        OnScreen("commands/06-pointer-over-the-bar"),
        OnScreen("commands/07-what-can-i-say"),
        OnScreen("commands/08-what-it-heard"),
        OnScreen("commands/09-doing-several-steps"),
        OnScreen("commands/10-asking-when-a-step-is-risky"),
        OnScreen("commands/11-asking-which-one"),
        OnScreen("commands/12-numbers-on-screen"),
        OnScreen("commands/13-did-you-mean"),
        OnScreen("commands/14-the-app-asks-a-question"),
        OnScreen("commands/15-change-the-volume"),
        OnScreen("commands/16-asleep"),
        OnScreen("dictation/01-dictating"),
        OnScreen("dictation/02-unsure-words-marked"),
        OnScreen("dictation/03-fixing-a-word"),
        OnScreen("dictation/04-word-fixed"),
        OnScreen("dictation/05-a-list-by-voice"),
        OnScreen("dictation/06-do-that-or-type-it"),
        OnScreen("dictation/07-not-sure-so-not-typed"),
        OnScreen("every-start/01-starts-by-itself"),
        OnScreen("every-start/02-ready-no-questions"),
        OnScreen("every-start/03-only-asks-about-what-changed"),
        OnScreen("every-start/04-if-you-signed-out"),
        OnScreen("every-start/05-opened-twice-by-mistake"),
        OnScreen("every-start/06-the-icon-near-the-clock"),
        OnScreen("every-start/07-paused"),
        SetUp("face-and-hands/01-choose-what-to-use"),
        SetUp("face-and-hands/02-sit-in-view"),
        SetUp("face-and-hands/03-look-at-the-dots"),
        SetUp("face-and-hands/04-practise-a-gesture"),
        SetUp("face-and-hands/05-practise-hands"),
        new(GestureGuideView.Screen, 1120, 890, () => new GestureGuideView { DataContext = new GestureGuideViewModel(new ConnectedSettings(new PretendApp()), isReal: false) }),
        SetUp("face-and-hands/07-if-this-pc-cant-do-it"),
        OnScreen("face-and-hands/08-pointing-at-a-button"),
        OnScreen("face-and-hands/09-say-click-this"),
        OnScreen("face-and-hands/10-smile-to-talk"),
        OnScreen("face-and-hands/11-point-to-scroll"),
        OnScreen("face-and-hands/12-swipe-to-change-app"),
        OnScreen("face-and-hands/13-thumbs-up-for-yes"),
        OnScreen("face-and-hands/14-risky-needs-your-voice"),
        OnScreen("face-and-hands/15-thumbs-up-for-louder"),
        OnScreen("face-and-hands/16-gestures-wait-while-you-talk"),
        OnScreen("face-and-hands/17-two-people-in-view"),
        OnScreen("face-and-hands/18-drag-this-here"),
        OnScreen("face-and-hands/19-camera-turned-itself-off"),
    ];

    /// <summary>The screen with this name; null when there is none. Capitals and a file ending don't matter.</summary>
    public static Screen? Find(string name)
    {
        name = name.Replace('\\', '/').Trim('/');
        foreach (var ending in (string[])[".light.png", ".dark.png", ".png", ".layout.txt"])
            if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) name = name[..^ending.Length];
        return All.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static EditWordViewModel EditWord(PretendYourWords lists) => new(lists.Now.Words[1], lists);

    private static Screen Sheet(string name, double width, double height, Func<FrameworkElement>? draw) => new("controls/" + name, width, height, draw);

    private static Screen Main(string name) => new(name, 1280, 800, () => new MainView(name));

    /// <summary>Only what is ours on the user's screen. What Assistant.Bar has no parts for is not built.</summary>
    private static Screen OnScreen(string name) => new(name, 1440, 900, !BarScenes.Has(name) ? null : () =>
    {
        var screen = new Canvas { Width = 1440, Height = 900 };
        screen.SetResourceReference(Panel.BackgroundProperty, "Brush.Surface.Canvas");
        Put(screen, BarScenes.Of(name, AppInfo.Name));
        return screen;
    });

    private static void Put(Canvas screen, IEnumerable<(double Left, double Top, FrameworkElement Part)> parts)
    {
        foreach (var (left, top, part) in parts) ControlSheets.Put(screen, left, top, part);
    }

    private static Screen Update(string name, Func<FrameworkElement>? draw = null) => new(name, 1440, 900, draw);

    private static Screen SetUp(string name) => new(name, 960, 760, () => new SetUpView(name));
}
