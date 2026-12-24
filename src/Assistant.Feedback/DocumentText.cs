namespace Assistant.Feedback;

/// <summary>The focused text element as read once.</summary>
/// <param name="Element">The element itself, for later reads (opaque here).</param>
/// <param name="Key">Stays the same for the same element while it lives.</param>
/// <param name="Window">The window it was read in (the one in front).</param>
/// <param name="Process">Its process name, for notices.</param>
/// <param name="Text">The whole text through the text pattern; null when it cannot be had (<paramref name="NoText"/> says why).</param>
/// <param name="NoText">Why there is no text: no text pattern, a password, too long.</param>
public sealed record DocumentRead(object Element, string Key, nint Window, string Process, string? Text, string? NoText = null)
{
    /// <summary>Round 3: the field's own name; an empty field can read back as it ("Address and search bar").</summary>
    public string? Name { get; init; }

    /// <summary>Round 3: the hint an empty field shows ("Search Google or type a URL"), when it has one.</summary>
    public string? Placeholder { get; init; }

    /// <summary>Round 3: a field of one line (address bar, search box): Enter submits it.</summary>
    public bool OneLine { get; init; }
}

/// <summary>Words of a document whose places are known.</summary>
public interface IHeldWords
{
    /// <summary>For each word a box for each line it is on, and none when it can't be seen as a whole or another text is there.</summary>
    IReadOnlyList<IReadOnlyList<ScreenBox>> Boxes { get; }

    /// <summary>They are still there. This is quick: only the first and the last are looked at, because a text moves as a whole.</summary>
    bool IsStill();
}

/// <summary>A place on the screen, in real pixels.</summary>
public readonly record struct ScreenBox(double X, double Y, double Width, double Height);

/// <summary>Reads (and, for the panel, selects) text in the app in front. UI Automation in the app; a fake in tests.</summary>
public interface IDocumentText
{
    /// <summary>The focused element now; null when nothing is focused or it cannot be read.</summary>
    DocumentRead? ReadFocused();

    /// <summary>An element's whole text now; null when it is gone or cannot be read this time.</summary>
    string? Read(object element);

    /// <summary>
    /// Selects <paramref name="expected"/> at <paramref name="start"/> (an index into <see cref="Read"/>'s
    /// text) in the element, only if the text there is exactly that, and only if the selection then
    /// is exactly that. False: the text is not there (nothing was selected), or the selection is not it.
    /// </summary>
    bool Select(object element, int start, string expected);

    /// <summary>The selection (or caret, when empty) and where it starts, as an index into <see cref="Read"/>'s text; null when unknown.</summary>
    (int Start, string Text)? Selection(object element);

    /// <summary>The window in front now.</summary>
    nint Foreground();

    /// <summary>Puts the caret at <paramref name="start"/>, or selects so many characters from there. False: the app doesn't let us, or the text is shorter.</summary>
    bool PutCaret(object element, int start, int length) => false;

    /// <summary>Gives the element the keyboard, in the window in front.</summary>
    bool Focus(object element) => false;

    /// <summary>
    /// Where <paramref name="expected"/> is on the screen now, in real pixels: a box for each line it is on. Null: the text there is another one, or the app
    /// doesn't say. Empty: it is not to be seen now.
    /// </summary>
    IReadOnlyList<ScreenBox>? Places(object element, int start, string expected) => null;

    /// <summary>The places of several words at once, in their order in the text, to look at again and again. Null: the app doesn't say.</summary>
    IHeldWords? Hold(object element, IReadOnlyList<(int Start, string Text)> words) => null;
}
