using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Assistant.App.Dialogs;
using Assistant.App.Screens;
using Assistant.App.Cards;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;

namespace Assistant.App.Tests;

/// <summary>What a user would do, for the tests: open a screen, click a button, look where it went.</summary>
internal static class Hands
{
    /// <summary>A screen of the design, without a window.</summary>
    public static Stage Open(string name)
    {
        var screen = ScreenList.Find(name)!;
        return new Stage(screen.Draw!(), screen.Width, screen.Height);
    }

    /// <summary>What a layout file says about the inside of the page or window, without what is around it.</summary>
    public static List<LayoutItem> Inside(string name)
    {
        var items = LayoutFile.Read(name);
        // Of the screens about updates only the card is ours: the window behind it is an example, and the bar above it is the partner's.
        if (name.StartsWith("updates/", StringComparison.Ordinal))
        {
            var card = items.FindIndex(i => i.Depth == 1 && i.Rest.Contains("Shadow.Dialog", StringComparison.Ordinal));
            return [.. items.Skip(card).Take(1), .. items.Skip(card + 1).TakeWhile(i => i.Depth > 1)];
        }
        // The first file of a kind has the title bar; the others say that it is the same. Home's is tested with the main window.
        return items.Any(i => i is { Name: "Title bar" } && !i.Rest.StartsWith("the same as", StringComparison.Ordinal)) && name != MainView.Home
            ? [.. items] : [.. items.SkipWhile(i => i.Name != "Page")];
    }

    /// <summary>The file name of the page that is open, with its tab; null in a window on top.</summary>
    public static string? Page(Stage stage) => stage.View switch
    {
        MainView { Shell: var shell } => shell.Current.View.DataContext is YourWordsViewModel words ? YourWordsViewModel.Screens[words.Tab] : shell.Current.Screen,
        SetUpView { SetUp: var setUp } => setUp.CurrentScreen,
        _ => null,
    };

    public static void Click(ButtonBase button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        button.Command?.Execute(button.CommandParameter);
    }

    /// <summary>The button with these words.</summary>
    public static Button Called(DependencyObject view, string words) => Look.All<Button>(view).Single(b => Equals(b.Content, words));

    /// <summary>The window that a screen of the design belongs in.</summary>
    public static Window WindowFor(string name) => ScreenList.Find(name)!.Draw!() switch
    {
        MainView view => new MainWindow(view),
        SetUpView view => new SetUpWindow(view),
        DialogView view => new DialogWindow(name, view),
        CardSheet sheet => new CardWindow((CardViewModel)sheet.View.DataContext, wasAsked: true),
        var other => throw new ArgumentException($"{name} is a {other.GetType().Name}"),
    };

    /// <summary>Shows a real window, with the keyboard. Nobody sees it: see <see cref="Wpf"/>.</summary>
    public static void InWindow(Window window, Action check)
    {
        try
        {
            window.Show();
            window.Activate();
            Stage.Wait();
            check();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Presses a key in the window that has the keyboard, the way WPF gets it from Windows. The keys that are held with it are
    /// set for this thread only, so the real keyboard and other programs notice nothing.
    /// </summary>
    public static void Press(Key key, ModifierKeys held = ModifierKeys.None)
    {
        const byte down = 0x80;
        var before = new byte[256];
        Assert.True(GetKeyboardState(before));
        var now = (byte[])before.Clone();
        foreach (var (modifier, code) in ((ModifierKeys, int)[])[(ModifierKeys.Shift, 0x10), (ModifierKeys.Control, 0x11), (ModifierKeys.Alt, 0x12)])
        {
            // The key itself, and the one at the left of the keyboard. The one at the right is not held.
            var left = 0xA0 + (code - 0x10) * 2;
            now[code] = now[left] = held.HasFlag(modifier) ? down : (byte)0;
            now[left + 1] = 0;
        }
        var source = Keyboard.PrimaryDevice.ActiveSource;
        Assert.True(source is not null, "no window has the keyboard");
        try
        {
            Assert.True(SetKeyboardState(now));
            foreach (var part in (RoutedEvent[])[Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent])
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = part });
        }
        finally
        {
            SetKeyboardState(before);
        }
        Stage.Wait();
    }

    /// <summary>What a screen reader and our voice commands call the control that has the keyboard.</summary>
    public static string Focused => Keyboard.FocusedElement is UIElement element ? NameOf(element) : "nothing";

    /// <summary>The small text that a screen reader says after the name.</summary>
    public static string HelpOf(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element)?.GetHelpText() ?? "";

    public static string NameOf(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? element.GetType().Name;

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] state);

    [DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    /// <summary>What Windows hears when it asks what is at a place in the window: 1 the inside, 2 the title bar, 9 the maximise button, 10 to 17 an edge.</summary>
    public static int HitTest(Window window, FrameworkElement view, double x, double y)
    {
        var point = view.PointToScreen(new Point(x, y));
        return (int)SendMessage(new WindowInteropHelper(window).Handle, 0x84, 0, (nint)(((int)point.Y << 16) | ((int)point.X & 0xFFFF)));
    }

    [DllImport("user32.dll")]
    public static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    /// <summary>Catches the windows and tips that would open, so that nothing appears on the screen.</summary>
    public sealed class Catch : IDisposable
    {
        private readonly Action<Window> _window = Windows.ShowOnTop;
        private readonly Action<ToolTip> _tip = NotYet.Open;

        public Catch(List<string> windows, List<ToolTip> tips)
        {
            Windows.ShowOnTop = window => windows.Add(window switch
            {
                DialogWindow dialog => dialog.Screen,
                SetUpWindow setUp => setUp.View.SetUp.CurrentScreen,
                _ => window.Title,
            });
            NotYet.Open = tips.Add;
        }

        public void Dispose() => (Windows.ShowOnTop, NotYet.Open) = (_window, _tip);
    }
}
