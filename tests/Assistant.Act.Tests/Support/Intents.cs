using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Tests.Support;

/// <summary>Intent builders for tests. Snapshot 900 is <see cref="Screens.Outlook"/>'s id.</summary>
public static class Intents
{
    private static int _nextId = 1;

    public static readonly IntentTarget Send = new("c1", "Send", "Button", "Outlook");

    public static Intent Command(
        IntentAction action, double confidence = 0.95, IntentTarget? target = null, JsonObject? args = null, int snapshotId = 900) =>
        Make(IntentKind.Command, action, confidence, target, args, snapshotId);

    /// <summary>A command whose target is only the nearest match to what was heard ("click sand" for Send): below 0.85 Block 9 asks about it.</summary>
    public static Intent Nearest(IntentAction action, double confidence, IntentTarget target) =>
        Command(action, confidence, target, new JsonObject { ["match_score"] = 0.85 });

    public static Intent Dictation(string text, double confidence = 0.9, int snapshotId = 900) =>
        Make(IntentKind.Dictation, IntentAction.TypeText, confidence, null, new JsonObject { ["text"] = text }, snapshotId);

    public static Intent NoneKind(double confidence = 0.99) =>
        Make(IntentKind.None, IntentAction.None, confidence, null, new JsonObject { ["reason"] = "no_match" }, 900);

    public static Intent Clarify(double confidence = 0.9) =>
        Make(IntentKind.Clarify, IntentAction.AskUser, confidence, null, IntentArgs.From(new ClarifyArgs(
            "Send, or Sent Items?",
            [new ClarifyOption("c1", "Send", 0.75), new ClarifyOption("c3", "Sent Items", 0.72)])), 900);

    public static Intent Make(
        IntentKind kind, IntentAction action, double confidence, IntentTarget? target, JsonObject? args, int snapshotId)
    {
        var id = Interlocked.Increment(ref _nextId);
        return new Intent
        {
            TMs = 1000 + id,
            IntentId = id,
            UtteranceId = id,
            SnapshotId = snapshotId,
            Source = IntentSource.Speech,
            Kind = kind,
            Action = action,
            Target = target,
            Args = args ?? [],
            Confidence = confidence,
            TStartMs = 500,
            TEndMs = 900,
        };
    }
}

/// <summary>Screen snapshots for tests (the same apps as the harness fakes).</summary>
public static class Screens
{
    public static ScreenSnapshot Outlook(int snapshotId = 900, FocusedField? field = null) => new()
    {
        TMs = 100,
        SnapshotId = snapshotId,
        FocusedApp = new FocusedApp("OUTLOOK.EXE", "Outlook", "Re: Quarterly review - Message"),
        FocusedField = field ?? new FocusedField("Message body", "Document", FieldKind.RichText, IsPassword: false),
        ListState = ListState.None,
        Controls =
        [
            new ControlInfo("c1", "Send", "Button", "SendButton", [12, 140, 64, 56], [ControlPattern.Invoke], true),
            new ControlInfo("c2", "Attach File", "Button", "AttachFile", [90, 140, 72, 56], [ControlPattern.Invoke, ControlPattern.ExpandCollapse], true),
            new ControlInfo("c3", "Sent Items", "TreeItem", "Folder_SentItems", [8, 420, 180, 28], [ControlPattern.SelectionItem], true),
            new ControlInfo("c4", "Message body", "Document", "Body", [200, 300, 900, 500], [ControlPattern.Value], true),
        ],
    };
}

/// <summary>An <see cref="IScreenModel"/> whose snapshot the test sets. Like the live one, it remembers the recent ones.</summary>
public sealed class StaticScreen : IScreenModel
{
    private readonly Platform.RecentSnapshots _recent = new();
    private ScreenSnapshot _current;

    public StaticScreen(ScreenSnapshot snapshot) => _current = _recent.Add(snapshot);

    public ScreenSnapshot Current
    {
        get => _current;
        set => _current = _recent.Add(value);
    }

    public ScreenSnapshot? Find(int snapshotId) => _recent.Find(snapshotId);
}

/// <summary>A clock that counts up by one per reading.</summary>
public sealed class CountingClock : IClock
{
    private long _now = 10_000;

    public long NowMs => Interlocked.Increment(ref _now);
}
