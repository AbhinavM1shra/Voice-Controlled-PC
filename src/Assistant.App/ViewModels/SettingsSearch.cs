using System.Windows;
using Assistant.App.Pages;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>A setting that the search found.</summary>
internal sealed record SearchResult(PageItem Page, SettingsRow Row)
{
    public string Title => Row.Title;

    public string Help => Row.Help;

    /// <summary>The page it is on: its title, or its name in the menu when it has none (Home).</summary>
    public string PageTitle => Page.View.Title is { Length: > 0 } title ? title : Page.Name;

    /// <summary>For screen readers: the page helps to tell "Microphone" and "Microphone" apart.</summary>
    public string Name => $"{Title}, {PageTitle}";

    public override string ToString() => Name;
}

/// <summary>
/// Finds settings by their title and small text. It reads the rows on the pages themselves, so a new row is found without
/// writing it down anywhere else.
/// </summary>
internal sealed class SettingsSearch(IReadOnlyList<PageItem> pages)
{
    /// <summary>More than this doesn't help: a longer search does.</summary>
    public const int Most = 6;

    private List<SearchResult>? _all;

    /// <summary>Every setting there is, in the order of the menu. The pages are made the first time.</summary>
    public IReadOnlyList<SearchResult> All => _all ??= [.. from page in pages from row in Rows(page.View) select new SearchResult(page, row)];

    /// <summary>The settings that have every word of <paramref name="text"/>. A title counts more than a small text, and the start of a word more than its middle.</summary>
    public IReadOnlyList<SearchResult> Find(string text)
    {
        var words = Words(text);
        if (words.Length == 0) return [];
        return [.. from result in All
                   let score = Score(words, Plain(result.Title), Plain(result.Help))
                   where score > 0
                   orderby score descending
                   select result];
    }

    /// <summary>Every word of <paramref name="text"/> is in the title or the small text. Nothing to look for fits everything.</summary>
    public static bool Fits(string text, string title, string help) => Words(text) is { Length: 0 } || Score(Words(text), Plain(title), Plain(help)) > 0;

    // What is dictated is a sentence: "type sounds" writes "Sounds." The full stop inside "4.9" stays.
    private static string[] Words(string text) => [.. Plain(text).Split(' ').Select(w => w.Trim('.', ',', '?', '!', ':', ';')).Where(w => w.Length > 0)];

    private static int Score(string[] words, string title, string help)
    {
        var score = 0;
        foreach (var word in words)
        {
            var found = StartsAWord(title, word) ? 1000 : title.Contains(word, StringComparison.Ordinal) ? 100 : StartsAWord(help, word) ? 10 : help.Contains(word, StringComparison.Ordinal) ? 1 : 0;
            if (found == 0) return 0;
            score += found;
        }
        return title.StartsWith(words[0], StringComparison.Ordinal) ? score + 1 : score;
    }

    private static bool StartsAWord(string text, string word) => (" " + text).Contains(" " + word, StringComparison.Ordinal);

    // Nobody types curly quotes, and "handsfree" or "hands free" must find "Hands-free".
    private static string Plain(string text) => text.ToLowerInvariant().Replace('’', '\'').Replace("“", "").Replace("”", "").Replace('-', ' ');

    private static IEnumerable<SettingsRow> Rows(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            // Hidden in the real app, or in a tab that is.
            if (child is UIElement { Visibility: Visibility.Collapsed }) continue;
            if (child is SettingsRow row) yield return row;
            foreach (var inside in Rows(child)) yield return inside;
        }
    }
}
