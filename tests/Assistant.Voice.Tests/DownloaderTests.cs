using System.Security.Cryptography;

namespace Assistant.Voice.Tests;

/// <summary>Part C, step 2: the downloader, against a small web server of our own on this PC. No real model is downloaded.</summary>
public sealed class DownloaderTests : IDisposable
{
    private readonly string _models = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;
    private readonly SmallServer _server = new();

    // Made up, and always the same: two files, one of them in a folder.
    private static readonly byte[] Large = Bytes(3_000_000, 1), Small = Bytes(5_000, 2);

    private static readonly FeatureVersion Version = new("made-up", Part.LongerRequests, "Longer requests", "Made up", new(),
        [new("made-up/large.bin", Large.Length, Sha(Large)), new("made-up/more/small.json", Small.Length, Sha(Small))]);

    private long _free = 1L << 40;
    private bool _metered;

    public DownloaderTests()
    {
        _server.Files["/made-up/made-up/large.bin"] = Large;
        _server.Files["/made-up/made-up/more/small.json"] = Small;
    }

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_models, recursive: true);
    }

    private static byte[] Bytes(int count, int seed)
    {
        var bytes = new byte[count];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private Downloader New(FeatureVersion? version = null, TimeSpan? silence = null) => new(version ?? Version, _models, new Uri(_server.Address, "made-up/"), new DownloadHelp
    {
        IsMetered = () => _metered, Free = _ => _free, LookAgain = TimeSpan.FromMilliseconds(20), TryAgain = TimeSpan.FromMilliseconds(20), LongestWait = TimeSpan.FromMilliseconds(100), LongestSilence = silence ?? TimeSpan.FromSeconds(5),
    });

    private static async Task Until(Downloader download, params DownloadState[] states)
    {
        for (var until = Environment.TickCount64 + 15_000; !states.Contains(download.Now.State); await Task.Delay(5))
            Assert.True(Environment.TickCount64 < until, $"it is {download.Now}");
    }

    private string Place(string name) => Path.Combine(_models, name.Replace('/', '\\'));

    private void AssertThere()
    {
        Assert.Equal(Large, File.ReadAllBytes(Place("made-up/large.bin")));
        Assert.Equal(Small, File.ReadAllBytes(Place("made-up/more/small.json")));
        Assert.True(Downloaded.Has(_models, Version));
        Assert.False(Directory.Exists(Path.Combine(_models, Downloader.Unfinished)));
    }

    [Fact]
    public async Task Everything_arrives_is_checked_and_goes_to_its_place()
    {
        var seen = new List<DownloadNow>();
        await using (var download = New())
        {
            Assert.Equal((DownloadState.Paused, 0, Version.Bytes), (download.Now.State, download.Now.Done, download.Now.Total));
            Assert.False(download.IsLarge);
            download.Changed += () =>
            {
                lock (seen) seen.Add(download.Now);
                // Nothing is in its place before all of it was checked.
                if (download.Now.State != DownloadState.Ready) Assert.False(File.Exists(Place("made-up/more/small.json")) && !Downloaded.IsOurs(_models, Version, "made-up/more/small.json"));
            };
            download.Start();
            download.Start(); // twice is once
            await Until(download, DownloadState.Ready);
        }
        AssertThere();
        Assert.Equal(100, seen[^1].Percent);
        Assert.Equal(2, _server.Asked.Count);
        // The next program knows that it is there, and asks nobody.
        await using var again = New();
        Assert.Equal(DownloadState.Ready, again.Now.State);
        again.Start();
        await Task.Delay(50);
        Assert.Equal(2, _server.Asked.Count);
    }

    [Fact]
    public async Task Broken_off_it_goes_on_where_it_stopped()
    {
        _server.BreakAfter = 1_000_000; // each time
        await using var download = New();
        download.Start();
        await Until(download, DownloadState.Ready);
        AssertThere();
        Assert.Contains(_server.Asked, a => a.Contains("bytes=1000000-", StringComparison.Ordinal));
        Assert.Contains(_server.Asked, a => a.Contains("bytes=2000000-", StringComparison.Ordinal));
        Assert.Equal(Version.Bytes, _server.Sent); // nothing was sent twice
    }

    [Fact]
    public async Task The_server_is_gone_and_comes_back()
    {
        await using var download = New();
        _server.IsGone = true;
        download.Start();
        await Until(download, DownloadState.NoInternet);
        Assert.Equal(0, download.Now.BytesPerSecond);
        _server.IsGone = false;
        await Until(download, DownloadState.Ready); // by itself
        AssertThere();
    }

    [Fact]
    public async Task A_server_that_says_it_is_busy_is_asked_again()
    {
        _server.Says = 503;
        await using var download = New();
        download.Start();
        await Until(download, DownloadState.NoInternet);
        _server.Says = null;
        await Until(download, DownloadState.Ready);
        // And one that doesn't have the file is not.
        await using var other = New(Version with { Id = "other", Files = [new("other/none.bin", 10, Sha([1]))] });
        other.Start();
        await Until(other, DownloadState.Failed);
        Assert.Contains("404", other.Now.Problem);
    }

    [Fact]
    public async Task Slow_it_shows_its_speed_and_can_pause()
    {
        _server.BytesPerSecond = 2_000_000;
        await using var download = New();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        download.Start();
        await Until(download, DownloadState.Running);
        for (var until = Environment.TickCount64 + 10_000; download.Now.BytesPerSecond == 0; await Task.Delay(5)) Assert.True(Environment.TickCount64 < until);
        // On a PC that is busy the server gives less than it is told to. The speed has to fit what really came.
        var now = download.Now;
        Assert.InRange(now.BytesPerSecond, now.Done / watch.Elapsed.TotalSeconds / 10, 8_000_000);
        Assert.NotNull(download.Now.Left);
        await download.PauseAsync();
        var paused = download.Now;
        Assert.Equal(DownloadState.Paused, paused.State);
        Assert.InRange(paused.Done, 1, Version.Bytes - 1);
        await Task.Delay(150);
        Assert.Equal(paused, download.Now);
        // Another program would find the same, and go on there.
        _server.BytesPerSecond = null;
        await using var next = New();
        Assert.Equal(paused.Done, next.Now.Done);
        next.Start();
        await Until(next, DownloadState.Ready);
        AssertThere();
        Assert.True(_server.Asked.Count(a => a.Contains("bytes=", StringComparison.Ordinal)) >= 1);
    }

    [Fact]
    public async Task A_connection_that_gives_nothing_any_more_is_dropped()
    {
        _server.HangAfter = 500_000; // once
        await using var download = New(silence: TimeSpan.FromMilliseconds(300));
        download.Start();
        await Until(download, DownloadState.NoInternet);
        await Until(download, DownloadState.Ready);
        AssertThere();
    }

    [Fact]
    public async Task A_file_with_another_content_is_never_used()
    {
        var other = Bytes(Large.Length, 3);
        _server.Files["/made-up/made-up/large.bin"] = other;
        await using var download = New();
        download.Start();
        await Until(download, DownloadState.WrongFile);
        Assert.Equal(2, _server.Asked.Count); // it was given a second chance
        Assert.Empty(Directory.Exists(Path.Combine(_models, "made-up")) ? Directory.GetFiles(Path.Combine(_models, "made-up")) : []);
        Assert.Equal(0, download.Now.Done);
        // "Download it again", when the place has the right one.
        _server.Files["/made-up/made-up/large.bin"] = Large;
        download.Start();
        await Until(download, DownloadState.Ready);
        AssertThere();
    }

    [Theory]
    [InlineData(2_999_999)]
    [InlineData(3_000_001)]
    public async Task A_file_with_another_size_is_not_used(int size)
    {
        foreach (var tells in (bool[])[true, false])
        {
            _server.TellsSize = tells;
            _server.Files["/made-up/made-up/large.bin"] = size > Large.Length ? [.. Large, 0] : Large[..size];
            await using var download = New();
            download.Start();
            // Without its size told, one that is too short looks like a connection that broke off.
            await Until(download, tells || size > Large.Length ? DownloadState.WrongFile : DownloadState.NoInternet);
            Assert.False(Directory.Exists(Path.Combine(_models, "made-up")));
            await download.DropAsync();
        }
    }

    [Fact]
    public async Task A_server_that_cannot_go_on_sends_all_of_it_again()
    {
        _server.BreakAfter = 1_000_000;
        _server.KnowsRanges = false;
        await using var download = New();
        download.Start();
        await Until(download, DownloadState.NoInternet);
        _server.BreakAfter = null;
        await Until(download, DownloadState.Ready);
        AssertThere();
    }

    [Fact]
    public async Task Without_room_it_says_how_much_is_missing()
    {
        _free = 1_000_000;
        await using var download = New();
        download.Start();
        await Until(download, DownloadState.NoSpace);
        Assert.Equal(Version.Bytes + Downloader.Spare - _free, download.Now.Missing);
        Assert.Empty(_server.Asked);
        _free = 1L << 40; // the user has made some
        download.Start();
        await Until(download, DownloadState.Ready);
    }

    [Fact]
    public async Task With_a_limited_internet_it_waits_until_the_user_says_so()
    {
        _metered = true;
        await using (var download = New())
        {
            download.Start();
            await Until(download, DownloadState.Metered);
            await Task.Delay(60);
            Assert.Empty(_server.Asked);
            // Another network: it begins by itself, and stops again when that one ends.
            _server.BytesPerSecond = 2_000_000;
            _metered = false;
            await Until(download, DownloadState.Running);
            for (var until = Environment.TickCount64 + 10_000; download.Now.Done == 0; await Task.Delay(5)) Assert.True(Environment.TickCount64 < until);
            _metered = true;
            await Until(download, DownloadState.Metered);
        }
        _server.BytesPerSecond = null;
        await using var anyway = New();
        anyway.Start(alsoMetered: true);
        await Until(anyway, DownloadState.Ready);
        AssertThere();
    }

    [Fact]
    public async Task Two_at_once_never_write_the_same_files()
    {
        _server.BytesPerSecond = 2_000_000;
        await using var first = New();
        await using var second = New();
        first.Start();
        await Until(first, DownloadState.Running);
        second.Start();
        await Until(second, DownloadState.Failed);
        Assert.Contains("another program", second.Now.Problem);
        _server.BytesPerSecond = null;
        await Until(first, DownloadState.Ready);
        AssertThere();
    }

    /// <summary>The program was ended while the checked files moved to their places, or right after one of them was checked.</summary>
    [Fact]
    public async Task A_program_that_ended_in_the_middle_goes_on()
    {
        // One file checked, the other half there.
        var unfinished = Path.Combine(_models, Downloader.Unfinished, Version.Id, "made-up");
        Directory.CreateDirectory(Path.Combine(unfinished, "more"));
        File.WriteAllBytes(Path.Combine(unfinished, "more", "small.json"), Small);
        File.WriteAllBytes(Path.Combine(unfinished, "large.bin.part"), Large[..1_234_567]);
        await using (var download = New())
        {
            Assert.Equal(1_234_567 + Small.Length, download.Now.Done);
            download.Start();
            await Until(download, DownloadState.Ready);
            AssertThere();
            Assert.Contains("bytes=1234567-", Assert.Single(_server.Asked));
        }
        // In the middle of the moves: one is in its place already, and it is written down that they are ours.
        Directory.CreateDirectory(Path.Combine(unfinished, "more"));
        File.Move(Place("made-up/more/small.json"), Path.Combine(unfinished, "more", "small.json"));
        Assert.False(Downloaded.Has(_models, Version));
        await using var again = New();
        again.Start();
        await Until(again, DownloadState.Ready);
        Assert.Equal(Small, File.ReadAllBytes(Place("made-up/more/small.json")));
        Assert.True(Downloaded.Has(_models, Version));
    }

    [Fact]
    public async Task Only_what_came_from_the_downloader_is_removed_or_copied()
    {
        // Somebody had one of the files there already, and one of their own next to it.
        Directory.CreateDirectory(Path.Combine(_models, "made-up", "more"));
        File.WriteAllText(Place("made-up/more/small.json"), "mine");
        File.WriteAllText(Place("made-up/notes.txt"), "mine, too");
        Assert.NotNull(Downloaded.Remove(_models, Version)); // nothing was downloaded, so nothing is removed
        await using (var download = New())
        {
            download.Start();
            await Until(download, DownloadState.Ready);
        }
        Assert.Equal("mine", File.ReadAllText(Place("made-up/more/small.json")));
        Assert.Equal(["made-up/large.bin"], Downloaded.FilesOf(_models, Version));

        var elsewhere = Path.Combine(_models, "elsewhere");
        Assert.Equal("There is not enough room.", Downloaded.Copy(_models, elsewhere, Version, _ => 1000));
        Assert.NotNull(Downloaded.Copy(_models, _models, Version, _ => long.MaxValue));
        Assert.Null(Downloaded.Copy(_models, elsewhere, Version, _ => long.MaxValue));
        Assert.Equal(Large, File.ReadAllBytes(Path.Combine(elsewhere, "made-up", "large.bin")));
        Assert.False(File.Exists(Path.Combine(elsewhere, "made-up", "notes.txt")));

        Assert.Null(Downloaded.Remove(_models, Version));
        Assert.False(File.Exists(Place("made-up/large.bin")));
        Assert.Equal(["mine, too", "mine"], [File.ReadAllText(Place("made-up/notes.txt")), File.ReadAllText(Place("made-up/more/small.json"))]);
        Assert.Null(Downloaded.Remove(elsewhere, Version));
        Assert.False(Directory.Exists(Path.Combine(elsewhere, "made-up")));
    }

    [Theory]
    [InlineData("../outside.bin")]
    [InlineData("a/../../outside.bin")]
    [InlineData("C:/outside.bin")]
    [InlineData("/outside.bin")]
    [InlineData("")]
    public void A_name_that_leads_outside_the_folder_is_refused(string name) =>
        Assert.ThrowsAny<ArgumentException>(() => New(Version with { Files = [new(name, 1, Sha([1]))] }));

    [Fact]
    public async Task What_is_written_down_cannot_make_it_delete_something_else()
    {
        await using (var download = New())
        {
            download.Start();
            await Until(download, DownloadState.Ready);
        }
        File.WriteAllText(Place("other.txt"), "keep me");
        File.WriteAllText(Path.Combine(_models, Downloaded.Folder, "made-up.json"), "{\"version\":1,\"id\":\"made-up\",\"files\":[\"other.txt\",\"../x\",\"made-up/large.bin\"]}");
        Assert.Equal(["made-up/large.bin"], Downloaded.FilesOf(_models, Version));
        Assert.Null(Downloaded.Remove(_models, Version));
        Assert.True(File.Exists(Place("other.txt")));
        File.WriteAllText(Path.Combine(_models, Downloaded.Folder, "made-up.json"), "{");
        Assert.Null(Downloaded.FilesOf(_models, Version));
    }

    /// <summary>An address that never answers: .NET says "cancelled" then, and nobody has cancelled anything.</summary>
    [Fact]
    public async Task A_connection_that_is_never_made_is_no_internet_and_goes_on_later()
    {
        var silent = true;
        await using var download = new Downloader(Version, _models, new Uri(_server.Address, "made-up/"), new DownloadHelp
        {
            IsMetered = () => false, Free = _ => _free, TryAgain = TimeSpan.FromMilliseconds(20), LongestWait = TimeSpan.FromMilliseconds(50),
            Handler = new Silent(() => silent),
        });
        download.Start();
        await Until(download, DownloadState.NoInternet);
        silent = false;
        await Until(download, DownloadState.Ready);
    }

    private sealed class Silent(Func<bool> isSilent) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            isSilent() ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("The request was canceled.", new TimeoutException())) : base.SendAsync(request, stop);
    }

    [Fact]
    public async Task Something_unexpected_is_a_failure_and_not_a_download_that_never_ends()
    {
        await using var download = new Downloader(Version, _models, new Uri(_server.Address, "made-up/"), new DownloadHelp { IsMetered = () => throw new InvalidOperationException("strange"), Free = _ => _free });
        download.Start();
        await Until(download, DownloadState.Failed);
        download.Start(); // and it can be tried again
        await Until(download, DownloadState.Failed);
        await download.PauseAsync();
    }

    [Fact]
    public void A_whole_drive_can_have_the_models()
    {
        Assert.Equal("D:\\made-up\\large.bin", Downloaded.Inside("D:\\", "made-up/large.bin"));
        Assert.Throws<ArgumentException>(() => Downloaded.Inside("D:\\", ""));
        Assert.Throws<ArgumentException>(() => Downloaded.Inside("D:\\models", "../x"));
    }

    [Fact]
    public async Task A_copy_leaves_files_that_are_there_by_hand_and_takes_its_own_back_when_it_fails()
    {
        await using (var download = New())
        {
            download.Start();
            await Until(download, DownloadState.Ready);
        }
        var to = Path.Combine(_models, "elsewhere");
        Directory.CreateDirectory(Path.Combine(to, "made-up", "more"));
        // Another one with the same name: then it is not copied, or the only good one would be deleted afterwards.
        var small = Path.Combine(to, "made-up", "more", "small.json");
        File.WriteAllText(small, "by hand");
        Assert.NotNull(Downloaded.Copy(_models, to, Version, _ => long.MaxValue));
        Assert.Equal([small], Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories));
        Assert.Equal("by hand", File.ReadAllText(small));
        // The same one, put there by hand, stays theirs.
        File.Copy(Place("made-up/more/small.json"), small, overwrite: true);
        Assert.Null(Downloaded.Copy(_models, to, Version, _ => long.MaxValue));
        Assert.Equal(["made-up/large.bin"], Downloaded.FilesOf(to, Version));
        Assert.Null(Downloaded.Remove(to, Version));
        Assert.True(File.Exists(small));
        // The second file can't be read: the first one doesn't stay behind.
        var other = Path.Combine(_models, "other");
        using (new FileStream(Place("made-up/more/small.json"), FileMode.Open, FileAccess.Read, FileShare.None)) Assert.NotNull(Downloaded.Copy(_models, other, Version, _ => long.MaxValue));
        Assert.Empty(Directory.EnumerateFiles(other, "*", SearchOption.AllDirectories));
        // And what is in use can be removed later.
        using (new FileStream(Place("made-up/more/small.json"), FileMode.Open, FileAccess.Read, FileShare.None)) Assert.NotNull(Downloaded.Remove(_models, Version));
        Assert.NotNull(Downloaded.FilesOf(_models, Version));
        Assert.Null(Downloaded.Remove(_models, Version));
        Assert.False(File.Exists(Place("made-up/more/small.json")));
    }

    /// <summary>The app offers no download before we have copies of our own, and no address is anywhere else.</summary>
    [Fact]
    public void There_is_no_address_yet() => Assert.Null(DownloadPlace.Of(FeatureList.Talking));
}
