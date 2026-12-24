using System.Windows;
using Assistant.App.Cards;
using Assistant.App.Dialogs;
using Assistant.App.Pretend;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;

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
        Sheet("11-status-bar", 2416, 2152, null),
        Sheet("13-confirmation-card", 1776, 939, null),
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

        Update("updates/01-update-ready"),
        Update("updates/02-updating"),
        Update("updates/03-whats-new", () => new CardSheet(UpdateCards.PretendNews())),
        Update("updates/04-better-model-ready", () => new CardSheet(UpdateCards.PretendModel())),
        Update("updates/05-still-downloading"),
        Update("updates/06-couldnt-check-for-updates", () => new CardSheet(UpdateCards.PretendNoAnswer())),
        Update("updates/07-update-went-wrong", () => new CardSheet(UpdateCards.PretendWentBack())),
        Update("updates/08-message-from-the-developers"),
        Update("updates/09-feature-not-installed"),
        Update("updates/10-free-up-space", () => new CardSheet(UpdateCards.PretendFreeUp())),
        Update("updates/11-send-a-report"),
        Update("updates/12-remove-voice-control", () => new CardSheet(UpdateCards.PretendRemove())),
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

    private static Screen Update(string name, Func<FrameworkElement>? draw = null) => new(name, 1440, 900, draw);

    private static Screen SetUp(string name) => new(name, 960, 760, () => new SetUpView(name));
}
