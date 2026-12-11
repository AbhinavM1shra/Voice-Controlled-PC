using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Config;

/// <summary>A Settings page: what Block 11 calls it, its ms-settings: URI, and what people say for it (simplified).</summary>
public sealed record SettingsPage(string Name, string Uri, IReadOnlyList<string> Said);

/// <summary>
/// data/settings-catalog.yaml (Phase 2, 10 Dec 2026): the Settings pages the planner's open tool
/// knows. <see cref="Find"/> drops "settings", "page", "open", "the" and the like, then looks for
/// a name said exactly, then for a page whose name is all in the words.
/// </summary>
public sealed class SettingsCatalog(IReadOnlyList<SettingsPage> pages)
{
    public static readonly SettingsCatalog Empty = new([]);

    public IReadOnlyList<SettingsPage> Pages { get; } = pages;

    private static readonly HashSet<string> Noise = new(StringComparer.Ordinal)
    {
        "settings", "setting", "page", "the", "open", "show", "me", "my", "go", "to", "windows", "please", "a", "options", "panel", "menu",
    };

    private sealed class Row
    {
        public string Name { get; set; } = "";
        public string Uri { get; set; } = "";
        public List<string> Say { get; set; } = [];
    }

    public static SettingsCatalog Parse(string yaml)
    {
        var rows = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build()
            .Deserialize<List<Row>>(yaml) ?? [];
        var pages = new List<SettingsPage>();
        foreach (var r in rows)
        {
            if (!r.Uri.StartsWith("ms-settings:", StringComparison.Ordinal) || r.Uri.Any(char.IsWhiteSpace))
                throw new InvalidDataException($"settings-catalog.yaml: '{r.Name}' has uri '{r.Uri}', not an ms-settings: URI.");
            var said = r.Say.Append(r.Name).Select(Key).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            pages.Add(new SettingsPage(r.Name, r.Uri, said));
        }
        return new SettingsCatalog(pages);
    }

    /// <summary>data/settings-catalog.yaml next to understand.yaml; empty when there is none.</summary>
    public static SettingsCatalog Load(string directory)
    {
        var path = Path.Combine(directory, "settings-catalog.yaml");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;
    }

    /// <summary>The page these words name ("bluetooth settings", "open the display page"), or null.</summary>
    public SettingsPage? Find(string? said)
    {
        if (said is null) return null;
        var key = Key(said);
        if (key.Length == 0) return TextNorm.Simplify(said).Contains("settings", StringComparison.Ordinal) ? Pages.FirstOrDefault(p => p.Uri == "ms-settings:") : null;
        if (Pages.FirstOrDefault(p => p.Said.Contains(key, StringComparer.Ordinal)) is { } exact) return exact;
        // Every word of a name in what was said, the longest name first ("sound devices" before "sound").
        var words = key.Split(' ').ToHashSet(StringComparer.Ordinal);
        return Pages
            .SelectMany(p => p.Said.Select(s => (Page: p, Words: s.Split(' '))))
            .Where(x => x.Words.All(words.Contains))
            .OrderByDescending(x => x.Words.Length)
            .Select(x => x.Page)
            .FirstOrDefault();
    }

    /// <summary>Simplified, without the noise words: "Open the Bluetooth settings" -> "bluetooth".</summary>
    public static string Key(string text) =>
        string.Join(' ', TextNorm.Parts(TextNorm.Simplify(text.Replace('&', ' ').Replace('-', ' '))).Where(w => !Noise.Contains(w)));
}
