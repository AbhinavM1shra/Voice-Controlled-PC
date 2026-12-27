using Assistant.Act.Platform;

namespace Assistant.Act.Tests.Support;

/// <summary>
/// What a text box does with keys. As in Word, Notepad and most others, all that is typed in one go is one step for Ctrl+Z, whoever has typed it, and what comes
/// back with Ctrl+Z is selected.
/// </summary>
public sealed class FakeEditor
{
    private readonly Stack<(string Text, int Start, int End)> _undo = [], _redo = [];
    private bool _typing;

    private string _text = "";

    public string Text
    {
        get
        {
            Fetch();
            return _text;
        }
        private set => _text = value;
    }
    public int Start { get; private set; }
    public int End { get; private set; }

    /// <summary>What Ctrl+V puts in.</summary>
    public string Clip { get; set; } = "";

    /// <summary>False: it is a box that says nothing about its text.</summary>
    public bool CanBeRead { get; set; } = true;

    /// <summary>It says what stands in it, and can't select.</summary>
    public bool CanSelect { get; set; } = true;

    public CaretPlace? Place
    {
        get
        {
            Fetch();
            return CanBeRead ? new(Text[..Start], Text[Start..End], Text[End..]) : null;
        }
    }

    // ---- A slow app (27 Dec 2026) ---------------------------------------------------------------------------------------

    /// <summary>So long after a letter came, by how many have come, it fetches all that wait. Each is then the letter that came last, as in Notepad.</summary>
    public Func<int, int> LagMs { get; set; } = _ => 0;

    private readonly List<char> _waiting = [];
    private long _since;
    private int _came;

    /// <summary>One letter as Block 10 types it.</summary>
    public void Send(char letter)
    {
        Fetch();
        if (_waiting.Count == 0) _since = Environment.TickCount64;
        _waiting.Add(letter);
        _came++;
        Fetch();
    }

    private void Fetch()
    {
        if (_waiting.Count == 0 || Environment.TickCount64 - _since < LagMs(_came)) return;
        var letters = new string(_waiting[^1], _waiting.Count);
        _waiting.Clear();
        Type(letters);
    }

    public BeforeCursor Select(string text)
    {
        if (!CanBeRead) return BeforeCursor.CantRead;
        // Its line ends are two letters, and ours are one.
        var length = Start != End ? 0 : Enumerable.Range(text.Length, text.Length + 1).LastOrDefault(l => l <= Start && OwnText.Same(Text[(Start - l)..Start], text));
        if (length == 0) return BeforeCursor.SomethingElse;
        if (!CanSelect) return BeforeCursor.CantRead;
        Start -= length;
        return BeforeCursor.Selected;
    }

    /// <summary>Block 10 or the user types.</summary>
    public void Type(string text)
    {
        if (!_typing || Start != End) Keep();
        Put(text);
        _typing = true;
    }

    /// <summary>The user puts the cursor there, or selects.</summary>
    public void Click(int start, int? end = null)
    {
        (Start, End) = (start, end ?? start);
        _typing = false;
    }

    public void Press(params Key[] chord)
    {
        switch (string.Join('+', chord))
        {
            case "Enter" or "Shift+Enter":
                Type("\r\n");
                break;
            case "Backspace":
                if (Start == End && Start == 0) break;
                Keep();
                if (Start == End) Start--;
                Put("");
                break;
            case "Delete" when Start != End:
                Keep();
                Put("");
                break;
            case "Left":
                Click(Start == End ? Math.Max(0, Start - 1) : Start);
                break;
            case "Right":
                Click(Start == End ? Math.Min(Text.Length, End + 1) : End);
                break;
            case "Shift+Left":
                (Start, _typing) = (Math.Max(0, Start - 1), false);
                break;
            case "Home":
                Click(Text.LastIndexOf('\n', Math.Max(0, Start - 1)) + 1);
                break;
            case "End":
                Click(Text.IndexOf('\r', Start) is >= 0 and var line ? line : Text.Length);
                break;
            case "Ctrl+X":
                Keep();
                Clip = Text[Start..End];
                Put("");
                break;
            case "Ctrl+V":
                Keep();
                Put(Clip);
                break;
            case "Ctrl+Z" when _undo.TryPop(out var before):
                _redo.Push((Text, Start, End));
                (Text, Start, End) = before;
                _typing = false;
                break;
            case "Ctrl+Y" when _redo.TryPop(out var after):
                _undo.Push((Text, Start, End));
                (Text, Start, End) = after;
                _typing = false;
                break;
        }
    }

    private void Keep()
    {
        _undo.Push((Text, Start, End));
        _redo.Clear();
        _typing = false;
    }

    private void Put(string text)
    {
        Text = Text[..Start] + text + Text[End..];
        Start = End = Start + text.Length;
    }
}
