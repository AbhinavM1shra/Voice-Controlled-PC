using System.Text;
using Assistant.Understand;

namespace Assistant.Bench;

/// <summary>
/// --set key=value (repeatable): a run with some understand.yaml keys changed, without touching the
/// file the app reads. The data folder is copied to a temp folder, the keys are written into the
/// copy's understand.yaml ("slm.plan_cache=true", "slm.sampling.temperature=0.7"), and the copy is
/// loaded, so the config's own parser checks every key and value as it does for the app.
/// </summary>
public static class Overrides
{
    public static UnderstandData Load(IReadOnlyList<string> sets, out string directory)
    {
        directory = UnderstandData.DefaultDirectory;
        if (sets.Count == 0) return UnderstandData.Load();
        var copy = Path.Combine(Path.GetTempPath(), "assistant-bench-data-" + Environment.ProcessId);
        if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
        CopyTree(directory, copy);
        var file = Path.Combine(copy, "understand.yaml");
        var lines = File.ReadAllLines(file).ToList();
        foreach (var set in sets)
        {
            var eq = set.IndexOf('=');
            if (eq <= 0) throw new ArgumentException($"--set {set}: expected key=value, such as slm.plan_cache=true");
            Set(lines, set[..eq].Trim().Split('.'), set[(eq + 1)..].Trim());
        }
        File.WriteAllLines(file, lines, new UTF8Encoding(false));
        directory = copy;
        return UnderstandData.Load(copy);
    }

    /// <summary>Writes path = value into YAML lines indented by two spaces a level; missing keys and sections are added.</summary>
    public static void Set(List<string> lines, string[] path, string value)
    {
        var start = 0;
        var end = lines.Count;
        for (var level = 0; level < path.Length; level++)
        {
            var indent = new string(' ', 2 * level);
            var prefix = indent + path[level] + ":";
            var at = -1;
            for (var i = start; i < end; i++)
            {
                if (lines[i].StartsWith(prefix, StringComparison.Ordinal)
                    && (lines[i].Length == prefix.Length || lines[i][prefix.Length] is ' ' or '#')) { at = i; break; }
            }
            var last = level == path.Length - 1;
            if (at < 0)
            {
                // Added at the end of the enclosing section.
                var insertAt = end;
                while (insertAt > start && lines[insertAt - 1].Trim().Length == 0) insertAt--;
                lines.Insert(insertAt, last ? $"{prefix} {value}" : prefix);
                if (last) return;
                at = insertAt;
                end++;
            }
            else if (last)
            {
                var comment = lines[at].IndexOf(" #", prefix.Length, StringComparison.Ordinal);
                lines[at] = $"{prefix} {value}" + (comment >= 0 ? lines[at][comment..] : "");
                return;
            }
            // The section runs to the next line indented as much or less (blank and comment lines aside).
            start = at + 1;
            var stop = start;
            while (stop < end && (lines[stop].Trim().Length == 0 || lines[stop].TrimStart().StartsWith('#') || Indent(lines[stop]) > 2 * level)) stop++;
            end = stop;
        }
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(from)) CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
