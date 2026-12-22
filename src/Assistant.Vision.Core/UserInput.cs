using System.Globalization;

namespace Assistant.Vision;

/// <summary>
/// When the user last used the keyboard or the mouse, and why that counted (22 Dec 2026). Pure: UserInputWatch reads
/// Windows once a frame and hands over the time, the key codes that read as down and the cursor. A key or button
/// down, or the cursor moved by something other than the head pointer, is input; not while Block 10 acts (or just after).
/// A key down longer than gesture.stuck_key_ms is stuck, not the user's: it is left out until it is released (a media
/// key that read as down for good held back every gesture), and no other key, button or mouse move is.
/// The key codes are for the screen only (<see cref="Why"/>, the "seems stuck" line): in memory, never logged or recorded.
/// </summary>
/// <param name="stuckKeyMs">gesture.stuck_key_ms.</param>
public sealed class UserInput(int stuckKeyMs)
{
    /// <summary>How far back the times a key went down are counted.</summary>
    public const int CountMs = 10_000;

    private const int Codes = 256;
    private readonly bool[] _down = new bool[Codes];
    private readonly long[] _changedMs = new long[Codes]; // went down (while down), or was last seen down (after)
    private readonly Start[] _start = new Start[Codes];
    private readonly long?[] _countedMs = new long?[Codes]; // last counted as the user's; none once stuck
    private readonly bool[] _ignored = new bool[Codes];
    private readonly bool[] _said = new bool[Codes];
    private readonly Queue<(long AtMs, int Code)> _presses = new();
    private readonly bool[] _now = new bool[Codes];
    private (int X, int Y)? _seen;
    private long? _movedMs;
    private bool _polled;

    private enum Start : byte { Pressed, BeforeStart, WhileActing }

    /// <summary>Ms since the user's own input (a stuck key is none); null: none seen.</summary>
    public long? Since(long nowMs)
    {
        var last = _movedMs;
        foreach (var counted in _countedMs)
        {
            if (counted is { } at && !(last >= at)) last = at;
        }
        return last is { } ms ? nowMs - ms : null;
    }

    /// <param name="down">The virtual-key codes that read as down now (the lane's own held button left out).</param>
    /// <param name="cursor">Where the cursor is; null when Windows does not say.</param>
    /// <param name="mine">Where the head pointer last put the cursor.</param>
    /// <param name="acting">Block 10 is acting, or was just now: what happens is its doing, not the user's.</param>
    /// <returns>The keys found stuck now, each once a run, to be said on the console.</returns>
    public IReadOnlyList<int> Update(long nowMs, ReadOnlySpan<int> down, (int X, int Y)? cursor, (int X, int Y)? mine, bool acting)
    {
        var moved = cursor is { } p && _seen is { } s && (p.X != s.X || p.Y != s.Y)
            && (mine is not { } m || Math.Abs(p.X - m.X) > 2 || Math.Abs(p.Y - m.Y) > 2);
        _seen = cursor;

        Array.Clear(_now);
        foreach (var code in down)
        {
            if (code is > 0 and < Codes) _now[code] = true;
        }
        for (var code = 1; code < Codes; code++)
        {
            if (_now[code] && !_down[code])
            {
                _changedMs[code] = nowMs;
                _start[code] = !_polled ? Start.BeforeStart : acting ? Start.WhileActing : Start.Pressed;
                if (_polled && !acting) _presses.Enqueue((nowMs, code));
            }
            else if (!_now[code] && _down[code])
            {
                _changedMs[code] = nowMs;
                _ignored[code] = false;
            }
            _down[code] = _now[code];
        }
        _polled = true;
        while (_presses.TryPeek(out var old) && nowMs - old.AtMs > CountMs) _presses.Dequeue();

        if (acting) return [];
        if (moved) _movedMs = nowMs;
        List<int>? stuck = null;
        for (var code = 1; code < Codes; code++)
        {
            if (!_down[code] || _ignored[code]) continue;
            if (nowMs - _changedMs[code] < stuckKeyMs)
            {
                _countedMs[code] = nowMs;
                continue;
            }
            // Stuck: what it counted for so far is taken back, so gestures go on now, not a quiet time later.
            _ignored[code] = true;
            _countedMs[code] = null;
            if (_said[code] || SaidBySide(code)) continue;
            _said[code] = true;
            (stuck ??= []).Add(code);
        }
        return stuck ?? [];
    }

