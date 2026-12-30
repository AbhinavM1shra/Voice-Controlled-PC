namespace Assistant.Contracts;

/// <summary>
/// press_keys' args.keys (2026-12-09, review issue 5; CONTRACT-CHANGES.md): the wire names of
/// the keys, shared by Part 2 (which hears them), Block 9 (risky keys), Block 10 (which presses
/// them) and the bar (which shows them). Lowercase: ctrl, alt, shift, win, a..z, 0..9, f1..f12,
/// enter, escape, tab, space, backspace, delete, insert, home, end, page_up, page_down, up,
/// down, left, right, plus, minus, period, comma, slash, equals, print_screen. Modifiers come first, in <see cref="Modifiers"/> order.
/// </summary>
public static class KeyWireNames
{
    public static IReadOnlyList<string> Modifiers { get; } = ["ctrl", "alt", "shift", "win"];

    public static IReadOnlySet<string> Named { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "enter", "escape", "tab", "space", "backspace", "delete", "insert", "home", "end",
        "page_up", "page_down", "up", "down", "left", "right",
        // 10 Dec 2026 (field run 14:12): system keys.
        "caps_lock", "volume_up", "volume_down", "volume_mute", "play_pause", "next_track", "previous_track",
        "brightness_up", "brightness_down",
        // 29 Dec 2026: "zoom in" is Ctrl and plus. The keys of the number pad, which mean the same in every keyboard layout.
        "plus", "minus",
        // The same day: YouTube plays faster with Shift and the full stop, and VS Code comments a line out with Ctrl and the slash.
        "period", "comma", "slash",
        // And the key of "=" and "+": Excel adds up with Alt and it, and Word writes superscript with Ctrl, Shift and it. The number pad's plus does neither.
        "equals",
        // With the Windows key: the whole screen, on the clipboard and in Pictures\Screenshots, with nothing to choose.
        "print_screen",
    };

    /// <summary>A wire name this contract knows.</summary>
    public static bool IsKnown(string key) =>
        Modifiers.Contains(key)
        || Named.Contains(key)
        || (key.Length == 1 && (key[0] is >= 'a' and <= 'z' or >= '0' and <= '9'))
        || (key.Length is 2 or 3 && key[0] == 'f' && int.TryParse(key[1..], out var f) && f is >= 1 and <= 12);

    /// <summary>"Ctrl+Shift+S", "Alt+F4", "Page Down": how the bar and Block 11 show keys.</summary>
    public static string Display(IEnumerable<string> keys) => string.Join('+', keys.Select(Display));

    public static string Display(string key) => key switch
    {
        "ctrl" => "Ctrl",
        "win" => "Windows",
        "page_up" => "Page Up",
        "page_down" => "Page Down",
        "caps_lock" => "Caps Lock",
        "volume_up" => "Volume Up",
        "volume_down" => "Volume Down",
        "volume_mute" => "Mute",
        "play_pause" => "Play/Pause",
        "next_track" => "Next Track",
        "previous_track" => "Previous Track",
        "brightness_up" => "Brightness Up",
        "brightness_down" => "Brightness Down",
        "backspace" => "Backspace",
        "period" => ".",
        "comma" => ",",
        "slash" => "/",
        "equals" => "=",
        "print_screen" => "Print Screen",
        _ when key.Length == 1 => key.ToUpperInvariant(),
        _ when key.Length is 2 or 3 && key[0] == 'f' && char.IsDigit(key[1]) => key.ToUpperInvariant(),
        _ => char.ToUpperInvariant(key[0]) + key[1..],
    };
}
