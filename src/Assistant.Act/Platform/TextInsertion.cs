namespace Assistant.Act.Platform;

/// <summary>
/// The clipboard as pasting needs it (20 Dec 2026): all of what it holds saved, text put on it, and the
/// saved contents put back only while nobody else has changed it.
/// </summary>
public interface IClipboard
{
    /// <summary>Goes up at every change, by any app.</summary>
    uint Sequence { get; }

    /// <summary>A copy of what it holds, or null when that could not be put back as it was (then do not paste).</summary>
    object? Save();

    /// <summary>Puts text on it. <paramref name="passing"/>: kept out of clipboard history and cloud sync. False: another app holds it.</summary>
    bool SetText(string text, bool passing);

    /// <summary>Puts <see cref="Save"/>'s copy back if the sequence is still <paramref name="onlyIf"/>. False: it was not put back.</summary>
    bool Restore(object saved, uint onlyIf);
}

/// <summary>
/// How type_text gets words into an app (understand.yaml dictation:, 20 Dec 2026). Set on
/// <see cref="ActPlatform.Insertion"/> by the app; null there: keys only, as before. The rules come
/// from Hex (MIT): its Windows paste, clipboard restore, shell target and return-to-app.
/// </summary>
public sealed class TextInsertion(IClipboard clipboard)
{
    /// <summary>Remote desktops pass the clipboard on late: wait before pasting there, and longer before putting it back.</summary>
    public static IReadOnlySet<string> RemoteDesktops { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mstsc", "msrdc", "horizon-client", "vmware-view" };

    /// <summary>Terminals, where Ctrl+Shift+V pastes. A console window belongs to the shell running in it.</summary>
    public static IReadOnlySet<string> Terminals { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "WindowsTerminal", "conhost", "OpenConsole", "cmd", "powershell", "pwsh", "wsl", "alacritty", "wezterm-gui" };

    /// <summary>The desktop, the taskbars and the taskbar's overflow: words typed there are lost.</summary>
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
        { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" };

    public bool Paste { get; init; } = true;
    public int PasteOverChars { get; init; } = 40;
    public IReadOnlySet<string> PasteAlwaysIn { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> PasteNeverIn { get; init; } = new HashSet<string>();
    public bool CheckTarget { get; init; } = true;
    public bool ReturnToApp { get; init; } = true;

    /// <summary>How long text waits for Shift, Ctrl, Alt and Win to come up; then it is not typed.</summary>
    public TimeSpan KeysHeldWait { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan RestoreAfter { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan RemoteRestoreAfter { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan RemotePasteDelay { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>A second paste waits until the first is this old, so the app has read the first text.</summary>
    public TimeSpan BetweenPastes { get; init; } = TimeSpan.FromMilliseconds(200);

    private readonly Lock _gate = new();
    private Pending? _pending;

    private sealed class Pending(object saved, uint ours, long at)
    {
        public object Saved { get; } = saved;
        public uint Ours { get; } = ours;
        public long At { get; } = at;
        public Task Restored { get; set; } = Task.CompletedTask;
    }

    /// <summary>
    /// No window, or Explorer's desktop or taskbar: nothing takes text there, except a rename box on
    /// the desktop (an edit control has the keyboard).
    /// </summary>
    public static bool IsShell(nint window, string process, string windowClass, string focusedClass) =>
        window == 0
        || (process.Equals("explorer", StringComparison.OrdinalIgnoreCase) && ShellClasses.Contains(windowClass)
            && !focusedClass.Equals("edit", StringComparison.OrdinalIgnoreCase)
            && !focusedClass.StartsWith("richedit", StringComparison.OrdinalIgnoreCase));

    /// <summary>This text goes into this app through the clipboard.</summary>
    public bool ShouldPaste(string text, string process) =>
        Paste && text.Length > 0 && process.Length > 0 && !PasteNeverIn.Contains(process)
        && (text.Length > PasteOverChars || text.Contains('\n') || PasteAlwaysIn.Contains(process)); // a typed line break can send a message

    /// <summary>This app takes a paste, also of a short text: for what came out wrong when it was typed.</summary>
    public bool CanPaste(string process) => Paste && process.Length > 0 && !PasteNeverIn.Contains(process);

    /// <summary>The paste shortcut for an app.</summary>
    public static Key[] Chord(string process) => Terminals.Contains(process) ? [Key.Ctrl, Key.Shift, Key.V] : [Key.Ctrl, Key.V];

    /// <summary>
    /// Puts the text on the clipboard, pastes it, and has the old contents put back a moment later if
    /// nothing else has changed the clipboard by then. False: nothing was sent (the clipboard is busy
    /// or holds something that could not be put back): type the text instead.
    /// </summary>
    /// <param name="arrived">The box shows the text. A slow app reads the clipboard late, and then it must not be the user's own again: that would be pasted.</param>
    public bool TryPaste(string text, string process, IInput input, CancellationToken cancel, Func<bool>? arrived = null)
    {
        Pending? last;
        lock (_gate) last = _pending;
        if (last is not null)
        {
            var left = BetweenPastes - TimeSpan.FromMilliseconds(Environment.TickCount64 - last.At);
            if (left > TimeSpan.Zero) cancel.WaitHandle.WaitOne(left);
        }
        cancel.ThrowIfCancellationRequested();
        var remote = RemoteDesktops.Contains(process);
        Pending mine;
        lock (_gate)
        {
            var before = clipboard.Sequence;
            // Two dictations in a row: what must come back is what was there before the first.
            var saved = _pending is { } p && p.Ours == before ? p.Saved : clipboard.Save();
            if (saved is null || clipboard.Sequence != before) return false;
            if (!clipboard.SetText(text, passing: true))
            {
                _pending = null;
                return false;
            }
            mine = new Pending(saved, clipboard.Sequence, Environment.TickCount64);
            _pending = mine;
        }
        try
        {
            if (remote && cancel.WaitHandle.WaitOne(RemotePasteDelay)) cancel.ThrowIfCancellationRequested();
            input.Press(Chord(process));
        }
        finally
        {
            mine.Restored = RestoreLaterAsync(mine, remote ? RemoteRestoreAfter : RestoreAfter, arrived);
        }
        return true;
    }

    /// <summary>Leaves the text on the clipboard for the user to paste.</summary>
    public bool Keep(string text)
    {
        lock (_gate)
        {
            _pending = null; // a restore still waiting must not take it away
            return clipboard.SetText(text, passing: false);
        }
    }

    /// <summary>Before copy, cut or paste: the clipboard must be the user's own again.</summary>
    public Task SettledAsync()
    {
        lock (_gate) return _pending?.Restored ?? Task.CompletedTask;
    }

    /// <summary>So long at most it waits for a text that is not there yet. 3 s until 29 Dec 2026: Word takes longer for the first one after its start.</summary>
    public TimeSpan LateRestoreAfter { get; init; } = TimeSpan.FromSeconds(8);

    private async Task RestoreLaterAsync(Pending mine, TimeSpan after, Func<bool>? arrived)
    {
        await Task.Delay(after).ConfigureAwait(false);
        for (var late = System.Diagnostics.Stopwatch.StartNew(); arrived is not null && late.Elapsed < LateRestoreAfter - after && !arrived(); await Task.Delay(100).ConfigureAwait(false))
        {
            lock (_gate) if (_pending != mine) return;
        }
        lock (_gate)
        {
            if (_pending != mine) return; // a newer paste has taken the old contents over, or the text was kept
            _pending = null;
            clipboard.Restore(mine.Saved, mine.Ours);
        }
    }
}
