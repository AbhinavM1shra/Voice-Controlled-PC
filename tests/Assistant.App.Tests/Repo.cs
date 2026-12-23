namespace Assistant.App.Tests;

/// <summary>Where the repository is, for tests that read the design's files.</summary>
internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("Assistant.slnx was not found above the tests.");
    }
}
