using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Assistant.App.Screens;
using Assistant.Bar;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Stage 6: the bar and its cards on the user's screen, compared with the design. The apps under them are examples and not ours.</summary>
public class BarSceneTests
{
    private static readonly string[] Folders = ["commands/", "dictation/", "every-start/", "face-and-hands/"];

    /// <summary>A screen of the design that shows what is over the user's own apps, and not one of our windows.</summary>
    public static bool IsOnTheScreen(string name) => Folders.Any(f => name.StartsWith(f, StringComparison.Ordinal)) && !IsSetUp(name)
        // Of the updates those that are only on the bar.
        || name is "updates/01-update-ready" or "updates/02-updating" or "updates/05-still-downloading" or "updates/08-message-from-the-developers" or "updates/09-feature-not-installed";

    /// <summary>Set-up for face and hands and the gesture guide are windows of ours, in the same folder of the design (<see cref="FaceSetUpTests"/>).</summary>
    private static bool IsSetUp(string name) => name.StartsWith(Folders[3], StringComparison.Ordinal) && string.CompareOrdinal(name, "face-and-hands/08") < 0;

    public static TheoryData<string> Screens => [.. ScreenList.All.Where(s => s.IsBuilt && IsOnTheScreen(s.Name)).Select(s => s.Name)];

    /// <summary>What we say in place of the design's words, because those would not be true here.</summary>
    private static readonly Dictionary<string, string> Ours = new()
    {
        // It knows the button and the app, and not that it is an email.
        ["Send this email?"] = "Send this?",
        ["The email wasn’t sent"] = "Send wasn’t clicked",
        // Whether the notes are saved is not known.
        ["Your notes are saved."] = "This closes the window in front.",
        // The microphone by its name: it need not be a headset.
        ["Your headset isn’t connected"] = "“Headset” isn’t connected",
        ["Wait for headset"] = "Wait for it",
        // "Again" would be wrong after a "yeah", which is no answer (28 Dec 2026).
        ["That yes wasn’t clear enough. Say it again, or click the button."] = "That yes wasn’t clear enough. Say “yes” or “no”, or click a button.",
        // There is no such command.
        ["Say “add it”, or find it in Features"] = "You can add it in Features",
        // Paused, it still listens for "wake up", and a double tap doesn't wake it.
        ["It isn’t listening. Tap Right Shift twice to carry on"] = "Say “wake up” or press this sign to carry on",
    };

    [Theory]
    [MemberData(nameof(Screens))]
    public void A_screen_is_like_the_design(string name) => Wpf.Run(() =>
    {
        foreach (var colors in (ColorSet[])[ColorSet.Light, ColorSet.Dark])
        {
            using var use = new UseColors(colors);
            using var errors = new WpfErrors();
            using var stage = Hands.Open(name);
            Assert.Equal([], Look.Differences(stage.View, OurParts(name), _ => ThemeManager.Load(colors)));
            errors.AssertNone();
        }
    });

    [Fact]
    public void Every_kind_of_question_is_like_the_design() => Wpf.Run(() =>
    {
        using var stage = Hands.Open("controls/13-confirmation-card");
        var items = LayoutFile.Read("controls/13-confirmation-card").Select(InOurWords).Where(i => i.Bounds.X < 888).Select(i => i.Depth == 1 ? i with { Rest = i.Rest + ", " } : i);
        Assert.Equal([], Look.Differences(stage.View, items, _ => ThemeManager.Load(ColorSet.Light)));
    });

