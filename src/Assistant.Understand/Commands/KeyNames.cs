namespace Assistant.Understand.Commands;

/// <summary>
/// The &lt;keys&gt; slot of "press &lt;keys&gt;" (2026-12-09, review issue 5): spoken key names to
/// press_keys' args.keys, the keys pressed together, modifiers first in a fixed order (ctrl, alt,
/// shift, win), then at most one other key. Every word must be part of a key name ("plus" and
/// "key" may join them: "control plus s", "the enter key"), so "press send" is no key and stays
/// "press &lt;control&gt;". The wire names are <see cref="Assistant.Contracts.KeyWireNames"/>.
/// 29 Dec 2026: "control plus" and "control minus" are the zoom keys; "press plus" is still a button of that name.
/// </summary>
public static class KeyNames
{
    private static IReadOnlyList<string> Modifiers => Assistant.Contracts.KeyWireNames.Modifiers;

    /// <summary>Spoken words (already lowercase, punctuation split off) to a wire name, longest first.</summary>
    private static readonly (string[] Words, string Key)[] Names = Build();

    private static readonly HashSet<string> Fillers = ["plus", "key", "the", "button"];

    /// <summary>The spoken names of the keys that are no modifier ("enter", "page down"), for the near-command match.</summary>
    public static IEnumerable<string> SpokenKeys => Names.Where(n => !Modifiers.Contains(n.Key)).Select(n => string.Join(' ', n.Words)).Distinct();

    /// <summary>The keys, modifiers first; null if a word is no key name, a key repeats, or there are two non-modifier keys.</summary>
    public static IReadOnlyList<string>? Parse(IReadOnlyList<string> words)
    {
        var modifiers = new HashSet<string>();
        string? main = null;
        for (var i = 0; i < words.Count;)
        {
            if (words[i] is "plus" or "minus" && i == words.Count - 1 && main is null && modifiers.Count > 0)
            {
                main = words[i++];
                continue;
            }
            if (Fillers.Contains(words[i]))
            {
                i++;
                continue;
            }
            var hit = Names.FirstOrDefault(n => n.Words.Length <= words.Count - i && n.Words.Select((w, k) => words[i + k] == w).All(x => x));
            if (hit.Key is null) return null;
            i += hit.Words.Length;
            if (Modifiers.Contains(hit.Key))
            {
                if (!modifiers.Add(hit.Key) || main is not null) return null; // "s control": modifiers come first
            }
            else
            {
                if (main is not null) return null; // one key at a time: "press down down" is not a chord
                main = hit.Key;
            }
        }
        if (modifiers.Count == 0 && main is null) return null;
        return [.. Modifiers.Where(modifiers.Contains), .. main is null ? [] : new[] { main }];
    }

    private static (string[] Words, string Key)[] Build()
    {
        var names = new List<(string Spoken, string Key)>
        {
            ("control", "ctrl"), ("ctrl", "ctrl"), ("alt", "alt"), ("alt key", "alt"), ("shift", "shift"),
            ("windows", "win"), ("win", "win"), ("windows key", "win"),
            ("enter", "enter"), ("return", "enter"), ("escape", "escape"), ("esc", "escape"),
            ("tab", "tab"), ("space", "space"), ("space bar", "space"), ("spacebar", "space"),
            ("backspace", "backspace"), ("back space", "backspace"), ("delete", "delete"), ("del", "delete"),
            ("insert", "insert"), ("home", "home"), ("end", "end"),
            ("page up", "page_up"), ("page down", "page_down"), ("pageup", "page_up"), ("pagedown", "page_down"),
        };
        foreach (var arrow in new[] { "up", "down", "left", "right" })
        {
            names.Add((arrow, arrow));
            names.Add(($"{arrow} arrow", arrow));
            names.Add(($"arrow {arrow}", arrow));
        }
        for (var c = 'a'; c <= 'z'; c++) names.Add((c.ToString(), c.ToString()));
        string[] nato =
        [
            "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet", "kilo", "lima", "mike",
            "november", "oscar", "papa", "quebec", "romeo", "sierra", "tango", "uniform", "victor", "whiskey", "xray", "yankee", "zulu",
        ];
        for (var i = 0; i < nato.Length; i++) names.Add((nato[i], ((char)('a' + i)).ToString()));
        names.Add(("x ray", "x"));
        string[] digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];
        for (var d = 0; d <= 9; d++)
        {
            names.Add((d.ToString(), d.ToString()));
            names.Add((digits[d], d.ToString()));
        }
        string[] teens = ["ten", "eleven", "twelve"];
        for (var f = 1; f <= 12; f++)
        {
            var spoken = f <= 9 ? digits[f] : teens[f - 10];
            names.Add(($"f{f}", $"f{f}"));
            names.Add(($"f {f}", $"f{f}"));
            names.Add(($"f {spoken}", $"f{f}"));
        }
        // System keys (10 Dec 2026, field run 14:12).
        names.AddRange([
            ("caps lock", "caps_lock"), ("capslock", "caps_lock"), ("caps", "caps_lock"),
            ("volume up", "volume_up"), ("volume down", "volume_down"), ("volume mute", "volume_mute"),
            ("play pause", "play_pause"), // not "play", "pause", "mute": "press mute" is a Mute button
            ("next track", "next_track"), ("previous track", "previous_track"),
            ("brightness up", "brightness_up"), ("brightness down", "brightness_down"),
            ("slash", "slash"), ("forward slash", "slash"), ("period", "period"), ("full stop", "period"), ("comma", "comma"),
            ("equals", "equals"), ("equal", "equals"), ("equals sign", "equals"), ("equal sign", "equals"), ("equal to", "equals"),
            ("print screen", "print_screen"), ("printscreen", "print_screen"),
        ]);
        return names
            .Select(n => (n.Spoken.Split(' '), n.Key))
            .OrderByDescending(n => n.Item1.Length)
            .ToArray();
    }
}
