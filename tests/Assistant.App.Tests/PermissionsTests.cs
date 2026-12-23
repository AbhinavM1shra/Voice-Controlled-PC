using System.Windows.Controls;
using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Part A, step 4: the page Permissions says what Windows really says. That its other lines are true is in SafetyLinesTests.</summary>
public sealed class PermissionsTests() : PageTest("settings/08-permissions")
{
    [Fact]
    public void Each_line_says_what_windows_says()
    {
        var voice = new FakeVoice(VoiceState.Ready) { Allows = new(Permission.Allowed, Permission.TurnedOff) };
        Page((page, _) =>
        {
            Assert.Equal(("To hear you", "Always allowed"), Line("Microphone"));
            Assert.Equal(("Turned off in Windows, so it can’t see you", "Turned off"), Line("Camera"));
            Assert.Equal(("Not in windows that run as administrator", "Always allowed"), Line("Click and type in other apps"));

            // The user comes back from Windows Settings.
            voice.Allows = new(Permission.BlockedByCompany, Permission.Allowed, IsAdministrator: true);
            Again(page);
            Assert.Equal(("Blocked by your company. Only they can allow it", "Blocked"), Line("Microphone"));
            Assert.Equal(("Only for face and hands", "Always allowed"), Line("Camera"));
            Assert.Equal("So it can do what you say", Line("Click and type in other apps").Help);

            voice.Allows = new(Permission.Unknown, Permission.Unknown);
            Again(page);
            Assert.Equal(("To hear you", ""), Line("Microphone")); // nothing is claimed

            // One icon at a time, and it fits the words.
            (string Help, string Words) Line(string row)
            {
                var texts = Look.All<TextBlock>((System.Windows.DependencyObject)Row(page, row).Content).Where(t => t.IsVisible && t.Text != "Change").Select(t => t.Text).ToList();
                Assert.InRange(Look.All<Icon>(Row(page, row)).Count(i => i.IsVisible), 0, 1);
                return (Row(page, row).Help, texts.SingleOrDefault(t => t.Length > 0) ?? "");
            }
        }, voice);
    }

    private static async void Again(Pages.SettingsPage page) => await ((ViewModels.PermissionsViewModel)page.DataContext).LookAsync();

    [Fact]
    public void Change_opens_the_right_page_of_windows_settings()
    {
        var (open, opened) = (Windows.OpenSettings, new List<string>());
        Windows.OpenSettings = opened.Add;
        try
        {
            Page((page, _) =>
            {
                var buttons = Look.All<Button>(page).Where(b => b.IsVisible && NameOf(b) == "Change").ToList();
                Assert.Equal(2, buttons.Count); // Windows has no switch for clicking in other apps
                foreach (var button in buttons) Click(button);
                Assert.Equal(["privacy-microphone", "privacy-webcam"], opened);
            });
        }
        finally
        {
            Windows.OpenSettings = open;
        }
    }

    [Fact]
    public void Answering_windows_itself_comes_later_and_nothing_turns_the_questions_off() => Page((page, _) =>
    {
        foreach (var row in (string[])["Let me answer without the mouse", "How I say allow", "When another app asks"])
        {
            Assert.Equal("Coming later", Row(page, row).Help);
            Assert.False(((System.Windows.UIElement)Row(page, row).Content).IsEnabled);
        }
        var asks = Look.All<Card>(page).Single(c => c.Title == "It always asks you first");
        Assert.Equal(["Buttons like Send, Delete, Pay, Sign out or Uninstall", "Close a window or a tab", "A command it isn’t sure it heard"], Look.All<SettingsRow>(asks).Select(r => r.Title));
        Assert.Empty(Look.All<CheckBox>(asks));
        Assert.Empty(Look.All<Button>(asks));
    });
}
