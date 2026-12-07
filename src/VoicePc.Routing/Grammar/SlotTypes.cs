using System.Collections.Concurrent;
using VoicePc.Routing.Text;

namespace VoicePc.Routing.Grammar;

/// <summary>How a slot's value is checked when deciding whether a phrase matched exactly.</summary>
public enum SlotCheck
{
    /// <summary>A small closed set (numbers, directions, key names, settings): matching it is proof enough.</summary>
    Closed,

    /// <summary>
    /// Open words that must name something real: an installed app (Layer 7's app index), an element
    /// on screen (Layer 6) or words in the document (Layer 8). Exact only when that layer confirms it.
    /// </summary>
    Validated,

    /// <summary>Free text that is part of the command by design ("heading one {text}").</summary>
    Free,

    /// <summary>Free text a command acts on ("search for {query}"): too easy to dictate by accident, so never exact while dictating.</summary>
    FreeCommandOnly,
}

/// <summary>A slot type: how many tokens it takes and which values it accepts.</summary>
public sealed class SlotType(string name, int minTokens, int maxTokens, SlotCheck check, Func<NormalizedPhrase, int, int, bool>? accepts = null)
{
    public string Name { get; } = name;

    public int MinTokens { get; } = minTokens;

    public int MaxTokens { get; } = maxTokens;

    public SlotCheck Check { get; } = check;

    public bool Accepts(NormalizedPhrase phrase, int start, int length) => accepts?.Invoke(phrase, start, length) ?? true;
}

/// <summary>
/// The slot types of the architecture doc's registry (Layer 5a "Slots": {app}, {element}, {number},
/// {keys}, {text}, {direction}, {count}, {setting}) plus {words} (text already in the document, for
/// "select" and "correct") and {query} (free text a command acts on). Later layers register
/// vocabularies for the open slots with <see cref="SetVocabulary"/>.
/// </summary>
public sealed class SlotTypes
{
    private static readonly HashSet<string> Directions = new(StringComparer.Ordinal) { "up", "down", "left", "right", "top", "bottom" };

    /// <summary>Key names for "press {keys}" (Voice Access and Dragon accept the same kinds of names).</summary>
    private static readonly HashSet<string> KeyWords = new(StringComparer.Ordinal)
    {
        "control", "ctrl", "shift", "alt", "windows", "win", "super", "enter", "return", "tab", "escape", "esc", "space", "spacebar",
        "backspace", "delete", "del", "insert", "home", "end", "page", "pageup", "pagedown", "up", "down", "left", "right",
        "arrow", "caps", "lock", "capslock", "print", "screen", "printscreen", "menu", "application", "plus", "and",
        "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12", "f",
        "comma", "period", "dot", "slash", "backslash", "minus", "dash", "equals", "semicolon", "apostrophe", "quote",
        "bracket", "open", "close", "grave", "backtick", "hash",
    };

    /// <summary>ms-settings pages the first command set opens ("open Bluetooth settings").</summary>
    private static readonly HashSet<string> Settings = new(StringComparer.Ordinal)
    {
        "bluetooth", "wifi", "wi", "fi", "network", "display", "sound", "audio", "volume", "battery", "power", "mouse", "keyboard",
        "privacy", "accessibility", "apps", "update", "updates", "windows", "personalization", "personalisation", "themes",
        "notifications", "storage", "date", "time", "language", "region", "camera", "microphone", "printers", "devices",
    };

    private readonly ConcurrentDictionary<string, Func<string, bool>> vocabularies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SlotType> types;

    public SlotTypes()
    {
        types = new Dictionary<string, SlotType>(StringComparer.Ordinal)
        {
            ["number"] = new("number", 1, 1, SlotCheck.Closed, (p, s, _) => IsInteger(p.Tokens[s].Text)),
            ["count"] = new("count", 1, 1, SlotCheck.Closed, (p, s, _) => IsInteger(p.Tokens[s].Text, 1, 1000)),
            ["direction"] = new("direction", 1, 1, SlotCheck.Closed, (p, s, _) => Directions.Contains(p.Tokens[s].Text)),
            ["keys"] = new("keys", 1, 6, SlotCheck.Closed, (p, s, n) => AllIn(p, s, n, t => KeyWords.Contains(t) || t.Length == 1 || IsInteger(t, 0, 12))),
            ["setting"] = new("setting", 1, 3, SlotCheck.Closed, (p, s, n) => AllIn(p, s, n, Settings.Contains)),
            ["app"] = new("app", 1, 4, SlotCheck.Validated, NotACommandWord),
            ["element"] = new("element", 1, 6, SlotCheck.Validated, NotACommandWord),
            ["words"] = new("words", 1, 8, SlotCheck.Validated),
            ["text"] = new("text", 1, 40, SlotCheck.Free),
            ["query"] = new("query", 1, 20, SlotCheck.FreeCommandOnly),
        };
    }

    public SlotType Get(string name) =>
        types.TryGetValue(name, out var t) ? t : throw new KeyNotFoundException($"Unknown slot type {{{name}}}.");

    /// <summary>
    /// Registers what is real for a validated slot: the app index for {app} (Layer 7), the screen
    /// snapshot for {element} (Layer 6), the document for {words} (Layer 8). The function receives the
    /// normalised value. Safe to call from any thread; replace it whenever the screen changes.
    /// </summary>
    public void SetVocabulary(string slot, Func<string, bool>? contains)
    {
        if (contains is null)
        {
            vocabularies.TryRemove(slot, out _);
        }
        else
        {
            vocabularies[slot] = contains;
        }
    }

    /// <summary>True when the value of a validated slot is confirmed by its vocabulary.</summary>
    public bool IsConfirmed(string slot, string value) =>
        vocabularies.TryGetValue(slot, out var contains) && contains(value);

    private static bool IsInteger(string s, int min = 0, int max = int.MaxValue) =>
        s.Length is > 0 and <= 9 && s.All(char.IsAsciiDigit) && int.Parse(s, System.Globalization.CultureInfo.InvariantCulture) is var v && v >= min && v <= max;

    private static bool AllIn(NormalizedPhrase p, int start, int length, Func<string, bool> ok)
    {
        for (int i = start; i < start + length; i++)
        {
            if (!ok(p.Tokens[i].Text))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>An app or element name never starts with a filler such as "the" alone.</summary>
    private static bool NotACommandWord(NormalizedPhrase p, int start, int length) =>
        !(length == 1 && p.Tokens[start].Text is "the" or "a" or "an" or "that" or "it" or "this");
}
