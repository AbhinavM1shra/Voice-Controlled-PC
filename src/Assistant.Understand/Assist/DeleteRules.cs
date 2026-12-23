using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// Nothing is deleted that was not asked for (22 Dec 2026, abstract bench: "clean up this folder" planned to delete
/// three files, and only Block 9's question stood in the way). A plan with a delete needs a word that asks for one,
/// and a file's delete also needs the file named or pointed to; without them none of the plan runs. Block 9 still asks
/// before every delete; <see cref="ReadBack"/> makes that question say what goes.
/// </summary>
public static class DeleteRules
{
    /// <summary>Words that ask for something to go. Tidying ("clean up", "sort out", "organise") does not.</summary>
    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal)
    {
        "delete", "deleting", "remove", "removing", "erase", "erasing", "trash", "wipe", "discard", "scrap", "ditch", "dump", "chuck", "toss", "bin", "rid",
        "clear", "clearing", "empty", "gone", "scratch",
    };

    /// <summary>In a document these ask for text to go too ("start over", "take that line out", "a blank page").</summary>
    private static readonly HashSet<string> TextVerbs = new(StringComparer.Ordinal)
        { "over", "blank", "fresh", "replace", "rewrite", "instead", "cut", "strike", "drop", "lose", "out", "undo", "backspace", "back" };

    /// <summary>Words that point at a file without its name; the question then says which one it is.</summary>
    private static readonly HashSet<string> Pointing = new(StringComparer.Ordinal)
    {
        "this", "that", "it", "these", "those", "them", "everything", "all", "both", "every", "selected", "highlighted",
        "first", "second", "third", "last", "top", "bottom", "newest", "latest", "oldest", "biggest", "largest", "smallest", "other", "rest",
    };

    private static readonly HashSet<string> NameFiller = new(StringComparer.Ordinal)
        { "the", "a", "an", "of", "my", "file", "folder", "files", "folders", "document", "txt", "doc", "docx", "pdf", "xlsx", "pptx", "jpg", "png", "zip", "copy" };

    private static string Combo(PlannedStep step) => step.Tool == SlmPlanner.PressKeys && SlmPlanner.Keys(step.Text("keys")) is { } k ? string.Join('+', k) : "";

    private static bool PressesDelete(PlannedStep step) => Combo(step) is "delete" or "shift+delete" or "ctrl+delete";

    private static bool SelectsAll(PlannedStep step) => step.Tool == SlmPlanner.SelectAll || Combo(step) == "ctrl+a";

    private static bool Picks(PlannedStep step) => step.Tool == SlmPlanner.UiSelect && step.Args[SlmPlanner.SelectOnlyArg] is not null;

    private static bool InExplorer(ScreenSnapshot? screen) => screen?.FocusedApp.Name.Equals("File Explorer", StringComparison.OrdinalIgnoreCase) == true;

    private static List<string> Said(string heard) => [.. TextNorm.Parts(TextNorm.Simplify(heard))];

    /// <summary>The words ask for a delete: "bin the test file", not "the bin", "clear up" or "don't delete it".</summary>
    public static bool Asks(string heard, bool text = false)
    {
        var said = Said(heard);
        for (var i = 0; i < said.Count; i++)
        {
            var next = i + 1 < said.Count ? said[i + 1] : "";
            var before = i > 0 ? said[i - 1] : "";
            var asks = Verbs.Contains(said[i]) && !(said[i] is "clear" or "clearing" && next == "up")
                    && !(said[i] is "bin" or "trash" && before is "recycle" or "the" or "my")
                || said[i] is "throw" or "throwing" or "chuck" && said.Skip(i + 1).Any(w => w is "away" or "out")
                || text && TextVerbs.Contains(said[i]);
            if (asks && !said.Skip(Math.Max(0, i - 3)).Take(Math.Min(3, i)).Any(w => w is "dont" or "don't" or "not" or "never" or "without" or "nothing")) return true;
        }
        return false;
    }

    /// <summary>
    /// The plan with its deletes written one way: everything selected and Backspace is Delete, which Block 9 asks about;
    /// Shift+Delete, which skips the Recycle Bin, is Delete unless the words ask for good.
    /// </summary>
    public static IReadOnlyList<PlannedStep> OneWay(IReadOnlyList<PlannedStep> steps, string heard)
    {
        if (!steps.Any(s => Combo(s) is "backspace" or "ctrl+backspace" or "shift+delete")) return steps;
        var forGood = Said(heard).Any(w => w is "permanently" or "forever" or "good" or "shift");
        var result = new List<PlannedStep>();
        foreach (var step in steps)
        {
            var becomes = Combo(step) switch
            {
                "backspace" or "ctrl+backspace" when result.Count > 0 && SelectsAll(result[^1]) => true,
                "shift+delete" => !forGood,
                _ => false,
            };
            if (!becomes)
            {
                result.Add(step);
                continue;
            }
            SlmRepairs.Hit("delete: written as Delete");
            var args = (JsonObject)step.Args.DeepClone();
            args["keys"] = "delete";
            result.Add(step with { Args = args });
        }
        return result;
    }

    /// <summary>What the plan would delete that nobody asked for, in a few words; null when there is nothing like that.</summary>
    public static string? Unasked(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot? screen)
    {
        var explorer = InExplorer(screen);
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp) explorer = steps[i].Text("app")?.Contains("explorer", StringComparison.OrdinalIgnoreCase) == true;
            if (!PressesDelete(steps[i]) && !(explorer && Combo(steps[i]) == "ctrl+d")) continue;
            var file = i > 0 && Picks(steps[i - 1]) ? steps[i - 1].Text("target") : null;
            if (!Asks(heard, text: file is null && !explorer)) return $"deletes {file ?? "something"}, which was not asked for";
            if (file is not null && !Names(heard, file)) return $"deletes {file}, which was not named";
        }
        return null;
    }

    private static bool Names(string heard, string file)
    {
        var said = Said(heard);
        if (said.Any(Pointing.Contains)) return true;
        var name = TextNorm.Parts(TextNorm.Simplify(file.Replace('.', ' ').Replace('_', ' ').Replace('-', ' '))).ToList();
        var own = name.Where(w => !NameFiller.Contains(w)).ToList();
        return (own.Count > 0 ? own : name).Any(w => said.Any(s => s == w || s.Length > 3 && w.Length > 3 && (s.StartsWith(w, StringComparison.Ordinal) || w.StartsWith(s, StringComparison.Ordinal))));
    }

    /// <summary>
    /// The plan from step <paramref name="from"/> on, as Block 9's question reads it, with each file delete said as one
    /// thing: "Delete 3 files: old, plan and logs". The question comes at the Delete key, when its file is already
    /// selected, so the file is taken from the step before.
    /// </summary>
    /// <param name="picked">The name on the screen of the file now selected, which may be fuller than the plan's.</param>
    /// <param name="screen">For "everything": how many files the folder in front lists.</param>
    public static string ReadBack(IReadOnlyList<PlannedStep> steps, int from = 0, string? picked = null, ScreenSnapshot? screen = null)
    {
        var parts = new List<string>();
        var files = new List<string>();
        void Flush()
        {
            if (files.Count == 1) parts.Add($"delete {files[0]}");
            else if (files.Count > 1)
                parts.Add($"delete {files.Count} files: " + (files.Count > 6 ? $"{string.Join(", ", files.Take(5))} and {files.Count - 5} more"
                    : $"{string.Join(", ", files.Take(files.Count - 1))} and {files[^1]}"));
            files.Clear();
        }
        for (var i = from; i < steps.Count; i++)
        {
            if (Picks(steps[i]) && i + 1 < steps.Count && PressesDelete(steps[i + 1])) continue;
            if (PressesDelete(steps[i]) && i > 0 && Picks(steps[i - 1]))
            {
                files.Add((i == from ? picked : null) ?? steps[i - 1].Text("target")!);
                continue;
            }
            Flush();
            if (InExplorer(screen) && PressesDelete(steps[i]) && i > 0 && SelectsAll(steps[i - 1]))
            {
                var listed = screen!.Controls.Count(c => c.ControlType == "ListItem");
                parts.Add("delete everything in this folder" + (listed > 0 ? $" ({listed} item{(listed == 1 ? "" : "s")} on the screen)" : ""));
                continue;
            }
            parts.Add(SlmPlanner.Describe(steps[i]));
        }
        Flush();
        var text = parts.Count switch { 0 => "", 1 => parts[0], _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", then " + parts[^1] };
        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
