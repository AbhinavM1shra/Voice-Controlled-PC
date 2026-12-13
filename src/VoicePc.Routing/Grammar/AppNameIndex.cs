using VoicePc.Routing.Text;

namespace VoicePc.Routing.Grammar;

/// <summary>
/// The names an {app} slot accepts and the recogniser is biased towards: a stand-in for Layer 7's
/// app index (architecture doc: "read the Start-menu shortcuts and the packaged apps (display name,
/// AppID, aliases such as 'browser' for the default browser)"). Built from display names, with the
/// spoken forms people use: the full name, the name without its vendor ("Microsoft Edge" → "edge"),
/// and common aliases for Windows' own apps.
/// </summary>
public sealed class AppNameIndex
{
    private static readonly string[] Vendors = ["microsoft", "google", "mozilla", "adobe", "windows"];

    /// <summary>Spoken aliases for apps whose Start-menu names people rarely say in full.</summary>
    private static readonly (string Display, string[] Aliases)[] WellKnown =
    [
        ("Notepad", ["notepad"]),
        ("Calculator", ["calculator", "calc"]),
        ("Settings", ["settings", "windows settings"]),
        ("File Explorer", ["file explorer", "explorer", "files", "my files"]),
        ("Microsoft Edge", ["edge", "microsoft edge", "browser", "web browser"]),
        ("Google Chrome", ["chrome", "google chrome"]),
        ("Word", ["word", "microsoft word"]),
        ("Excel", ["excel", "microsoft excel"]),
        ("PowerPoint", ["powerpoint", "power point", "microsoft powerpoint"]),
        ("Outlook", ["outlook", "mail", "email"]),
        ("Microsoft Teams", ["teams", "microsoft teams"]),
        ("OneNote", ["onenote", "one note"]),
        ("Paint", ["paint", "microsoft paint"]),
        ("Terminal", ["terminal", "windows terminal"]),
        ("Command Prompt", ["command prompt", "cmd"]),
        ("PowerShell", ["powershell", "power shell"]),
        ("Task Manager", ["task manager"]),
        ("Microsoft Store", ["store", "microsoft store"]),
        ("Photos", ["photos"]),
        ("Camera", ["camera"]),
        ("Clock", ["clock", "alarms"]),
        ("Snipping Tool", ["snipping tool"]),
        ("Visual Studio Code", ["visual studio code", "vs code", "code"]),
        ("Control Panel", ["control panel"]),
    ];

    private readonly HashSet<string> spoken = new(StringComparer.Ordinal);
    private readonly List<string> display = [];

    public AppNameIndex(IEnumerable<string> displayNames, bool includeWellKnown = true)
    {
        if (includeWellKnown)
        {
            foreach (var (name, aliases) in WellKnown)
            {
                display.Add(name);
                foreach (string alias in aliases)
                {
                    spoken.Add(PhraseNormalizer.Normalize(alias).Text);
                }
            }
        }
        foreach (string raw in displayNames)
        {
            string name = Clean(raw);
            if (name.Length == 0)
            {
                continue;
            }
            display.Add(name);
            foreach (string alias in Aliases(name))
            {
                spoken.Add(alias);
            }
        }
    }

    /// <summary>Normalised spoken forms ("edge", "file explorer").</summary>
    public IReadOnlyCollection<string> Spoken => spoken;

    /// <summary>Display names, for recogniser hotwords (cased as the recogniser writes them).</summary>
    public IReadOnlyList<string> DisplayNames => display.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>True when a normalised {app} value names a known app.</summary>
    public bool Contains(string normalized) => spoken.Contains(normalized);

    /// <summary>Drops shortcut noise: uninstallers, help files, version suffixes such as "(64-bit)".</summary>
    internal static string Clean(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("uninstall") || lower.Contains("readme") || lower.Contains("release notes") || lower.Contains("documentation")
            || lower.Contains("website") || lower.Contains("license") || lower.EndsWith(" help", StringComparison.Ordinal) || lower.Contains("manual"))
        {
            return "";
        }
        int paren = name.IndexOf('(');
        if (paren > 0)
        {
            name = name[..paren];
        }
        return name.Trim();
    }

    private static IEnumerable<string> Aliases(string name)
    {
        var tokens = PhraseNormalizer.Normalize(name).Tokens.Select(t => t.Text).ToList();
        if (tokens.Count == 0)
        {
            yield break;
        }
        yield return string.Join(' ', tokens);
        if (tokens.Count > 1 && Vendors.Contains(tokens[0]))
        {
            yield return string.Join(' ', tokens.Skip(1));
        }
    }
}
