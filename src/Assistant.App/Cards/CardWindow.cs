using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Assistant.App.ViewModels;
using Assistant.Bar;
using Assistant.Theme;

namespace Assistant.App.Cards;

/// <summary>
/// The window of a card: where the bar's cards are, in front of other windows. When it comes by itself it never takes the keyboard, also not when it is
/// clicked: whoever is typing goes on typing. Opened with a button of ours it has the keyboard, and Esc closes it.
/// </summary>
internal sealed class CardWindow : Window
{
    /// <summary>From the top of the screen, as in the design: the bar is above it.</summary>
    internal const double FromTop = 88;

    /// <summary>A card that nobody has asked for goes by itself after this, but not while the pointer is over it.</summary>
    internal static TimeSpan Stays { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Room for the shadow.</summary>
    private const double Around = 32;

    /// <param name="wasAsked">The user has just pressed a button for it. False: it comes by itself.</param>
    /// <param name="atBottom">The status bar is at the bottom of the screen, so the card opens upwards.</param>
    public CardWindow(CardViewModel card, bool wasAsked, bool atBottom = false)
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
        if (!wasAsked)
        {
            SourceInitialized += (_, _) => CardSpot.NeverTakesTheKeyboard(this);
            // It is over everything, and neither the keyboard nor the voice reaches it. What it says is on the page Updates, too.
            var goes = new System.Windows.Threading.DispatcherTimer { Interval = Stays };
            goes.Tick += (_, _) =>
            {
                if (!IsMouseOver) Close();
            };
            goes.Start();
            Closed += (_, _) => goes.Stop();
        }
        SizeChanged += (_, _) =>
        {
            At = CardSpot.Put(this, Around, atBottom);
            Placed?.Invoke(At);
        };
        // Not before it is drawn: until then a tick that this card doesn't have is still there.
        ContentRendered += (_, _) =>
        {
            // A click would give a control the keyboard, and with it this window.
            if (!wasAsked) foreach (var control in Controls(view)) control.Focusable = false;
            if (wasAsked) Keys.GoTo(Keys.First(view, e => e.IsVisible));
            // A screen reader doesn't look at a window that has no keyboard.
            else Announce.Say(view, $"{card.Title}. {card.Words}");
        };
    }

    public CardViewModel Card { get; }

    /// <summary>Where the card is, in the design's pixels.</summary>
    public Rect At { get; private set; }

    /// <summary>It is there now, or somewhere else.</summary>
    public event Action<Rect>? Placed;

    private static IEnumerable<UIElement> Controls(DependencyObject inside)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(inside); i++)
        {
            var child = VisualTreeHelper.GetChild(inside, i);
            if (child is UIElement { Focusable: true } control) yield return control;
            foreach (var further in Controls(child)) yield return further;
        }
    }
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
