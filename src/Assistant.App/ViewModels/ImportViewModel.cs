using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>Bring in a list: what would be added and what not, before anything is.</summary>
internal sealed class ImportViewModel(WordList list)
{
    /// <summary>More than this many don't help anybody to decide.</summary>
    private const int Shown = 12;

    public string Title => list.New.Count > 0 ? $"Add {Count(list.New.Count)}?" : "There is nothing new in this file";

    public IReadOnlyList<ImportRow> New { get; } = Rows(list.New, w => new ImportRow(w.Text, w.Sounds.Length > 0 ? $"Sounds like “{w.Sounds.Replace(", ", "”, “", StringComparison.Ordinal)}”" : ""));

    public bool HasNew => list.New.Count > 0;

    public IReadOnlyList<ImportRow> LeftOut { get; } = Rows(list.LeftOut, l => new ImportRow(l.Text, l.Why));

    public bool HasLeftOut => list.LeftOut.Count > 0;

    public string Add => $"Add {Count(list.New.Count)}";

    /// <summary>The user pressed Add.</summary>
    public bool IsWanted { get; set; }

    internal static string Count(int words) => words == 1 ? "1 word" : $"{words} words";

    private static List<ImportRow> Rows<T>(IReadOnlyList<T> all, Func<T, ImportRow> row) =>
        [.. all.Take(Shown).Select(row), .. all.Count > Shown ? (ImportRow[])[new ImportRow($"And {all.Count - Shown} more", "")] : []];
}

/// <summary>One thing in the file.</summary>
internal sealed record ImportRow(string Text, string Help);
