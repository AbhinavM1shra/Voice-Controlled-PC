using System.IO.Compression;
using Assistant.Understand.Commands;

namespace Assistant.Voice.Tests;

/// <summary>The page Privacy (24 Dec 2026): a copy of what the user has taught it, and forgetting all of it.</summary>
public sealed class MyDataTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mine-").FullName;
    private readonly string _elsewhere = Directory.CreateTempSubdirectory("copy-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_elsewhere, recursive: true);
    }

    private async Task<UserFiles> Taught(bool keep = true)
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "settings.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(_folder, "vision-profile.dat"), "measures");
        await File.WriteAllTextAsync(Path.Combine(_folder, "quietened.json"), "[]");
        await File.WriteAllTextAsync(Path.Combine(_folder, "vocabulary.json.bad"), "an old one");
        var files = new UserFiles(_folder);
        files.Words.Add("Raunak", ["rownak"]);
        files.Corrections.Record([new("Deepika", "dipika")]);
        files.Phrases.Save("make louder", "volume_up");
        files.Apps.Set(null, new AppShortName("Outlook", "mail"));
        if (keep) files.Activity.Keep(true, 30);
        files.Activity.Put(new ActivityEntry("1", DateTimeOffset.Now, "Typed 2 words", "hello there", Text: "Hello there."));
        await files.Saved;
        return files;
    }

    [Fact]
    public async Task A_copy_has_the_settings_and_the_lists_and_nothing_else()
    {
        var files = await Taught();
        var to = Path.Combine(_elsewhere, "copy.zip");
        await File.WriteAllTextAsync(to, "an older copy");
        Assert.Null(await files.SaveCopyAsync(to, Path.Combine(_folder, "settings.json")));
        using (var zip = await ZipFile.OpenReadAsync(to))
        {
            Assert.Equal(["activity.jsonl", "app-names.json", "correction-pairs.json", "personal_phrases.tsv", "settings.json", "vocabulary.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            using var words = new StreamReader(zip.GetEntry("vocabulary.json")!.Open());
            Assert.Contains("Raunak", await words.ReadToEndAsync(TestContextToken));
        }
        Assert.Equal(["copy.zip"], Directory.GetFiles(_elsewhere).Select(Path.GetFileName));
    }

    private static CancellationToken TestContextToken => CancellationToken.None;

    [Fact]
    public async Task A_list_that_is_not_kept_is_not_in_the_copy()
    {
        var files = await Taught(keep: false);
        var to = Path.Combine(_elsewhere, "copy.zip");
        Assert.Null(await files.SaveCopyAsync(to, null));
        using var zip = await ZipFile.OpenReadAsync(to);
        Assert.DoesNotContain(zip.Entries, e => e.Name is "activity.jsonl" or "settings.json");
    }

    [Fact]
    public async Task A_copy_that_can_not_be_written_says_why_and_leaves_what_was_there()
    {
        var files = await Taught();
        Assert.NotNull(await files.SaveCopyAsync(Path.Combine(_elsewhere, "no such folder", "copy.zip"), null));
        var to = Path.Combine(_elsewhere, "copy.zip");
        await File.WriteAllTextAsync(to, "an older copy");
        await using (new FileStream(to, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.NotNull(await files.SaveCopyAsync(to, null));
        Assert.Equal("an older copy", await File.ReadAllTextAsync(to));
        Assert.Equal(["copy.zip"], Directory.GetFiles(_elsewhere).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Forgetting_empties_the_lists_and_deletes_their_files_but_not_the_settings()
    {
        var files = await Taught();
        var changes = 0;
        files.Changed += () => changes++;
        var versions = (files.Words.Version, files.Phrases.Version, files.Apps.Version);
        Assert.Null(await files.ForgetEverythingAsync());
        Assert.Empty(files.Words.Terms);
        Assert.Empty(files.Corrections.All);
        Assert.Empty(files.Phrases.Load());
        Assert.Empty(files.Apps.All);
        Assert.Empty(files.Activity.All);
        Assert.True(changes >= 4); // the pages show it
        Assert.True(files.Words.Version > versions.Item1 && files.Phrases.Version > versions.Item2 && files.Apps.Version > versions.Item3); // and an engine that runs looks again
        // What other apps' sound was before is not about the user.
        Assert.Equal(["quietened.json", "settings.json"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());

        // And it learns again after it.
        files.Words.Add("Karthik", []);
        files.Activity.Put(new ActivityEntry("2", DateTimeOffset.Now, "Opened Word", "open word"));
        await files.Saved;
        var next = new UserFiles(_folder);
        next.Activity.Keep(true, 30);
        await next.Saved;
        Assert.Equal(("Karthik", "2"), (Assert.Single(next.Words.Terms).Term, Assert.Single(next.Activity.All).Id));
    }

    [Fact]
    public async Task What_can_not_be_deleted_is_said()
    {
        var files = await Taught();
        await using (new FileStream(Path.Combine(_folder, "vision-profile.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.StartsWith("vision-profile.dat could not be deleted.", await files.ForgetEverythingAsync(), StringComparison.Ordinal);
        Assert.Empty(files.Words.Terms); // the rest is gone all the same
    }

    [Fact]
    public async Task Without_a_folder_there_is_nothing_to_delete()
    {
        var files = new UserFiles(null);
        files.Words.Add("Raunak", []);
        Assert.Null(await files.ForgetEverythingAsync());
        Assert.Empty(files.Words.Terms);
    }
}
