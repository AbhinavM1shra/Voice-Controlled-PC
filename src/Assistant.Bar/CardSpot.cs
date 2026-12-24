using System.Windows;
using System.Windows.Interop;

namespace Assistant.Bar;

/// <summary>For a card that is a window of the app's own, such as "What's new": it opens where the bar's cards do.</summary>
public static class CardSpot
{
    /// <summary>The window is never the active one, also not when it is clicked. Call it when the window has a handle.</summary>
    public static void NeverTakesTheKeyboard(Window window) => Native.NeverActivate(new WindowInteropHelper(window).Handle, clicksGoThrough: false);

    /// <summary>Under the bar in the middle of the main screen, or above it when the bar is at the bottom. Returns where the card is now, in the design's pixels.</summary>
    /// <param name="around">Room for the shadow inside the window, on each side.</param>
    public static Rect Put(Window window, double around, bool atBottom)
    {
        var screen = MainScreen.Now;
        var card = new Size(Math.Max(0, window.ActualWidth - 2 * around), Math.Max(0, window.ActualHeight - 2 * around));
        var at = CardPlace.Of(card, screen.Room, BarAt(screen.Room, atBottom), atBottom, []);
        Native.Move(new WindowInteropHelper(window).Handle, screen.ToPixels(new Point(at.X - around, at.Y - around)));
        return new Rect(at, card);
    }

    internal static readonly Size Bar = new(560, 64);

    /// <summary>Where the bar is, also when it is hidden.</summary>
    internal static Rect BarAt(Size room, bool atBottom) => new(new Point((room.Width - Bar.Width) / 2, atBottom ? room.Height - BarControl.FromEdge - Bar.Height : BarControl.FromEdge), Bar);
}
