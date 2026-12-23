#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.ViewModels;

namespace Assistant.App;

/// <summary>
/// Ctrl+Shift+L: the engine's last lines, for finding problems. They hold spoken words, so they are only shown, and never
/// written to a file. It is for us and not for users, so all of this file is left out of a Release build.
/// </summary>
internal static class LinesWindow
{
    /// <summary>Makes Ctrl+Shift+L work in a window.</summary>
    public static void Attach(Window window, IVoice voice)
    {
        Window? open = null;
        window.InputBindings.Add(new KeyBinding(new RelayCommand(() =>
        {
            if (open is null)
            {
                open = Make(voice);
                open.Closed += (_, _) => open = null;
                Windows.Show(open);
            }
            else
            {
                open.Activate();
            }
        }), Key.L, ModifierKeys.Control | ModifierKeys.Shift));
    }

    private static DialogWindow Make(IVoice voice)
    {
        var lines = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        lines.SetResourceReference(FrameworkElement.StyleProperty, "Field");
        lines.SetResourceReference(Control.FontFamilyProperty, "Font.Mono");
        System.Windows.Automation.AutomationProperties.SetName(lines, "The engine's last lines");
        var window = new DialogWindow("lines", new DialogView { WindowTitle = "The engine's last lines (Debug only)", HasOnlyClose = true, Content = lines }, new Size(900, 640));
        lines.Height = 540;
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Fill(), window.Dispatcher);
        window.Closed += (_, _) => timer.Stop();
        Fill();
        return window;

        void Fill()
        {
            var now = string.Join(Environment.NewLine, voice.Lines);
            // Not while some of it is marked: it would lose the marks.
            if (now == lines.Text || lines.SelectionLength > 0) return;
            lines.Text = now;
            lines.ScrollToEnd();
        }
    }
}
#endif
