#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.App.Dialogs;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.SetUp;

/// <summary>
/// Ctrl+Shift+D: a small list of the ten things that can go wrong in set-up, to look at them without having the problem.
/// It is for us and not for users, so all of this file is left out of a Release build.
/// </summary>
internal static class ProblemList
{
    public static IReadOnlyList<Screen> Screens { get; } = [.. ScreenList.All.Where(s => s.Name.StartsWith("set-up-problems/", StringComparison.Ordinal))];

    /// <summary>Makes Ctrl+Shift+D work in a window.</summary>
    /// <param name="open">Opens the chosen screen.</param>
    public static void Attach(Window window, Action<string> open) =>
        window.InputBindings.Add(new KeyBinding(new RelayCommand(() => Show(window, open)), Key.D, ModifierKeys.Control | ModifierKeys.Shift));

    private static void Show(Window owner, Action<string> open)
    {
        string? chosen = null;
        var list = new Stack();
        list.SetResourceReference(Stack.GapProperty, "Gap.Buttons");
        var view = new DialogView { WindowTitle = "Set-up problems (Debug only)", HasOnlyClose = true, Content = list };
        foreach (var screen in Screens)
        {
            var button = new Button { Content = NameOf(screen), HorizontalAlignment = HorizontalAlignment.Stretch };
            button.SetResourceReference(FrameworkElement.StyleProperty, "Button.SecondarySmall");
            button.Click += (_, _) =>
            {
                chosen = screen.Name;
                Window.GetWindow(view)?.Close();
            };
            list.Children.Add(button);
        }
        DialogWindow.Show(owner, "set-up-problems", view, new Size(360, 500));
        // Only now: the list has to be gone before another window opens on top.
        if (chosen is not null) open(chosen);
    }

    /// <summary>"set-up-problems/05-no-internet" becomes "5 No internet".</summary>
    internal static string NameOf(Screen screen)
    {
        var file = screen.Name[(screen.Name.IndexOf('/') + 1)..].Split('-', 2);
        var words = file[1].Replace('-', ' ').Replace(" pc", " PC");
        return $"{int.Parse(file[0])} {char.ToUpperInvariant(words[0])}{words[1..]}";
    }
}
#endif
