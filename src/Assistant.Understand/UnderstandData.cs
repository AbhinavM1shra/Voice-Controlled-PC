using Assistant.Understand.Config;

namespace Assistant.Understand;

/// <summary>The two data files Part 2 runs on.</summary>
public sealed record UnderstandData(UnderstandConfig Config, CommandCatalog Commands)
{
    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "data");

    public static UnderstandData Load(string? directory = null)
    {
        directory ??= DefaultDirectory;
        var config = ConfigLoader.Parse(File.ReadAllText(Path.Combine(directory, "understand.yaml")));
        var commands = CommandCatalog.Parse(File.ReadAllText(Path.Combine(directory, "commands.yaml")));
        foreach (var id in config.Slm.MenuExclude.Where(id => !commands.Commands.Any(c => c.Id == id)))
            throw new InvalidDataException($"slm.menu_exclude: '{id}' is not a command id in commands.yaml.");
        return new UnderstandData(config, commands);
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
