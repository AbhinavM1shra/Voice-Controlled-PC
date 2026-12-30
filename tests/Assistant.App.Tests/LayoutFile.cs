using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;

namespace Assistant.App.Tests;

/// <summary>One line of a layout file: a text (in quotes) or a part of the screen, where it is, and the rest of the line.</summary>
internal sealed record LayoutItem(int Depth, string Name, bool IsText, Rect Bounds, string Rest)
{
    /// <summary>The parts of the rest that are separated by commas: for a text its style, its colour and so on.</summary>
    public string[] Notes => Rest.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The kind of control, such as "Button"; null when the line has none.</summary>
    public string? Control => Regex.Match(Rest, @"control: ([A-Za-z ]+?) \(") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The screen this opens, by its file name; null for no link and for links to a later stage.</summary>
    public string? Opens => Regex.Match(Rest, @"CLICK opens ([a-z][a-z0-9/-]+)$") is { Success: true } m ? m.Groups[1].Value
        // That stage has come (24 Dec 2026), and the design's older files still call it a later one.
        : Rest.EndsWith("CLICK opens \"1 Choose what to use\" (a later stage)", StringComparison.Ordinal) ? "face-and-hands/01-choose-what-to-use" : null;
}

/// <summary>
/// Reads design/ui-v8/&lt;name&gt;.layout.txt. The brief says how the files are written. The design is from before 30 Dec 2026, when the app was called
/// "Voice control", and it stays as it was drawn: here its name is read as the one of now.
/// </summary>
internal static partial class LayoutFile
{
    private const string NameInTheDesign = "Voice control";

    public static string Folder { get; } = Path.Combine(Repo.Root, "design", "ui-v8");

    /// <summary>All layout files, by name without the ending.</summary>
    public static IEnumerable<string> Names => Directory.EnumerateFiles(Folder, "*.layout.txt", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/').Replace(".layout.txt", ""));

    public static Size Size(string name)
    {
        var m = SizeLine().Match(Lines(name)[0]);
        return new Size(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    public static List<LayoutItem> Read(string name)
    {
        var items = new List<LayoutItem>();
        foreach (var line in Lines(name))
        {
            if (ItemLine().Match(line) is not { Success: true } m) continue;
            var text = m.Groups[2].Value.Replace(NameInTheDesign, AppInfo.SpokenName, StringComparison.Ordinal);
            var isText = text is ['"', .., '"'];
            items.Add(new LayoutItem(m.Groups[1].Length / 2, isText ? text[1..^1] : text, isText, new Rect(N(3), N(4), N(5), N(6)), m.Groups[7].Value.Trim()));

            double N(int group) => double.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
        }
        Assert.NotEmpty(items);
        return items;
    }

    private static string[] Lines(string name) => File.ReadAllLines(Path.Combine(Folder, name + ".layout.txt"));

    [GeneratedRegex(@"\((\d+) x (\d+)\)\s*$")]
    private static partial Regex SizeLine();

    [GeneratedRegex(@"^(\s*)(.+?) \[(-?[\d.]+),(-?[\d.]+) ([\d.]+)x([\d.]+)\](.*)$")]
    private static partial Regex ItemLine();
}
