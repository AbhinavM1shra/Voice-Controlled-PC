using System.Reflection;
using System.Text.RegularExpressions;
using Assistant.Understand.Files;

namespace Assistant.Voice.Tests;

/// <summary>Stage 7b, step 1: an installed copy has folders of its own, and never uses those of a copy from the repository.</summary>
public class AppFoldersTests
{
    private const string Id = "TestId", Local = @"C:\Users\me\AppData\Local", Repository = @"D:\voice";

    private static IEnumerable<string> All(FolderPlan plan) => ((string?[])[plan.Own, plan.Models, plan.Logs, plan.Cache]).OfType<string>();

    [Fact]
    public void An_installed_copy_keeps_everything_next_to_the_folder_of_the_installer()
    {
        var plan = AppFolders.Of(Id, null, repository: null, Local);
        Assert.Equal(new FolderPlan(Local + @"\TestIdData\user", Local + @"\TestIdData\models", Local + @"\TestIdData\logs", Local + @"\TestIdData\cache", CacheIsShared: false), plan);
        // The installer replaces and removes the folder with the ID alone.
        Assert.All(All(plan), folder => Assert.False((folder + "\\").StartsWith(Local + @"\TestId\", StringComparison.OrdinalIgnoreCase)));
        Assert.All(All(plan), folder => Assert.DoesNotContain(UserFile.RepositoryFolderName, folder, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void With_a_folder_for_tests_everything_is_in_that_one() =>
        Assert.All(All(AppFolders.Of(Id, @"E:\try", repository: null, Local)), folder => Assert.StartsWith(@"E:\try", folder, StringComparison.Ordinal));

    [Fact]
    public void A_copy_from_the_repository_stays_where_it_was()
    {
        Assert.Equal(new FolderPlan(Local + @"\VoiceAccess", Repository + @"\models", null, Local + @"\VoiceAccess\cache", CacheIsShared: true), AppFolders.Of(Id, null, Repository, Local));
        // For tests: the repository's own models stay as they are.
        Assert.Equal(new FolderPlan(@"E:\try", @"E:\try\models", null, @"E:\try\cache", CacheIsShared: true), AppFolders.Of(Id, @"E:\try", Repository, Local));
        // The console, which never asks AppFolders.
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceAccess"), UserFile.DefaultFolder);
    }

    /// <summary>Whoever writes the name of that folder anywhere else gets past the choice above.</summary>
    [Fact]
    public void The_folder_of_the_repositorys_copy_is_named_in_one_place()
    {
        var sources = Path.Combine(AppFolders.Repository!, "src");
        var named = Directory.EnumerateFiles(sources, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"\\(obj|bin)\\"))
            .Where(f => File.ReadLines(f).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && line.Contains("VoiceAccess", StringComparison.OrdinalIgnoreCase)))
            .Select(f => Path.GetFileName(f));
        Assert.Equal(["UserFile.cs"], named);
        // And only these ask Windows for the folder that it is in.
        var asks = Directory.EnumerateFiles(sources, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"\\(obj|bin)\\") && File.ReadAllText(f).Contains("SpecialFolder.LocalApplicationData", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal);
        Assert.Equal(["AppFolders.cs", "UserFile.cs"], asks);
    }

    /// <summary>The installed copy, the one from the repository and the console want the same talk key, so they meet under names without the ID.</summary>
    [Fact]
    public void All_copies_wait_for_the_same_turn()
    {
        var name = typeof(EngineTurn).GetField("_name", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using EngineTurn app = new(EngineProgram.App), console = new(EngineProgram.Console);
        Assert.Equal(("Assistant.Voice", "Assistant.Voice"), (name.GetValue(app), name.GetValue(console)));
    }
}
