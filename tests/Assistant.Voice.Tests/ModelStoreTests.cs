using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Assistant.Understand;

namespace Assistant.Voice.Tests;

/// <summary>Part C, steps 3 and 5: what the app does with models, and where. The models are made up and small, and come from our own small server.</summary>
public sealed class ModelStoreTests : IDisposable
{
    private readonly string _own = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;
    private readonly SmallServer _server = new();
    private readonly List<FeatureVersion> _all;

    public ModelStoreTests() => _all =
    [
        Version("talking", Part.Talking, "speech/encoder.bin", 40_000), Version("full", Part.LongerRequests, "OpenVINO/Qwen3-4B-int8-ov/graph.pbtxt", 90_000),
        Version("smaller", Part.LongerRequests, "OpenVINO/Qwen3-4B-int4-ov/graph.pbtxt", 50_000), Version("camera", Part.FaceAndHands, "vision/face_detector.tflite", 3_000_000),
    ];

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_own, recursive: true);
    }

    private FeatureVersion Version(string id, Part part, string file, int bytes)
    {
        var content = new byte[bytes];
        new Random(bytes).NextBytes(content);
        _server.Files[$"/{id}/{file}"] = content;
        return new FeatureVersion(id, part, id, id, new(), [new(file, bytes, Convert.ToHexStringLower(SHA256.HashData(content)))]);
    }

    private FeatureVersion Full => _all[1];

    private FeatureVersion Smaller => _all[2];

    private FeatureVersion Camera => _all[3];

    private string Models => Path.Combine(_own, AppFolders.ModelsName);

    private ModelStore New(bool hasPlace = true, IReadOnlyList<string>? others = null) => new(Models, _own, others, v => hasPlace ? new Uri(_server.Address, v.Id + "/") : null,
        new DownloadHelp { IsMetered = () => false, Free = _ => 1L << 40, LookAgain = TimeSpan.FromMilliseconds(20), TryAgain = TimeSpan.FromMilliseconds(20), LongestWait = TimeSpan.FromMilliseconds(100) },
        languageModels: Path.Combine(_own, "none"), server: Path.Combine(_own, "none"), versions: _all);

    private static async Task Until(Func<bool> done)
    {
        for (var until = Environment.TickCount64 + 15_000; !done(); await Task.Delay(5)) Assert.True(Environment.TickCount64 < until);
    }

    [Fact]
    public async Task Got_used_and_removed_again()
    {
        await using var store = New();
        var news = 0;
        store.FilesChanged += () => Interlocked.Increment(ref news);
        Assert.Equal(new VersionNow(false, false, null, null), store.Of(Camera));
        Assert.True(store.Get(Camera));
        await Until(() => store.Of(Camera).IsHere);
        await Until(() => news == 1); // the engine has to start again, once
        Assert.Equal(new VersionNow(true, true, 3_000_000, null), store.Of(Camera));
        Assert.Equal(Path.Combine(Models, "vision"), store.Disk.CameraFolder);
        var stopped = 0;
        Assert.Null(await store.RemoveAsync(Camera, () =>
        {
            Assert.True(store.Of(Camera).IsHere); // the engine lets go of the files first
            stopped++;
            return Task.CompletedTask;
        }));
        Assert.Equal((1, 2, false), (stopped, news, store.Of(Camera).IsHere));
        // And once more, with the same store.
        store.Get(Camera);
        await Until(() => store.Of(Camera) is { IsHere: true, IsOurs: true });
    }

    [Fact]
    public async Task What_somebody_has_added_by_hand_is_used_and_never_touched()
    {
        var developer = Path.Combine(_own, "repository", "models");
        Directory.CreateDirectory(Path.Combine(developer, "vision"));
        File.WriteAllText(Path.Combine(developer, "vision", "face_detector.tflite"), "by hand");
        await using var store = New(others: [developer]);
        Assert.Equal(new VersionNow(true, false, 7, null), store.Of(Camera));
        Assert.StartsWith("It was added by hand", await store.RemoveAsync(Camera, () => throw new InvalidOperationException()));
        Assert.Null(await store.MoveAsync(Path.Combine(_own, "elsewhere")));
        await store.FreeUpAsync();
        Assert.Equal("by hand", File.ReadAllText(Path.Combine(developer, "vision", "face_detector.tflite")));
        Assert.True(store.Of(Camera).IsHere);
    }

    [Fact]
    public async Task Moved_it_is_used_there_also_after_a_new_start()
    {
        var elsewhere = Path.Combine(_own, "other drive", "my models");
        await using (var store = New())
        {
            store.Get(Camera);
            store.Get(Smaller);
            await Until(() => store.Of(Camera).IsOurs && store.Of(Smaller).IsOurs);
            var stopped = 0;
            Assert.Null(await store.MoveAsync(elsewhere, () => Task.FromResult(stopped++)));
            Assert.Equal((1, elsewhere), (stopped, store.Folder));
        }
        Assert.Empty(Directory.EnumerateFiles(Models, "*", SearchOption.AllDirectories));
        await using (var next = New())
        {
            Assert.Equal(elsewhere, next.Folder);
            Assert.True(next.Of(Camera) is { IsHere: true, IsOurs: true } && next.Of(Smaller).IsOurs);
            Assert.Equal(Path.Combine(elsewhere, "OpenVINO", "Qwen3-4B-int4-ov"), next.Disk.LanguageModel);
            // And what comes later goes there, too.
            next.Get(Full);
            await Until(() => next.Of(Full).IsOurs);
            Assert.True(File.Exists(Path.Combine(elsewhere, "OpenVINO", "Qwen3-4B-int8-ov", "graph.pbtxt")));
            Assert.Null(await next.MoveAsync(Models)); // and back
        }
        await using var last = New();
        Assert.Equal((Models, true), (last.Folder, last.Of(Camera).IsOurs));
    }

    /// <summary>What was half there goes from the old folder, which may be the drive that was too full, and is got again in the new one.</summary>
    [Fact]
    public async Task A_running_download_goes_on_in_the_new_folder()
    {
        _server.BytesPerSecond = 2_000_000;
        var elsewhere = Path.Combine(_own, "other drive");
        await using var store = New();
        store.Get(Camera);
        await Until(() => store.Of(Camera).Download is { Done: > 0 });
        _server.BytesPerSecond = null;
        Assert.Null(await store.MoveAsync(elsewhere));
        await Until(() => store.Of(Camera).IsOurs);
        Assert.True(File.Exists(Path.Combine(elsewhere, "vision", "face_detector.tflite")));
        Assert.Empty(Directory.EnumerateFiles(Models, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task What_was_in_use_can_still_be_removed_later()
    {
        await using var store = New();
        store.Get(Camera);
        await Until(() => store.Of(Camera).IsOurs);
        var file = Path.Combine(Models, "vision", "face_detector.tflite");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.StartsWith("Some of it is in use", await store.RemoveAsync(Camera));
        Assert.Null(await store.RemoveAsync(Camera));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_place_that_cannot_be_written_to_changes_nothing()
    {
        await using var store = New();
        store.Get(Camera);
        await Until(() => store.Of(Camera).IsOurs);
        var file = Path.Combine(_own, "a file");
        File.WriteAllText(file, "");
        Assert.Equal("It can’t write in that folder.", await store.MoveAsync(file));
        Assert.Equal((Models, true), (store.Folder, store.Of(Camera).IsHere));
    }

    /// <summary>Read again on 24 Dec 2026: a file with the same name in the new folder was taken for ours, and ours was deleted.</summary>
    [Fact]
    public async Task Another_file_with_the_same_name_in_the_new_folder_keeps_the_models_where_they_are()
    {
        await using var store = New();
        store.Get(Camera);
        await Until(() => store.Of(Camera).IsOurs);
        var name = Camera.Files[0].Name;
        var (elsewhere, good) = (Path.Combine(_own, "elsewhere"), File.ReadAllBytes(Path.Combine(Models, name)));
        var other = Path.Combine(elsewhere, name);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "something else");
        Assert.Equal($"There is another “{Path.GetFileName(name)}” in that folder already.", await store.MoveAsync(elsewhere));
        Assert.Equal((Models, true), (store.Folder, store.Of(Camera).IsOurs));
        Assert.Equal(["something else"], Directory.EnumerateFiles(elsewhere, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        // The very same file may be there: it stays the one of whoever has put it there.
        File.WriteAllBytes(other, good);
        Assert.Null(await store.MoveAsync(elsewhere));
        Assert.True(store.Of(Camera).IsHere);
    }

    [Fact]
    public async Task What_ran_when_the_program_ended_goes_on_and_what_was_paused_does_not()
    {
        _server.BytesPerSecond = 2_000_000;
        await using (var store = New())
        {
            store.Get(Camera);
            await Until(() => store.Of(Camera).Download is { State: DownloadState.Running, Done: > 0 });
        }
        await using (var next = New())
        {
            Assert.Equal(DownloadState.Paused, next.Of(Camera).Download!.State);
            Assert.True(next.Of(Camera).Download!.Done > 0);
            next.GoOn();
            await Until(() => next.Of(Camera).Download is { State: DownloadState.Running });
            await next.PauseAsync(Camera);
        }
        await using var last = New();
        last.GoOn();
        await Task.Delay(100);
        Assert.Equal(DownloadState.Paused, last.Of(Camera).Download!.State);
        Assert.InRange(last.CanFreeUp(), 1, 2_999_999);
        await last.FreeUpAsync();
        Assert.Equal((0, null), (last.CanFreeUp(), last.Of(Camera).Download));
        _server.BytesPerSecond = null;
        last.Get(Camera);
        await Until(() => last.Of(Camera).IsOurs);
    }

    [Fact]
    public async Task With_both_versions_only_the_better_one_is_used_and_the_other_can_go()
    {
        await using var store = New();
        store.Get(Smaller);
        await Until(() => store.Of(Smaller).IsOurs);
        Assert.Equal(0, store.CanFreeUp());
        store.Get(Full);
        await Until(() => store.Of(Full).IsHere);
        Assert.False(store.Of(Smaller).IsHere); // not the one that runs
        Assert.Equal(Smaller.Bytes, store.CanFreeUp());
        await store.FreeUpAsync();
        Assert.Equal((true, false), (store.Of(Full).IsHere, Downloaded.Has(Models, Smaller)));
    }

    [Fact]
    public async Task Without_a_place_to_get_it_from_nothing_begins()
    {
        await using var store = New(hasPlace: false);
        Assert.Equal((false, false), (store.CanDownload(Camera), store.Get(Camera)));
        Assert.False(Directory.Exists(Models));
    }

    // ---- Where an installed copy keeps things ---------------------------------------------------------

    [Fact]
    public void An_installed_copy_has_folders_of_its_own()
    {
        // This test program is inside the repository.
        Assert.NotNull(AppFolders.Repository);
        Assert.Equal(AppFolders.Repository, AppFolders.FindRepository(AppContext.BaseDirectory));
        Assert.Null(AppFolders.FindRepository(_own));
        // Also a published copy that happens to be inside the repository.
        var published = Directory.CreateDirectory(Path.Combine(_own, "repository", "logs", "published")).FullName;
        File.WriteAllText(Path.Combine(_own, "repository", "Assistant.slnx"), "");
        Assert.Equal(Path.Combine(_own, "repository"), AppFolders.FindRepository(published));
        File.WriteAllText(Path.Combine(published, AppFolders.InstalledMark), "");
        Assert.Null(AppFolders.FindRepository(published));
    }

    /// <summary>The installer brings the camera's models: they are used from there, and never removed or written next to.</summary>
    [Fact]
    public async Task Models_that_came_with_the_program_are_used_and_stay()
    {
        var program = Path.Combine(_own, "program", "models");
        await using var store = new ModelStore(Models, _own, [program], languageModels: Path.Combine(_own, "none"), server: Path.Combine(_own, "none"), partOfProgram: program);
        Assert.False(store.Of(FeatureList.FaceAndHands).IsHere);
        Directory.CreateDirectory(Path.Combine(program, "vision"));
        File.WriteAllText(Path.Combine(program, "vision", "face_detector.tflite"), "x");
        var now = store.Of(FeatureList.FaceAndHands);
        Assert.Equal((true, false, true), (now.IsHere, now.IsOurs, now.IsPartOfProgram));
        Assert.Equal(Path.Combine(program, "vision"), ModelPlaces.Of(store.Disk, Path.Combine(_own, "cache"), isShared: false).Camera);
        Assert.NotNull(await store.RemoveAsync(FeatureList.FaceAndHands));
        Assert.True(File.Exists(Path.Combine(program, "vision", "face_detector.tflite")));
        // The user's own come first.
        Directory.CreateDirectory(Path.Combine(Models, "vision"));
        File.WriteAllText(Path.Combine(Models, "vision", "face_detector.tflite"), "y");
        Assert.False(store.Of(FeatureList.FaceAndHands).IsPartOfProgram);
    }

    [Fact]
    public async Task The_engine_gets_the_folder_of_each_kind_of_model()
    {
        await using var store = New();
        Assert.Equal(new ModelPlaces(Models, null, Path.Combine(_own, "cache", "vision"), null), ModelPlaces.Of(store.Disk, Path.Combine(_own, "cache"), isShared: true));
        store.Get(Camera);
        store.Get(Smaller);
        await Until(() => store.Of(Camera).IsOurs && store.Of(Smaller).IsOurs);
        Assert.Equal(new ModelPlaces(Models, Path.Combine(Models, "vision"), Path.Combine(_own, "cache", "vision"), Models), ModelPlaces.Of(store.Disk, Path.Combine(_own, "cache"), isShared: true));
        // As in the repository, where the console has made one.
        Directory.CreateDirectory(Path.Combine(Models, "vision", "cache"));
        Assert.Equal(Path.Combine(Models, "vision", "cache"), ModelPlaces.Of(store.Disk, Path.Combine(_own, "cache"), isShared: true).CameraCache);
        // An installed copy writes nothing next to the models: they can be in its program folder, or on a stick.
        var alone = ModelPlaces.Of(store.Disk, Path.Combine(_own, "cache"), isShared: false);
        Assert.Equal((Path.Combine(_own, "cache", "vision"), Path.Combine(_own, "cache", "requests")), (alone.CameraCache, alone.LanguageCache));
    }

    // ---- The model server's port ------------------------------------------------------------------------

    private static readonly UnderstandData Data = UnderstandData.Load();

    private static int PortOf(UnderstandData data) => new Uri(data.Config.Slm.OpenVinoEndpoint).Port;

    [Fact]
    public async Task Another_program_on_the_port_makes_it_take_the_next_free_one()
    {
        var lines = new List<string>();
        Assert.Equal(8000, PortOf(Data));
        Assert.Same(Data, await ModelPort.FreeAsync(Data, lines.Add, _ => false, _ => throw new InvalidOperationException()));
        Assert.Same(Data, await ModelPort.FreeAsync(Data, lines.Add, _ => true, _ => Task.FromResult(true))); // a model server is what it wants
        Assert.Empty(lines);
        var other = await ModelPort.FreeAsync(Data, lines.Add, port => port is 8000 or 8001, _ => Task.FromResult(false));
        Assert.Equal((8002, "/v1"), (PortOf(other), new Uri(other.Config.Slm.OpenVinoEndpoint).AbsolutePath));
        Assert.Contains("8002", Assert.Single(lines));
        Assert.Same(Data, await ModelPort.FreeAsync(Data, lines.Add, _ => true, _ => Task.FromResult(false))); // none is free: then as always
    }

    /// <summary>With real ports: this server answers, but it is no model server.</summary>
    [Fact]
    public async Task A_real_port_that_is_taken_is_noticed()
    {
        var busy = Data with { Config = Data.Config with { Slm = Data.Config.Slm with { OpenVinoEndpoint = new Uri(_server.Address, "v1").ToString() } } };
        var free = await ModelPort.FreeAsync(busy, _ => { });
        Assert.NotEqual(PortOf(busy), PortOf(free));
        using var listener = new TcpListener(IPAddress.Loopback, PortOf(free)); // it is really free
        listener.Start();
        _server.Files["/v1/models"] = System.Text.Encoding.UTF8.GetBytes("{\"object\":\"list\",\"data\":[]}");
        Assert.Same(busy, await ModelPort.FreeAsync(busy, _ => { }));
    }
}
