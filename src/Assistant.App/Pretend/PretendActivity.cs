using Assistant.App.Engine;

namespace Assistant.App.Pretend;

/// <summary>The list of the design, for --pretend, the pictures and the tests.</summary>
internal sealed class PretendActivity : IActivity
{
    public long Bytes => 0;

    public IReadOnlyList<ActivityLine> Now { get; } =
    [
        Line("Typed 17 words in Notepad", "You dictated, 3:42 pm", ["Copy", "Undo"], isDictation: true),
        Line("Clicked Send in Mail", "You said “click send”, then “yes”, 3:31 pm", [], "Can’t be undone"),
        Line("Allowed Printer Setup", "You said “allow 47”, 3:30 pm", [], "Can’t be undone"),
        Line("Opened Word", "You said “open Word”, 3:28 pm", ["Close it"]),
        Line("Did nothing", "It heard “open no bad” and wasn’t sure, 3:14 pm", ["Teach it"]),
    ];

    public string? Problem => null;

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public void Keep(bool on, int days)
    {
    }

    public void DeleteAll()
    {
    }

    public Task<string?> SaveAsync(string path) => Task.FromResult<string?>(null);

    public bool IsPretend => true;

    private static ActivityLine Line(string did, string help, string[] buttons, string? note = null, bool isDictation = false) =>
        new(did, DateTime.Now, did, help, isDictation, Buttons: buttons, Note: note);
}
