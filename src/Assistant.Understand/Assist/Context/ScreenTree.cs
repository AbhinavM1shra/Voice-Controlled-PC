using System.Text;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist.Context;

/// <summary>
/// Phase 3 (10 Dec 2026, slm.context_v2): the screen as the model sees it. The window's controls
/// grouped by landmark (title bar, menu, navigation, content, dialog), one line each with role,
/// name and state, ranked by how well they fit the words heard, the best <see cref="MaxControls"/>
/// kept, each group that loses some ending "+N more", and a hard character budget.
/// </summary>
public static class ScreenTree
{
    public const int MaxControls = 25;
    public const int BudgetChars = 1800;
    public const int MaxName = 40;

    /// <summary>Landmarks in the order shown; a dialog first, because it is what is in the way.</summary>
    public static readonly string[] Order = ["dialog", "title_bar", "menu", "navigation", "content"];

    private static readonly Dictionary<string, string> Headers = new(StringComparer.Ordinal)
    {
        ["dialog"] = "DIALOG",
        ["title_bar"] = "TITLE BAR",
        ["menu"] = "MENUS AND TOOLBARS",
        ["navigation"] = "NAVIGATION",
        ["content"] = "CONTENT",
    };

    /// <summary>Words that say which kind of control the person means: the verb's pattern.</summary>
    private static readonly (string[] Words, ControlPattern Pattern)[] VerbPatterns =
    [
        (["turn", "switch", "enable", "disable", "check", "uncheck", "tick", "untick", "toggle", "on", "off"], ControlPattern.Toggle),
        (["set", "change", "enter", "type", "make", "slide", "move", "to", "percent"], ControlPattern.Value),
        (["set", "slide", "move", "percent", "level"], ControlPattern.RangeValue),
        (["expand", "collapse", "open", "show", "drop", "dropdown", "unfold"], ControlPattern.ExpandCollapse),
        (["select", "choose", "pick", "go", "tab", "page"], ControlPattern.SelectionItem),
        (["click", "press", "hit", "tap", "push"], ControlPattern.Invoke),
    ];

    /// <summary>A few synonyms, both ways: "dim" finds "brightness", "wifi" finds "Wi-Fi".</summary>
    private static readonly string[][] Synonyms =
    [
        ["dim", "dimmer", "brightness", "bright", "brighter"],
        ["wifi", "wi", "wireless", "network"],
        ["bluetooth", "devices"],
        ["sound", "volume", "audio", "speakers"],
        ["dark", "theme", "mode", "colors", "colours"],
        ["text", "font", "size", "bigger", "larger"],
        ["save", "store"],
        ["delete", "remove", "trash", "bin"],
        ["search", "find", "look"],
        ["settings", "options", "preferences"],
        ["send", "submit"],
        ["back", "previous"],
        ["close", "exit", "quit"],
    ];

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "to", "of", "in", "on", "for", "and", "please", "can", "you", "my", "me", "it", "this", "that", "i", "want", "would", "could", "go", "turn", "set", "make",
    };

    /// <summary>The words that count, with their synonyms.</summary>
    public static HashSet<string> Words(string heard)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(heard.Replace('-', ' '))).Where(w => !Stop.Contains(w)).ToHashSet(StringComparer.Ordinal);
        foreach (var group in Synonyms)
        {
            if (group.Any(words.Contains)) words.UnionWith(group);
        }
        return words;
    }

    /// <summary>How well a control fits the words: name words in common, plus a little for the right pattern for the verb.</summary>
    public static double Relevance(ControlInfo control, HashSet<string> words, IReadOnlySet<string> said)
    {
        var name = TextNorm.Parts(TextNorm.Simplify(control.Name.Replace('-', ' ')));
        if (name.Count == 0) return 0;
        var hits = name.Count(n => words.Contains(n) || words.Any(w => w.Length > 3 && n.StartsWith(w, StringComparison.Ordinal)));
        var score = (double)hits / name.Count + (hits > 0 ? 0.5 : 0);
        foreach (var (verbs, pattern) in VerbPatterns)
        {
            if (verbs.Any(said.Contains) && control.Patterns.Contains(pattern)) score += 0.15;
        }
        return score;
    }

    /// <summary>"checkbox", "button", "slider": the role in the model's words.</summary>
    public static string Role(ControlInfo control) => control.ControlType switch
    {
        "CheckBox" => "checkbox",
        "RadioButton" => "radio",
        "Slider" => "slider",
        "ComboBox" => "combobox",
        "Edit" => "textbox",
        "Document" => "document",
        "Hyperlink" => "link",
        "MenuItem" => "menuitem",
        "TabItem" => "tab",
        "TreeItem" => "treeitem",
        "ListItem" => "listitem",
        "Text" => "text",
        "Spinner" => "spinner",
        "SplitButton" => "splitbutton",
        "Button" when control.Patterns.Contains(ControlPattern.Toggle) => "togglebutton",
        _ => control.ControlType.ToLowerInvariant(),
    };

    /// <summary>One line: <c>- checkbox "Night light" checked</c>.</summary>
    public static string Line(ControlInfo control) =>
        $"- {Role(control)} \"{SlmPlanner.Clip(control.Name, MaxName)}\"" + (control.State is { Length: > 0 } s ? " " + s : "");

    /// <summary>The CONTROLS part, grouped and ranked for <paramref name="heard"/>, within <paramref name="budget"/> characters.</summary>
    public static string Render(ScreenSnapshot screen, string heard, int max = MaxControls, int budget = BudgetChars)
    {
        var words = Words(heard);
        var said = TextNorm.Parts(TextNorm.Simplify(heard)).ToHashSet(StringComparer.Ordinal);
        var controls = screen.Controls
            .Where(c => c.Enabled && c.Name.Trim().Length > 0 && !c.Patterns.Contains(ControlPattern.Window))
            .Select((c, i) => (Control: c, Index: i, Score: Relevance(c, words, said)))
            .GroupBy(x => (Name: x.Control.Name.Trim().ToLowerInvariant(), Role: Role(x.Control), Landmark: x.Control.Landmark ?? "content"))
            .Select(g => g.First()) // duplicates: the first (nearest the focus)
            .ToList();
        // The best by relevance, ties to the nearest the focus (the snapshot's order).
        var kept = controls.OrderByDescending(x => x.Score).ThenBy(x => x.Index).Take(max).ToHashSet();
        var sb = new StringBuilder("CONTROLS (by part of the window; the ones that fit the words first):\n");
        foreach (var landmark in Order)
        {
            var all = controls.Where(x => (x.Control.Landmark ?? "content") == landmark).ToList();
            if (all.Count == 0) continue;
            var shown = all.Where(kept.Contains).OrderByDescending(x => x.Score).ThenBy(x => x.Index).ToList();
            var header = $"[{Headers[landmark]}]\n";
            if (sb.Length + header.Length > budget) break;
            sb.Append(header);
            var lines = 0;
            foreach (var x in shown)
            {
                var line = Line(x.Control) + "\n";
                if (sb.Length + line.Length + 16 > budget) break;
                sb.Append(line);
                lines++;
            }
            if (all.Count > lines) sb.Append($"  +{all.Count - lines} more\n");
        }
        return sb.ToString();
    }
}