    /// <summary>
    /// What held gestures back in the last <paramref name="quietMs"/>, for the live window: "key 0xA1 (Right Shift)
    /// down for 2 s". The key down longest first, stuck ones left out; null: nothing.
    /// </summary>
    public string? Why(long nowMs, int quietMs)
    {
        var keys = new List<int>();
        for (var code = 1; code < Codes; code++)
        {
            if (_down[code] && !_ignored[code] && !SaidBySide(code)) keys.Add(code);
        }
        keys.Sort((a, b) => _changedMs[a].CompareTo(_changedMs[b]));

        var parts = new List<string>();
        foreach (var code in keys.Take(2)) parts.Add(Held(code, nowMs));
        if (keys.Count > 2) parts.Add($"{keys.Count - 2} more down");
        // No key down now: the one that was, last.
        if (keys.Count == 0 && _presses.Count > 0 && _presses.Last() is var (_, last) && nowMs - _changedMs[last] < quietMs)
            parts.Add($"{KeyCodes.Describe(last)} pressed {Seconds(nowMs - _changedMs[last], 1)} ago{Times(last)}");
        if (_movedMs is { } moved && nowMs - moved < quietMs) parts.Add($"mouse moved {Seconds(nowMs - moved, 1)} ago");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private string Held(int code, long nowMs) =>
        $"{KeyCodes.Describe(code)} down for {Seconds(nowMs - _changedMs[code], 0)}" + _start[code] switch
        {
            Start.BeforeStart => ", since the start",
            Start.WhileActing => ", since the app acted",
            _ => Times(code),
        };

    /// <summary>", 5 times in 10 s" for a key that goes down again and again; nothing for once.</summary>
    private string Times(int code) => _presses.Count(p => p.Code == code) is > 1 and var n ? $", {n} times in 10 s" : "";

    /// <summary>Windows reports Shift, Ctrl and Alt twice, with and without the side: the side says more.</summary>
    private bool SaidBySide(int code) => code switch
    {
        0x10 => _down[0xA0] || _down[0xA1],
        0x11 => _down[0xA2] || _down[0xA3],
        0x12 => _down[0xA4] || _down[0xA5],
        _ => false,
    };

    private static string Seconds(long ms, int decimals) =>
        (ms / 1000.0).ToString(decimals == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " s";
}

/// <summary>Windows virtual-key codes as words for the live window: "key 0xA1 (Right Shift)".</summary>
public static class KeyCodes
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x01] = "left mouse button", [0x02] = "right mouse button", [0x04] = "middle mouse button",
        [0x05] = "mouse button 4", [0x06] = "mouse button 5",
        [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x10] = "Shift", [0x11] = "Ctrl", [0x12] = "Alt",
        [0x13] = "Pause", [0x14] = "Caps Lock", [0x1B] = "Esc", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down",
        [0x23] = "End", [0x24] = "Home", [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down",
        [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete",
        [0x5B] = "Left Windows", [0x5C] = "Right Windows", [0x5D] = "Menu", [0x5F] = "Sleep",
        [0x90] = "Num Lock", [0x91] = "Scroll Lock",
        [0xA0] = "Left Shift", [0xA1] = "Right Shift", [0xA2] = "Left Ctrl", [0xA3] = "Right Ctrl", [0xA4] = "Left Alt", [0xA5] = "Right Alt",
        [0xAD] = "Mute", [0xAE] = "Volume Down", [0xAF] = "Volume Up",
        [0xB0] = "Next Track", [0xB1] = "Previous Track", [0xB2] = "Stop", [0xB3] = "Play/Pause",
    };

    /// <summary>The code, and the key's name when it has one that does not depend on the keyboard layout.</summary>
    public static string Describe(int code)
    {
        var name = code switch
        {
            >= '0' and <= '9' or >= 'A' and <= 'Z' => ((char)code).ToString(),
            >= 0x60 and <= 0x69 => $"Numpad {code - 0x60}",
            >= 0x70 and <= 0x87 => $"F{code - 0x6F}",
            _ => Names.GetValueOrDefault(code),
        };
        return $"key 0x{code:X2}{(name is null ? "" : $" ({name})")}";
    }
}
