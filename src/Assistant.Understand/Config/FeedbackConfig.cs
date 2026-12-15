namespace Assistant.Understand.Config;

/// <summary>
/// Feedback experiment 1 (15 Dec 2026, dictation only): understand.yaml feedback:. Used only when
/// Assistant.Voice runs with --feedback.
/// </summary>
public sealed record FeedbackConfig
{
    /// <summary>A typed word below this confidence is red.</summary>
    public double RedBelow { get; init; } = 0.30;

    /// <summary>A typed word below this confidence (and not red) is yellow.</summary>
    public double YellowBelow { get; init; } = 0.60;

    /// <summary>How many of the latest dictations the panel shows and the tracker follows.</summary>
    public int RecentUtterances { get; init; } = 5;

    /// <summary>
    /// Select words in the app and press this to mark them wrong. Ctrl+Alt+W by default: no Shift
    /// (Right Shift is the talk key, and its hook swallows it: Ctrl+Alt+Shift+M pressed with Right
    /// Shift reaches Word as Ctrl+Alt+M, Insert Comment), pressed with the left hand while the right
    /// holds the mouse, bound to nothing in Word (checked 15 Dec 2026 with Word's FindKey).
    /// </summary>
    public Hotkey MarkHotkey { get; init; } = Hotkey.Parse(DefaultMarkHotkey);

    public const string DefaultMarkHotkey = "Ctrl+Alt+W";
}

/// <summary>Modifier keys of a hotkey.</summary>
[Flags]
public enum HotkeyModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>
/// A key combination written as "Ctrl+Alt+W": modifiers, then one key (a letter, a digit or F1-F24).
/// Only the names: turning it into a Windows hotkey is the Windows project's job.
/// </summary>
public sealed record Hotkey(HotkeyModifiers Modifiers, string Key)
{
    private static readonly (string Name, HotkeyModifiers Flag)[] ModifierNames =
    [
        ("ctrl", HotkeyModifiers.Ctrl), ("control", HotkeyModifiers.Ctrl),
        ("alt", HotkeyModifiers.Alt),
        ("shift", HotkeyModifiers.Shift),
        ("win", HotkeyModifiers.Win), ("windows", HotkeyModifiers.Win),
    ];

    public static Hotkey Parse(string text)
    {
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts.Any(p => p.Length == 0))
            throw new FormatException($"'{text}' is not a hotkey: write modifiers and a key, like Ctrl+Alt+W.");
        var modifiers = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var flag = ModifierNames.FirstOrDefault(m => string.Equals(m.Name, part, StringComparison.OrdinalIgnoreCase)).Flag;
            if (flag == HotkeyModifiers.None) throw new FormatException($"'{part}' in '{text}' is not Ctrl, Alt, Shift or Win.");
            if (modifiers.HasFlag(flag)) throw new FormatException($"'{part}' is given twice in '{text}'.");
            modifiers |= flag;
        }
        // Shift alone, with a letter, would take a capital letter away from typing.
        if ((modifiers & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) == 0)
            throw new FormatException($"'{text}' needs Ctrl, Alt or Win: it would take a key away from typing.");
        var key = parts[^1].ToUpperInvariant();
        var isKey = key.Length == 1 && char.IsAsciiLetterOrDigit(key[0])
            || key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key[1..], out var f) && f is >= 1 and <= 24;
        if (!isKey) throw new FormatException($"'{parts[^1]}' in '{text}' is not a letter, a digit or F1-F24.");
        return new Hotkey(modifiers, key);
    }

    /// <summary>Written back in the usual order: "Ctrl+Alt+W".</summary>
    public override string ToString()
    {
        var names = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) names.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) names.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) names.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) names.Add("Win");
        names.Add(Key);
        return string.Join('+', names);
    }
}
