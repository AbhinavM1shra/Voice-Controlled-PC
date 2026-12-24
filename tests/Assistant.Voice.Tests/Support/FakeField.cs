using Assistant.Feedback;

namespace Assistant.Voice.Tests;

/// <summary>A text field as UI Automation would read it.</summary>
internal sealed class FakeField : IDocumentText
{
    public string Text { get; set; } = "";

    public int Caret { get; set; }

    public int Selected { get; set; }

    /// <summary>Readings that fail (an app not answering, a closed window).</summary>
    public bool Gone { get; set; }

    public string? NoText { get; set; }

    /// <summary>Texts the next readings show first (Block 10's keys still on their way).</summary>
    public Queue<string> Late { get; } = new();

    public object Element { get; } = new();

    public int Reads { get; private set; }

    /// <summary>Select finds other text where the word should be (UI Automation's positions disagree).</summary>
    public bool Misplaced { get; set; }

    /// <summary>The window in front (the field's is 1).</summary>
    public nint Front { get; set; } = 1;

    /// <summary>The focused field's key ("field-1" is the field dictated into).</summary>
    public string FocusedKey { get; set; } = "field-1";

    /// <summary>Chrome's address bar (17 Dec 2026): one line, and it reads as its own name when empty.</summary>
    public string? Name { get; set; }

    public bool OneLine { get; set; }

    private string Shown => Text.Length == 0 && Name is not null ? Name : Text;

    public DocumentRead? ReadFocused() => Gone ? null
        : new DocumentRead(Element, FocusedKey, 1, "notepad", NoText is null ? Shown : null, NoText) { Name = Name, OneLine = OneLine };

    public string? Read(object element)
    {
        Reads++;
        if (Gone) return null;
        return Late.TryDequeue(out var early) ? early : Shown;
    }

    public bool Select(object element, int start, string expected)
    {
        if (Misplaced || start < 0 || start + expected.Length > Text.Length || Text.Substring(start, expected.Length) != expected) return false;
        (Caret, Selected) = (start, expected.Length);
        return true;
    }

    /// <summary>The app does not say what is selected this time.</summary>
    public bool NoSelection { get; set; }

    public (int Start, string Text)? Selection(object element) => NoSelection ? null : (Caret, Text.Substring(Caret, Selected));

    public nint Foreground() => Front;

    public bool PutCaret(object element, int start, int length)
    {
        if (NoCaret || start < 0 || start + length > Text.Length) return false;
        (Caret, Selected) = (start, length);
        return true;
    }

    /// <summary>The app lets nobody put the caret somewhere.</summary>
    public bool NoCaret { get; set; }

    public bool Focus(object element)
    {
        if (!CanFocus) return false;
        FocusedKey = "field-1";
        return true;
    }

    public bool CanFocus { get; set; } = true;

    public IReadOnlyList<ScreenBox>? Places(object element, int start, string expected) =>
        start < 0 || start + expected.Length > Text.Length || Text.Substring(start, expected.Length) != expected ? null : [new ScreenBox(start * 10, 40, expected.Length * 10, 20)];

    /// <summary>How far the text is scrolled.</summary>
    public int Scrolled { get; set; }

    public IHeldWords? Hold(object element, IReadOnlyList<(int Start, string Text)> words) =>
        words.All(w => w.Start + w.Text.Length <= Text.Length && Text.Substring(w.Start, w.Text.Length) == w.Text) ? new Held(this, Text, Scrolled, words) : null;

    private sealed class Held(FakeField of, string text, int scrolled, IReadOnlyList<(int Start, string Text)> words) : IHeldWords
    {
        public IReadOnlyList<IReadOnlyList<ScreenBox>> Boxes { get; } = [.. words.Select(w => (IReadOnlyList<ScreenBox>)[new ScreenBox(w.Start * 10, 40 - scrolled, w.Text.Length * 10, 20)])];

        public bool IsStill() => of.Text == text && of.Scrolled == scrolled;
    }

    /// <summary>Types at the caret, over the selection.</summary>
    public void Type(string text)
    {
        Text = Text[..Caret] + text + Text[(Caret + Selected)..];
        Caret += text.Length;
        Selected = 0;
    }

    /// <summary>Selects <paramref name="what"/> (its first occurrence from <paramref name="from"/>).</summary>
    public void SelectText(string what, int from = 0) => (Caret, Selected) = (Text.IndexOf(what, from, StringComparison.Ordinal), what.Length);

    public void Backspace()
    {
        if (Selected > 0)
        {
            Type("");
            return;
        }
        Text = Text[..(Caret - 1)] + Text[Caret..];
        Caret--;
    }
}
