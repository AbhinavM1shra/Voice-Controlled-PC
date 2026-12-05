using Assistant.Understand.Config;

namespace Assistant.Understand;

/// <summary>The two data files Part 2 runs on.</summary>
public sealed record UnderstandData(UnderstandConfig Config, CommandCatalog Commands)
{
    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "data");

    public static UnderstandData Load(string? directory = null)
    {
        directory ??= DefaultDirectory;
        return new UnderstandData(
            ConfigLoader.Parse(File.ReadAllText(Path.Combine(directory, "understand.yaml"))),
            CommandCatalog.Parse(File.ReadAllText(Path.Combine(directory, "commands.yaml"))));
    }
}
