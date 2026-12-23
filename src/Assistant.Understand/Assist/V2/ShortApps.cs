using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Assist.V2;

/// <summary>One app of data/short-apps.yaml: the steps it has of its own and the controls they make needless.</summary>
public sealed record ShortApp(string App, IReadOnlyList<string> Names, IReadOnlyList<string> Steps, IReadOnlyList<string> HoldBack, IReadOnlyList<ShortExample> Examples)
{
    private readonly IReadOnlyList<Regex> _held =
        [.. HoldBack.Select(h => new Regex($"^{Regex.Escape(h).Replace("\\*", ".*", StringComparison.Ordinal)}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))];

    public bool InFront(ScreenSnapshot screen) => screen.FocusedApp.Name.Equals(App, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the words name the app ("work it out on the calculator").</summary>
    public bool Named(string heard)
    {
        var said = $" {TextNorm.Simplify(heard)} ";
        return Names.Any(n => said.Contains($" {TextNorm.Simplify(n)} ", StringComparison.Ordinal));
    }

    /// <summary>Whether one of the app's steps does what this control does.</summary>
    public bool Covers(ControlInfo control) =>
        _held.Any(h => control.AutomationId is { Length: > 0 } id && h.IsMatch(id) || h.IsMatch(control.Name.Trim()));
}

/// <summary>data/short-apps.yaml (19 Dec 2026).</summary>
public static class ShortApps
{
    private sealed class Row
    {
        public string App { get; set; } = "";
        public List<string> Names { get; set; } = [];
        public List<string> Steps { get; set; } = [];
        public List<string> HoldBack { get; set; } = [];
        public List<ExampleRow> Examples { get; set; } = [];
    }

    private sealed class ExampleRow
    {
        public string Say { get; set; } = "";
        public string Steps { get; set; } = "";
    }

    public static IReadOnlyList<ShortApp> Parse(string yaml) =>
        [.. (new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build().Deserialize<List<Row>>(yaml) ?? [])
            .Where(r => r.App.Trim().Length > 0 && r.Steps.Count > 0)
            .Select(r => new ShortApp(r.App.Trim(), r.Names.Count > 0 ? r.Names : [r.App], r.Steps, r.HoldBack,
                [.. r.Examples.Select(e => new ShortExample(e.Say.Trim(), e.Steps.Trim(), Core: true))]))];

    /// <summary>The file next to understand.yaml; none when there is no file.</summary>
    public static IReadOnlyList<ShortApp> Load(string directory)
    {
        var path = Path.Combine(directory, "short-apps.yaml");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : [];
    }
}
