using Assistant.Understand.Config;

namespace Assistant.Understand;

/// <summary>The data files Part 2 runs on.</summary>
public sealed record UnderstandData(UnderstandConfig Config, CommandCatalog Commands)
{
    /// <summary>data/settings-catalog.yaml: the Settings pages the planner's open tool knows; empty when the file is missing.</summary>
    public SettingsCatalog Settings { get; init; } = SettingsCatalog.Empty;

    /// <summary>data/plan-examples.yaml: solved requests retrieved as EXAMPLES.</summary>
    public IReadOnlyList<Assist.Context.PlanExample> Examples { get; init; } = [];

    /// <summary>data/short-examples.yaml: solved requests for the short planner (slm.planner: v2).</summary>
    public IReadOnlyList<Assist.V2.ShortExample> ShortExamples { get; init; } = [];

    /// <summary>data/short-apps.yaml: apps with steps of their own, for the short planner.</summary>
    public IReadOnlyList<Assist.V2.ShortApp> ShortApps { get; init; } = [];

    /// <summary>data/formatting.yaml (12 Dec 2026): how dictated numbers, money, units, names and lists are written; off when the file is missing.</summary>
    public Dictation.Formatting.FormattingRules Formatting { get; init; } = Dictation.Formatting.FormattingRules.Off;

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "data");

    public static UnderstandData Load(string? directory = null)
    {
        directory ??= DefaultDirectory;
        var config = ConfigLoader.Parse(File.ReadAllText(Path.Combine(directory, "understand.yaml")));
        var commands = CommandCatalog.Parse(File.ReadAllText(Path.Combine(directory, "commands.yaml")));
        foreach (var id in config.Slm.MenuExclude.Where(id => !commands.Commands.Any(c => c.Id == id)))
            throw new InvalidDataException($"slm.menu_exclude: '{id}' is not a command id in commands.yaml.");
        return new UnderstandData(config, commands) { Settings = SettingsCatalog.Load(directory), Examples = Assist.Context.Retrieval.LoadExamples(directory), ShortExamples = Assist.V2.ShortPlanner.LoadExamples(directory), ShortApps = Assist.V2.ShortApps.Load(directory), Formatting = Dictation.Formatting.FormattingRules.Load(directory) };
    }

    /// <summary>
    /// The same data with the installed apps Block 12's app index found (spoken forms, any case),
    /// which an &lt;app&gt; slot then also accepts ("open spotify"). known_apps stays as it is, so
    /// block 6b's other-app guard does not start treating shortcut names ("Run") as apps.
    /// </summary>
    public UnderstandData WithApps(IEnumerable<string> spokenNames)
    {
        var apps = new HashSet<string>(Config.InstalledApps, StringComparer.Ordinal);
        foreach (var name in spokenNames)
        {
            var simple = Text.TextNorm.Simplify(name);
            if (simple.Length > 0) apps.Add(simple);
        }
        return this with { Config = Config with { InstalledApps = apps } };
    }
}
