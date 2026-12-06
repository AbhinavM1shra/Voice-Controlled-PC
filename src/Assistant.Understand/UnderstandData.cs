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
}
