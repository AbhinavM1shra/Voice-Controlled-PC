using System.Security.Cryptography;

namespace Assistant.Voice.Tests;

/// <summary>Stage 7b, step 3: models from a folder of the user's, with the checks of a download. The folder is never changed.</summary>
public sealed class FolderSourceTests : IDisposable
{
    private readonly string _own = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;
    private readonly FeatureVersion _version;

    public FolderSourceTests() => _version = new FeatureVersion("full", Part.LongerRequests, "full", "full", new(),
        [File_("OpenVINO/Qwen3-4B-int8-ov/graph.pbtxt", 90_000), File_("OpenVINO/Qwen3-4B-int8-ov/model.bin", 6_000_000)]);

    public void Dispose() => Directory.Delete(_own, recursive: true);

    private string Stick => Path.Combine(_own, "stick");

    private string Models => Path.Combine(_own, "app", "models");

    private static byte[] Content(int bytes)
    {
        var content = new byte[bytes];
        new Random(bytes).NextBytes(content);
        return content;
    }

    private static FeatureFile File_(string name, int bytes) => new(name, bytes, Convert.ToHexStringLower(SHA256.HashData(Content(bytes))));

    /// <summary>Puts the files into a folder, as the test kit has them.</summary>
    private void Fill(string folder)
    {
        foreach (var file in _version.Files)
        {
            var path = Path.Combine(folder, file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Content((int)file.Bytes));
        }
    }

    private ModelStore New(long free = 1L << 40) => new(Models, Path.Combine(_own, "app"), null, _ => null, new DownloadHelp { Free = _ => free, IsMetered = () => true },
        languageModels: Path.Combine(_own, "none"), server: Path.Combine(_own, "none"), versions: [_version]);

    private static async Task Until(Func<bool> done)
    {
        for (var until = Environment.TickCount64 + 15_000; !done(); await Task.Delay(5)) Assert.True(Environment.TickCount64 < until);
    }

    private static string Look(string folder) => string.Join('\n', Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(f => $"{f} {new FileInfo(f).Length} {File.GetLastWriteTimeUtc(f):O} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}"));

    [Theory]
    [InlineData("", "models")] // the folder of the test kit
    [InlineData("models", "models")]
    [InlineData(@"models\OpenVINO\Qwen3-4B-int8-ov", "models")] // the model's own
    [InlineData("", "full")] // as they are at the place for downloads
    [InlineData("", "")]
    public async Task They_are_found_copied_and_checked(string picked, string where)
    {
        Fill(Path.Combine(Stick, where));
        var before = Look(Stick);
        await using var store = New();
        var arrived = 0;
        store.FilesChanged += () => Interlocked.Increment(ref arrived);
        Assert.False(store.CanDownload(_version)); // there is no address, and a limited internet doesn't matter
        Assert.Null(await store.GetFromFolderAsync(_version, Path.Combine(Stick, picked)));
        await Until(() => Volatile.Read(ref arrived) == 1);
        var now = store.Of(_version);
        Assert.Equal((true, true, null), (now.IsHere, now.IsOurs, now.Download)); // it can be removed again
        Assert.All(_version.Files, f => Assert.Equal(f.Sha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Models, f.Name))))));
        Assert.False(Directory.Exists(Path.Combine(Models, Downloader.Unfinished)));
        Assert.Equal(before, Look(Stick));
        Assert.Null(await store.RemoveAsync(_version));
        Assert.Equal(before, Look(Stick));
    }

    [Fact]
    public async Task What_is_missing_or_wrong_is_said_with_its_name()
    {
        await using var store = New();
        Directory.CreateDirectory(Stick);
        Assert.Equal("“graph.pbtxt” isn’t in that folder.", await store.GetFromFolderAsync(_version, Stick));
        Assert.NotNull(await store.GetFromFolderAsync(_version, Path.Combine(_own, "nowhere")));
        Fill(Stick);
        var model = Path.Combine(Stick, _version.Files[1].Name);
        File.Delete(model);
        Assert.Equal("“model.bin” is missing in that folder.", await store.GetFromFolderAsync(_version, Stick));
        File.WriteAllText(model, "short");
        Assert.Equal("“model.bin” is not the right file.", await store.GetFromFolderAsync(_version, Stick));
        Assert.False(Directory.Exists(Path.Combine(Models, Downloader.Unfinished)));

        // The right size and other content: that shows only when it was copied.
        File.WriteAllBytes(model, new byte[_version.Files[1].Bytes]);
        Assert.Null(await store.GetFromFolderAsync(_version, Stick));
        await Until(() => store.Of(_version).Download is { State: DownloadState.WrongFile });
        Assert.Equal("“model.bin” is not the right file", store.Of(_version).Download!.Says);
        Assert.False(store.Of(_version).IsHere);
        // With the right one it goes on.
        Fill(Stick);
        Assert.Null(await store.GetFromFolderAsync(_version, Stick));
        await Until(() => store.Of(_version).IsHere);
    }

    [Fact]
    public async Task It_goes_on_from_the_same_folder_after_a_new_start()
    {
        Fill(Stick);
        await using (var first = New(free: 0)) // it can't begin yet
        {
            Assert.Null(await first.GetFromFolderAsync(_version, Stick));
            await Until(() => first.Of(_version).Download is { State: DownloadState.NoSpace });
        }
        await using (var paused = New())
        {
            await paused.PauseAsync(_version);
            paused.GoOn();
            Assert.Equal(DownloadState.Paused, paused.Of(_version).Download!.State);
            Assert.True(paused.Get(_version)); // "Go on"
            await Until(() => paused.Of(_version).IsHere);
        }
    }

    /// <summary>The stick was pulled out.</summary>
    [Fact]
    public async Task When_the_folder_is_gone_it_says_so_and_another_one_will_do()
    {
        Fill(Stick);
        await using (var first = New(free: 0))
        {
            Assert.Null(await first.GetFromFolderAsync(_version, Stick));
            await Until(() => first.Of(_version).Download is { State: DownloadState.NoSpace });
        }
        var other = Path.Combine(_own, "other");
        Directory.Move(Stick, other);
        await using var store = New();
        store.GoOn();
        await Until(() => store.Of(_version).Download is { State: DownloadState.Failed });
        Assert.Equal("The folder can’t be read any more", store.Of(_version).Download!.Says);
        Assert.Null(await store.GetFromFolderAsync(_version, other));
        await Until(() => store.Of(_version).IsHere);
    }

    [Fact]
    public void A_name_that_leads_out_of_the_folder_is_refused()
    {
        var bad = _version with { Files = [_version.Files[0] with { Name = "../secret.txt" }] };
        Directory.CreateDirectory(Stick);
        File.WriteAllText(Path.Combine(_own, "secret.txt"), "x");
        Assert.Null(FolderSource.Find(Stick, bad).Folder);
    }
}
