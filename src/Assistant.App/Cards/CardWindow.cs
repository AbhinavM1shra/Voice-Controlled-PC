using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App.Cards;

/// <summary>
/// The window of a card: under the status bar, in front of other windows. When it comes by itself it never takes the keyboard: whoever is typing goes
/// on typing. A click on it, or opening it with a button, gives it the keyboard. Esc closes it.
/// </summary>
internal sealed class CardWindow : Window
{
    /// <summary>From the top of the screen, as in the design: the bar is above it.</summary>
    internal const double FromTop = 88;

    /// <summary>Room for the shadow.</summary>
    private const double Around = 32;

    /// <param name="wasAsked">The user has just pressed a button for it. False: it comes by itself.</param>
    public CardWindow(CardViewModel card, bool wasAsked)
    {
        Card = card;
        Title = card.Title;
        (WindowStyle, ResizeMode, AllowsTransparency, Background) = (WindowStyle.None, ResizeMode.NoResize, true, Brushes.Transparent);
        (ShowActivated, ShowInTaskbar, Topmost) = (wasAsked, false, true);
        (SizeToContent, WindowStartupLocation) = (SizeToContent.WidthAndHeight, WindowStartupLocation.Manual);
        var area = SystemParameters.WorkArea;
        (MaxHeight, MaxWidth) = (area.Height, area.Width);
        var view = new CardView(card);
        // With large letters in Windows a card can be higher than the screen.
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = new Border { Padding = new Thickness(Around), Child = view } };
        (card.Close, card.Inside) = (Close, () => view);
        Closed += (_, _) => card.Closed();
        InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Escape, ModifierKeys.None));
        AutomationProperties.SetIsDialog(this, true);
        SizeChanged += (_, _) =>
        {
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = Math.Max(area.Top, Math.Min(area.Top + FromTop - Around, area.Bottom - ActualHeight));
        };
        // Not before it is drawn: until then a tick that this card doesn't have is still there.
        ContentRendered += (_, _) =>
        {
            if (wasAsked) Keys.GoTo(Keys.First(view, e => e.IsVisible));
            // A screen reader doesn't look at a window that has no keyboard.
            else Announce.Say(view, $"{card.Title}. {card.Words}");
        };
    }

    public CardViewModel Card { get; }
}

/// <summary>A card at its place on the design's screen, for the pictures and the tests.</summary>
internal sealed class CardSheet : Canvas
{
    public CardSheet(CardViewModel card)
    {
        View = new CardView(card);
        SetLeft(View, (1440 - card.Width) / 2);
        SetTop(View, CardWindow.FromTop);
        Children.Add(View);
    }

    public CardView View { get; }
}
