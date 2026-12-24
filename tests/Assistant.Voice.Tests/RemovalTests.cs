using System.Diagnostics;
using System.Text.Json;

namespace Assistant.Voice.Tests;

/// <summary>
/// Stage 7b, step 5: what is deleted when the app is removed, and what never is. Everything here is in a made-up %LOCALAPPDATA% in the folder for
/// temporary files; the real one is not used.
/// </summary>
public sealed class RemovalTests : IDisposable
{
    private const string Id = "TestId";
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

    private readonly string _all = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;
    private readonly FeatureVersion _model = new("talking", Part.Talking, "t", "t", new(), [new("speech/encoder.bin", 3, "00"), new("vad.bin", 3, "00")]);

    public void Dispose()
    {
        // Links first, so that this doesn't go through one, either.
        foreach (var link in Directory.EnumerateDirectories(_all, "*", SearchOption.AllDirectories).Where(d => File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)).ToList()) Directory.Delete(link);
        Directory.Delete(_all, recursive: true);
    }

    private string Local => Path.Combine(_all, "Local");

    private string Data => Path.Combine(Local, Id + "Data");

    private Removal New() => new(Id, Local, [_model]);

    private static string Put(string file, string text = "abc")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    /// <summary>An installed copy that was used for a while, and others next to it.</summary>
    private void Fill()
    {
        foreach (var file in (string[])["settings.json", "vocabulary.json", "profile.json", @"copies\old.json"]) Put(Path.Combine(Data, "user", file));
        Put(Path.Combine(Data, "logs", "voice-log.jsonl"));
        Put(Path.Combine(Data, "logs", "vision", "1.jsonl"));
        Put(Path.Combine(Data, "cache", "version-before", "App-0.1.0-full.nupkg"));
        Got(Path.Combine(Data, "models"));
        Put(Path.Combine(Data, "models", Downloader.Unfinished, "talking", "half.part"));
        // The program itself, the copy from the repository, another app with a name that begins the same, and a file of nobody's.
        foreach (var other in Others) Put(other);
    }

    private string[] Others => [Path.Combine(Local, Id, "current", "Assistant.App.exe"), Path.Combine(Local, "VoiceAccess", "vocabulary.json"), Path.Combine(Local, "VoiceAccess", "models", "speech", "encoder.bin"),
        Path.Combine(Local, Id + "Data2", "user", "x.txt"), Path.Combine(Local, "Other", "y.txt"), Path.Combine(_all, "z.txt")];

    private void Got(string models)
    {
        foreach (var file in _model.Files) Put(Path.Combine(models, file.Name));
        Downloaded.Remember(models, _model, [.. _model.Files.Select(f => f.Name)]);
    }

    /// <summary>A link to a folder, as anybody can make one.</summary>
    private static void Link(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(from)!);
        using var made = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", from, to]) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        made.WaitForExit();
        Assert.True(File.GetAttributes(from).HasFlag(FileAttributes.ReparsePoint));
    }

    private void OthersAreThere() => Assert.All(Others, file => Assert.True(File.Exists(file), file));

    [Fact]
    public void Everything_of_the_app_goes_and_nothing_else()
    {
        Fill();
        Assert.Empty(New().Delete(Longest));
        Assert.False(Directory.Exists(Data));
        OthersAreThere();
        Assert.Empty(New().Delete(Longest)); // there is nothing any more
    }

    [Fact]
    public void Words_and_settings_can_stay()
    {
        Fill();
        New().KeepUser();
        Assert.Empty(New().Delete(Longest)); // another program does it: the installer starts one
        Assert.Equal(["user"], Directory.EnumerateFileSystemEntries(Data).Select(Path.GetFileName));
        Assert.Equal(4, Directory.EnumerateFiles(Path.Combine(Data, "user"), "*", SearchOption.AllDirectories).Count());
        OthersAreThere();
        // Later it is removed for good.
        Assert.Empty(New().Delete(Longest));
        Assert.False(Directory.Exists(Data));
    }

    [Fact]
    public void A_wish_from_a_removal_that_never_happened_does_not_count()
    {
        Fill();
        New().KeepUser();
        Assert.Empty(New().Delete(Longest, DateTime.UtcNow + TimeSpan.FromMinutes(11)));
        Assert.False(Directory.Exists(Data));
        Fill();
        New().KeepUser();
        New().ForgetToKeep();
        New().Delete(Longest);
        Assert.False(Directory.Exists(Data));
    }

    [Fact]
    public void Models_that_the_user_has_added_stay()
    {
        Fill();
        var models = Path.Combine(Data, "models");
        var mine = Put(Path.Combine(models, "speech", "mine.bin"));
        var another = Put(Path.Combine(models, "OpenVINO", "Qwen", "graph.pbtxt"));
        // One of the model's files was there before the app came: it isn't on the app's list.
        Downloaded.Remember(models, _model, ["speech/encoder.bin"]);
        Assert.Empty(New().Delete(Longest));
        Assert.Equal(new[] { mine, another, Path.Combine(models, "vad.bin") }.Order(), Directory.EnumerateFiles(Data, "*", SearchOption.AllDirectories).Order());
        OthersAreThere();
    }

    [Fact]
    public void In_a_folder_that_the_user_has_chosen_only_the_apps_own_files_go()
    {
        Fill();
        var chosen = Path.Combine(_all, "D", "My models");
        Got(chosen);
        var mine = Put(Path.Combine(chosen, "speech", "mine.bin"));
        var photo = Put(Path.Combine(chosen, "photo.jpg"));
        Put(Path.Combine(Data, "user", ModelStore.FileName), JsonSerializer.Serialize(new { version = 1, folder = chosen }));
        New().KeepUser(); // also then
        Assert.Empty(New().Delete(Longest));
        Assert.Equal([photo, mine], Directory.EnumerateFiles(chosen, "*", SearchOption.AllDirectories).Order());
        OthersAreThere();
    }

    /// <summary>Somebody has changed the app's own lists by hand.</summary>
    [Fact]
    public void A_list_that_was_changed_cannot_make_it_delete_something_else()
    {
        Fill();
        var models = Path.Combine(Data, "models");
        File.WriteAllText(Path.Combine(models, Downloaded.Folder, "talking.json"), """{ "version": 1, "id": "talking", "files": ["../../VoiceAccess/vocabulary.json", "C:/Windows/win.ini", "speech/encoder.bin"] }""");
        // And the place of the models is the folder of the repository's copy, which has no list of ours.
        Put(Path.Combine(Data, "user", ModelStore.FileName), JsonSerializer.Serialize(new { version = 1, folder = Path.Combine(Local, "VoiceAccess", "models") }));
        New().Delete(Longest);
        OthersAreThere();
        Assert.True(File.Exists(@"C:\Windows\win.ini"));
        Assert.False(File.Exists(Path.Combine(models, "speech", "encoder.bin")));
        foreach (var nonsense in (string[])["{ broken", "[]", """{ "folder": 5 }""", """{ "folder": "relative" }"""])
        {
            Put(Path.Combine(Data, "user", ModelStore.FileName), nonsense);
            New().Delete(Longest);
        }
        OthersAreThere();
    }

    [Fact]
    public void It_never_goes_through_a_link()
    {
        Fill();
        var outside = Put(Path.Combine(_all, "Outside", "important.txt"));
        var model = Put(Path.Combine(_all, "Outside", "encoder.bin"));
        Link(Path.Combine(Data, "logs", "link"), Path.GetDirectoryName(outside)!);
        Link(Path.Combine(Data, "user", "deep", "link"), Path.Combine(Local, "VoiceAccess"));
        Directory.Delete(Path.Combine(Data, "cache"), true);
        Link(Path.Combine(Data, "cache"), Path.GetDirectoryName(outside)!);
        // A folder of a model that is really somewhere else: the app's list names the file in it.
        Directory.Delete(Path.Combine(Data, "models", "speech"), true);
        Link(Path.Combine(Data, "models", "speech"), Path.GetDirectoryName(model)!);
        New().Delete(Longest);
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(model));
        OthersAreThere();
        Assert.False(Directory.Exists(Path.Combine(Data, "logs")));
        Assert.False(Directory.Exists(Path.Combine(Data, "user")));
        Assert.False(Directory.Exists(Path.Combine(Data, "cache"))); // the link itself is gone
    }

    [Fact]
    public void When_the_whole_folder_is_a_link_nothing_is_done()
    {
        var real = Path.Combine(_all, "Real");
        Put(Path.Combine(real, "user", "settings.json"));
        Link(Data, real);
        Assert.Empty(New().Delete(Longest));
        Assert.True(File.Exists(Path.Combine(real, "user", "settings.json")));
    }

    [Fact]
    public void What_is_in_use_is_left_and_named_and_the_rest_goes()
    {
        Fill();
        var used = Path.Combine(Data, "logs", "voice-log.jsonl");
        File.SetAttributes(Path.Combine(Data, "user", "profile.json"), FileAttributes.ReadOnly);
        using (new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Equal([used], New().Delete(Longest));
        Assert.Equal([used], Directory.EnumerateFiles(Data, "*", SearchOption.AllDirectories));
        Assert.Empty(New().Delete(Longest));
        Assert.False(Directory.Exists(Data));
    }

    /// <summary>A file of the user's that is in use for a moment goes all the same: they were told that their words are deleted.</summary>
    [Fact]
    public void Words_that_are_in_use_for_a_moment_are_deleted_a_little_later()
    {
        Fill();
        var held = new FileStream(Path.Combine(Data, "user", "profile.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var lets = new Timer(_ => held.Dispose(), null, 450, Timeout.Infinite);
        Assert.Empty(New().Delete(Longest));
        Assert.False(Directory.Exists(Path.Combine(Data, "user")));
    }

    /// <summary>The installer gives it half a minute, and then ends it.</summary>
    [Fact]
    public void It_stops_in_time()
    {
        Fill();
        Assert.NotEmpty(New().Delete(TimeSpan.FromTicks(-1)));
        OthersAreThere();
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(@"..\VoiceAccess")]
    [InlineData("Voice Access")]
    [InlineData("a")]
    [InlineData("x/y")]
    public void Another_name_than_an_id_is_refused(string id) => Assert.Throws<ArgumentException>(() => new Removal(id, Local));

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\")]
    [InlineData("relative")]
    public void So_is_a_place_that_is_no_folder_of_the_users(string local) => Assert.Throws<ArgumentException>(() => new Removal(Id, local));

    /// <summary>The fixed list, and nothing that takes a path from outside.</summary>
    [Fact]
    public void Only_this_class_deletes_whole_folders_of_the_app()
    {
        var folders = AppFolders.Of(Id, null, repository: null, Local);
        Assert.All((string[])[folders.Own, folders.Models, folders.Logs!, folders.Cache], folder => Assert.Equal(Data, Path.GetDirectoryName(folder)));
        Assert.DoesNotContain(typeof(Removal).GetMethods().Where(m => m.DeclaringType == typeof(Removal) && m.IsPublic).SelectMany(m => m.GetParameters()), p => p.Name is "path" or "folder" or "file" or "local");
    }
}
