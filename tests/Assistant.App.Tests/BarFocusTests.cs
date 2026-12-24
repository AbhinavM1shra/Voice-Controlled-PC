using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Assistant.App.Screens;
using Assistant.Bar;
using VoicePc;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 6, step 8: while every state and every card is on the screen and every button is pressed, the user's window stays the active one and keeps the
/// keyboard. The one exception is the box to type another word in (<see cref="BarWordsTests"/>).
/// </summary>
public sealed class BarFocusTests : IAsyncLifetime
{
    private BarStage _stage = null!;
    private Window _document = null!;
    private TextBox _text = null!;
    private nint _handle;

    public Task InitializeAsync()
    {
        Wpf.Run(() =>
        {
            _text = new TextBox { Text = "The user is typing here" };
            _document = new Window { Width = 500, Height = 300, Content = _text, ShowInTaskbar = false };
            _document.Show();
            _document.Activate();
            _text.Focus();
            Stage.Wait();
            _handle = new WindowInteropHelper(_document).Handle;
        });
        _stage = new BarStage();
        _stage.Connect();
        StaysWithTheDocument("before anything");
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        Wpf.Run(_document.Close);
        await _stage.DisposeAsync();
    }

    /// <summary>What Windows itself says: which window is active and which has the keyboard.</summary>
    private void StaysWithTheDocument(string after)
    {
        // Each thread says it for itself: Windows doesn't tell about the hidden desktop from outside.
        var document = Wpf.Run(() => (GetActiveWindow(), GetFocus()));
        var bar = _stage.See(_ => (GetActiveWindow(), GetFocus()));
        Assert.True((_handle, _handle) == document, $"{after}: the document has lost the keyboard");
        Assert.True((0, 0) == bar, $"{after}: a window of the bar has it");
        Assert.True(Wpf.Run(() => _text.IsKeyboardFocused), $"{after}: the text box has lost the keyboard");
    }

    /// <summary>Presses it as the mouse does, and not only its command: that is what could give it the keyboard.</summary>
    private static void Press(ButtonBase button)
    {
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        button.ReleaseMouseCapture();
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>Every button that can be pressed there now, each on what is shown then.</summary>
    private int PressAll(Func<BarControl, FrameworkElement?> where, Action<BarControl> show)
    {
        var count = _stage.See(c =>
        {
            show(c);
            return Buttons(where(c)).Count;
        });
        for (var i = 0; i < count; i++)
        {
            var name = _stage.See(c =>
            {
                show(c);
                var all = Buttons(where(c));
                if (i >= all.Count) return "nothing";
                var said = Hands.NameOf(all[i]);
                Press(all[i]);
                return said;
            });
            StaysWithTheDocument(name);
        }
        return count;

        static List<ButtonBase> Buttons(FrameworkElement? view)
        {
            view?.UpdateLayout();
            return view is null ? [] : [.. Look.All<ButtonBase>(view).Where(b => b.IsHitTestVisible && b.IsVisible && b.IsEnabled && b is not RepeatButton)];
        }
    }

    [Fact]
    public void Every_state_of_the_bar_and_each_of_its_buttons()
    {
        var pressed = 0;
        foreach (var (name, look) in BarExamples.All(AppInfo.Name))
        {
            pressed += PressAll(c => c.View, c =>
            {
                c.Window.Show(true); // one of the buttons hides it
                c.View.Show(look);
                c.View.ShowTools(true, canHelp: true);
            });
            StaysWithTheDocument(name);
        }
        Assert.True(pressed > 150, $"{pressed}");
    }

    [Fact]
    public void Every_card_and_each_of_its_buttons()
    {
        var pressed = 0;
        string[] screens = ["commands/04-asking-before-it-sends", "commands/07-what-can-i-say", "commands/08-what-it-heard", "commands/10-asking-when-a-step-is-risky", "commands/13-did-you-mean",
            "dictation/02-unsure-words-marked", "dictation/03-fixing-a-word", "dictation/06-do-that-or-type-it", "every-start/03-only-asks-about-what-changed", "face-and-hands/10-smile-to-talk",
            "face-and-hands/13-thumbs-up-for-yes"];
        foreach (var screen in screens)
        {
            // Each part in the window that the bar has for its cards.
            var parts = _stage.See(_ => BarScenes.Of(screen, AppInfo.Name).Count(p => p.Part is not BarView));
            for (var i = 0; i < parts; i++)
            {
                pressed += PressAll(c => c.Cards.Window, c =>
                {
                    c.Cards.Window.Content = BarScenes.Of(screen, AppInfo.Name).Where(p => p.Part is not BarView).ElementAt(i).Part;
                    c.Cards.Window.Show(true);
                    c.Cards.Window.UpdateLayout();
                });
                StaysWithTheDocument($"{screen}, part {i}");
            }
        }
        Assert.True(pressed > 40, $"{pressed}");
    }

    /// <summary>As it is while the user works: things happen one after another, and its windows come and go.</summary>
    [Fact]
    public async Task Everything_that_comes_and_goes()
    {
        var bar = _stage.Bar;
        var word = new PanelText(1, "Notepad", [new PanelWord(0, "Ramon", Unsure.Yes), new PanelWord(1, "comes")]);
        (string, Action)[] steps =
        [
            ("listening", () => _stage.Hold(true)), ("ready", () => _stage.Hold(false)), ("done", () => _stage.Command("open mail", "Opened Mail")),
            ("a question", () => bar.Post(new Asks(MonoClock.Now, 5, 5, AskWhy.Risky, "Click Send", TimeSpan.FromSeconds(10)) { Button = "Send" })),
            ("no more question", () => bar.Post(new Did(MonoClock.Now, 5, DidKind.Declined, "Nothing was sent"))),
            ("the camera", () => bar.Post(new CameraIs(MonoClock.Now, true, true, true, false, ""))), ("a gesture", () => bar.Post(new GestureDid(MonoClock.Now, "smile", "listen"))),
            ("the panel", () => bar.Change(w => w with { Words = new PanelFacts([word], true, true) })),
            ("marks", () => bar.Post(new WordMarks(MonoClock.Now, _handle, [new WordMark(Unsure.Yes, 100, 100, 50, 20)]))),
            ("hidden", () => bar.Show(false)), ("shown", () => bar.Show(true)), ("at the bottom", () => bar.Change(w => w with { AtBottom = true })),
            ("dark", () => bar.Change(w => w with { Appearance = Theme.Appearance.Dark })), ("the panel is off", () => bar.Change(w => w with { Words = null })),
            ("no camera", () => bar.Post(new CameraIs(MonoClock.Now, false, false, false, false, ""))), ("the engine stops", () => bar.Connect(null)),
        ];
        foreach (var (name, step) in steps)
        {
            step();
            _stage.See(_ => 0);
            await Task.Delay(30);
            StaysWithTheDocument(name);
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern nint GetFocus();
}
