namespace VoicePc.Activation.Input;

/// <summary>
/// A global shortcut such as Ctrl+Alt+V, seen by the keyboard hook (20 Dec 2026): pure logic, like
/// <see cref="PushToTalkKey"/>. Its last key is swallowed, so the app in front does not also act on it.
/// Right Alt does not count as Alt: with Ctrl it is AltGr, which types a character on many layouts.
/// </summary>
public sealed class KeyShortcut
{
    private const int LWin = 0x5B, RWin = 0x5C, RCtrl = 0xA3, LCtrl = 0xA2, LAlt = 0xA4;

    private readonly int key;
    private readonly bool ctrl, alt, shift, win;
    private readonly HashSet<int> down = [];
    private bool swallowing;

    private KeyShortcut(string name, int key, bool ctrl, bool alt, bool shift, bool win) =>
        (Name, this.key, this.ctrl, this.alt, this.shift, this.win) = (name, key, ctrl, alt, shift, win);

    /// <summary>"Ctrl+Alt+V".</summary>
    public string Name { get; }

    /// <summary>"ctrl+alt+v": one or more of ctrl, alt, shift, win, then a letter, a digit or a key name. Shift alone is not enough.</summary>
    public static KeyShortcut Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var modifiers = parts.SkipLast(1).Select(p => p.ToLowerInvariant()).ToHashSet();
        var last = parts.Length > 0 ? parts[^1] : "";
        int vk = last.Length == 1 && char.IsAsciiLetterOrDigit(last[0]) ? char.ToUpperInvariant(last[0]) : KeyNames.TryParse(last, out int named) ? named : 0;
        if (vk == 0 || KeyNames.IsModifier(vk) || !modifiers.All(m => m is "ctrl" or "alt" or "shift" or "win") || !modifiers.Overlaps(["ctrl", "alt", "win"]))
        {
            throw new ArgumentException($"'{text}' is not a shortcut: write it like ctrl+alt+v.", nameof(text));
        }
        var name = string.Join('+', new[] { "ctrl", "alt", "shift", "win" }.Where(modifiers.Contains).Select(m => char.ToUpperInvariant(m[0]) + m[1..]).Append(last.Length == 1 ? last.ToUpperInvariant() : last));
        return new KeyShortcut(name, vk, modifiers.Contains("ctrl"), modifiers.Contains("alt"), modifiers.Contains("shift"), modifiers.Contains("win"));
    }

    /// <summary>One key event. Swallow: keep it from the app. Fired: the shortcut was just pressed (once, not on auto-repeat).</summary>
    public (bool Swallow, bool Fired) OnKey(in KeyEvent e)
    {
        if (e.ExtraInfo == InputMarker.Value)
        {
            return default; // this app's own
        }
        if (e.VirtualKey != key)
        {
            if (KeyNames.IsModifier(e.VirtualKey))
            {
                if (e.IsUp) down.Remove(e.VirtualKey);
                else down.Add(e.VirtualKey);
            }
            return default;
        }
        if (e.IsUp)
        {
            bool was = swallowing;
            swallowing = false;
            return (was, false);
        }
        if (swallowing)
        {
            return (true, false); // auto-repeat
        }
        bool match = !down.Contains(KeyNames.RightAlt)
            && ctrl == (down.Contains(LCtrl) || down.Contains(RCtrl) || down.Contains(0x11))
            && alt == (down.Contains(LAlt) || down.Contains(0x12))
            && shift == down.Any(KeyNames.IsShift)
            && win == (down.Contains(LWin) || down.Contains(RWin));
        swallowing = match;
        return (match, match);
    }
}
