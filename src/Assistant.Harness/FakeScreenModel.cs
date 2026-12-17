using Assistant.Contracts;

namespace Assistant.Harness;

public enum FakeApp { Outlook, Word, Chrome }

/// <summary>
/// Stands in for Part 3. Hard-coded snapshots of the Outlook and Word screens used in
/// examples.json (same control ids, names, types and patterns), and a Chrome new tab for trying
/// browser commands on the SLM (:plan). Every change makes a new snapshot_id, as a real screen
/// model would.
/// </summary>
public sealed class FakeScreenModel : IScreenModel
{
    private readonly IClock _clock;
    private int _nextSnapshotId;
    private FakeApp _app;
    private ListState _listState;

    public FakeScreenModel(IClock clock, FakeApp app = FakeApp.Outlook, int firstSnapshotId = 900)
    {
        _clock = clock;
        _app = app;
        _nextSnapshotId = firstSnapshotId;
        Current = Build();
    }

    public ScreenSnapshot Current { get; private set; }

    public FakeApp App => _app;

    public void Focus(FakeApp app)
    {
        _app = app;
        _listState = ListState.None;
        Current = Build();
    }

    public void SetListState(ListState state)
    {
        _listState = state;
        Current = Build();
    }

    /// <summary>False: focus is on the window, not in a text field (focused_field null), which means command mode.</summary>
    public void SetFieldFocused(bool focused)
    {
        _fieldFocused = focused;
        Current = Build();
    }

    private bool _fieldFocused = true;

    private ScreenSnapshot Build()
    {
        var snapshot = _app switch
        {
            FakeApp.Outlook => Outlook(_nextSnapshotId++, _clock.NowMs, _listState),
            FakeApp.Chrome => Chrome(_nextSnapshotId++, _clock.NowMs, _listState),
            _ => Word(_nextSnapshotId++, _clock.NowMs, _listState),
        };
        return _fieldFocused ? snapshot : snapshot with { FocusedField = null };
    }

    public static ScreenSnapshot Outlook(int snapshotId, long tMs, ListState listState = ListState.None) => new()
    {
        TMs = tMs,
        SnapshotId = snapshotId,
        FocusedApp = new FocusedApp("OUTLOOK.EXE", "Outlook", "Re: Quarterly review - Message"),
        FocusedField = new FocusedField("Message body", "Document", FieldKind.RichText, IsPassword: false),
        ListState = listState,
        Controls =
        [
            new ControlInfo("c1", "Send", "Button", "SendButton", [12, 140, 64, 56], [ControlPattern.Invoke], true),
            new ControlInfo("c2", "Attach File", "Button", "AttachFile", [90, 140, 72, 56], [ControlPattern.Invoke, ControlPattern.ExpandCollapse], true),
            new ControlInfo("c3", "Sent Items", "TreeItem", "Folder_SentItems", [8, 420, 180, 28], [ControlPattern.SelectionItem], true),
            new ControlInfo("c4", "Message body", "Document", "Body", [200, 300, 900, 500], [ControlPattern.Value], true),
        ],
    };

    /// <summary>
    /// 15 Dec 2026: Chrome on a new tab, the page focused (no text field), for browser commands such as
    /// "open a new tab and open YouTube in it". Names as Chrome gives them to UI Automation.
    /// </summary>
    public static ScreenSnapshot Chrome(int snapshotId, long tMs, ListState listState = ListState.None) => new()
    {
        TMs = tMs,
        SnapshotId = snapshotId,
        FocusedApp = new FocusedApp("chrome.exe", "Google Chrome", "New Tab - Google Chrome"),
        FocusedField = null,
        ListState = listState,
        OpenApps = ["Google Chrome", "Outlook", "Word"],
        Controls =
        [
            new ControlInfo("c1", "New Tab - Google Chrome", "Window", "Chrome_WidgetWin_1", [0, 0, 1920, 1080], [ControlPattern.Window], true),
            new ControlInfo("c2", "New Tab", "TabItem", "", [10, 8, 240, 34], [ControlPattern.SelectionItem], true),
            new ControlInfo("c3", "New Tab", "Button", "", [254, 8, 34, 34], [ControlPattern.Invoke], true),
            new ControlInfo("c4", "Back", "Button", "", [8, 48, 34, 34], [ControlPattern.Invoke], true),
            new ControlInfo("c5", "Reload", "Button", "", [84, 48, 34, 34], [ControlPattern.Invoke], true),
            new ControlInfo("c6", "Address and search bar", "Edit", "", [160, 48, 1400, 34], [ControlPattern.Value], true),
            new ControlInfo("c7", "Bookmark this tab", "Button", "", [1520, 48, 34, 34], [ControlPattern.Invoke], true),
        ],
    };

    public static ScreenSnapshot Word(int snapshotId, long tMs, ListState listState = ListState.None) => new()
    {
        TMs = tMs,
        SnapshotId = snapshotId,
        FocusedApp = new FocusedApp("WINWORD.EXE", "Word", "Report.docx - Word"),
        FocusedField = new FocusedField("Page 1 content", "Document", FieldKind.RichText, IsPassword: false),
        ListState = listState,
        Controls =
        [
            new ControlInfo("c1", "Report.docx - Word", "Window", "WordMainWindow", [0, 0, 1920, 1080], [ControlPattern.Window], true),
            new ControlInfo("c2", "Bold", "Button", "Bold", [300, 90, 28, 28], [ControlPattern.Toggle], true),
            new ControlInfo("c3", "Page 1 content", "Document", "Body", [400, 200, 1100, 800], [ControlPattern.Value, ControlPattern.Scroll], true),
        ],
    };
}