    /// <summary>In high contrast everything has a line around it, and the words are in the user's own colours.</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void A_screen_can_be_seen_in_high_contrast(string name) => Wpf.Run(() =>
    {
        using var contrast = new UseColors(ColorSet.HighContrast);
        using var errors = new WpfErrors();
        using var stage = Hands.Open(name);
        foreach (var text in Look.All<TextBlock>(stage.View).Where(t => t.Text.Length > 0))
            Assert.Contains(((SolidColorBrush)text.Foreground).Color, (Color[])[SystemColors.WindowTextColor, SystemColors.HighlightTextColor, SystemColors.HighlightColor]);
        foreach (var part in (FrameworkElement[])[.. Look.All<Card>(stage.View), .. Look.All<BarView>(stage.View)])
            Assert.Contains(Look.All<Border>(part), b => b.ActualWidth >= part.ActualWidth - 1 && (b.BorderBrush as SolidColorBrush)?.Color == SystemColors.WindowTextColor && b.BorderThickness.Left > 0);
        errors.AssertNone();
    });

    /// <summary>Nobody who is typing loses the keyboard to a card.</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public void Nothing_on_it_can_have_the_keyboard_and_every_button_has_a_name(string name) => Wpf.Run(() =>
    {
        using var stage = Hands.Open(name);
        Assert.Equal([], Look.All<UIElement>(stage.View).Where(e => e.Focusable).Select(e => $"{e.GetType().Name}"));
        Assert.All(Look.All<ButtonBase>(stage.View).Where(b => b.IsHitTestVisible), b => Assert.NotEqual("", Hands.NameOf(b)));
    });

    /// <summary>The bar, the cards and what is drawn over other apps, without those apps.</summary>
    internal static List<LayoutItem> OurParts(string name)
    {
        var all = LayoutFile.Read(name);
        var ours = new List<LayoutItem>();
        var isOurs = false;
        var inThumbs = false;
        foreach (var item in all)
        {
            if (item.Depth == 0) continue;
            // The engine draws the ring for holding still (OverlayLookTests).
            if (item.Name.StartsWith("Hold still", StringComparison.Ordinal)) continue;
            // On two screens the design leaves out the time that every question here has: then the card is higher, and the thumbs are further down.
            if (name is "face-and-hands/13-thumbs-up-for-yes" or "face-and-hands/14-risky-needs-your-voice")
            {
                inThumbs = item.Name == "Answer with your hand" || inThumbs && item.Depth > 2;
                if (inThumbs || item.Name == "Question") continue;
            }
            if (item.Depth == 1) isOurs = !item.Name.StartsWith("App / ", StringComparison.Ordinal) && item.Name is not ("Taskbar" or "Notepad question" or "Icon menu" or "File being moved"
                // A second message near the clock that says "ready", next to a bar that says it: not in the brief of this stage.
                or "Ready message");
            // Its picture and words are compared, and the box is as wide as they are.
            if (item.Name == "Gesture seen") continue;
            // The name of a list is no control here. And with fewer words a button is smaller.
            if (isOurs && item.Name is not ("List" or "Button / Wait for headset")) ours.Add(InOurWords(item));
        }
        if (name is "dictation/02-unsure-words-marked" or "dictation/03-fixing-a-word") ours = [.. ours.SelectMany(OneByOne)];
        // Without the chosen microphone it goes on with another one, and paused it hears "wake up": then it is not "Off".
        return name is "every-start/03-only-asks-about-what-changed" or "every-start/07-paused" ? [.. ours.Where(i => i.Name != "Off" && i.Control != "Chip")] : ours;
    }

    /// <summary>In our panel each word can be clicked, so it is a text of its own: of several in one text the first is compared. The design breaks the long line by hand after "on".</summary>
    private static IEnumerable<LayoutItem> OneByOne(LayoutItem item) =>
        !item.IsText || item.Bounds is not { X: >= 1060, Y: > 190 and < 400 } || item.Bounds.Height < 18 ? [item]
        : item.Name.StartsWith("Friday", StringComparison.Ordinal) || item.Name == "Buddha" ? []
        : [item with { Name = item.Name.Split(' ')[0] }];

    private static LayoutItem InOurWords(LayoutItem item) => Ours.TryGetValue(item.Name, out var words) ? item with { Name = words } : item;
}
