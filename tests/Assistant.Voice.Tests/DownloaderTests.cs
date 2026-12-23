using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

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
        download.Start();
        await Until(download, DownloadState.Running);
        for (var until = Environment.TickCount64 + 10_000; download.Now.BytesPerSecond == 0; await Task.Delay(5)) Assert.True(Environment.TickCount64 < until);
        Assert.InRange(download.Now.BytesPerSecond, 200_000, 8_000_000);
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

    /// <summary>The app offers no download before we have copies of our own, and no address is anywhere else.</summary>
    [Fact]
    public void There_is_no_address_yet() => Assert.Null(DownloadPlace.Of(FeatureList.Talking));

    /// <summary>A web server that can do everything a bad internet does.</summary>
    private sealed class SmallServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private bool _hung;

        public SmallServer()
        {
            _listener.Start();
            _ = ListenAsync();
        }

        public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");

        public Dictionary<string, byte[]> Files { get; } = [];

        public List<string> Asked { get; } = [];

        public long Sent { get; private set; }

        public int? BreakAfter { get; set; }

        public int? HangAfter { get; set; }

        public int? BytesPerSecond { get; set; }

        public int? Says { get; set; }

        public bool IsGone { get; set; }

        public bool KnowsRanges { get; set; } = true;

        public bool TellsSize { get; set; } = true;

        private async Task ListenAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = AnswerAsync(client);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using var _ = client;
            try
            {
                if (IsGone) return;
                await using var stream = client.GetStream();
                var text = new StringBuilder();
                var one = new byte[1];
                while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await stream.ReadAsync(one, _stop.Token) == 0) return;
                    text.Append((char)one[0]);
                }
                var request = text.ToString();
                var path = request.Split(' ')[1];
                var range = request.Split("\r\n").FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) ?? "";
                lock (Asked) Asked.Add($"{path} {range}".Trim());
                if (Says is { } code || !Files.TryGetValue(path, out var bytes))
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {Says ?? 404} No\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token);
                    return;
                }
                var from = KnowsRanges && range.Length > 0 ? int.Parse(range.Split('=')[1].TrimEnd('-')) : 0;
                var head = (from > 0 ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{bytes.Length - 1}/{bytes.Length}\r\n" : "HTTP/1.1 200 OK\r\n")
                    + (TellsSize ? $"Content-Length: {bytes.Length - from}\r\n" : "") + "Connection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                var end = BreakAfter is { } most ? Math.Min(bytes.Length, from + most) : bytes.Length;
                for (var at = from; at < end;)
                {
                    if (HangAfter is { } hang && !_hung && at - from >= hang)
                    {
                        _hung = true;
                        await Task.Delay(Timeout.Infinite, _stop.Token);
                    }
                    var piece = Math.Min(BytesPerSecond is { } speed ? speed / 50 : 65536, end - at);
                    await stream.WriteAsync(bytes.AsMemory(at, piece), _stop.Token);
                    at += piece;
                    Sent += piece;
                    if (BytesPerSecond is not null) await Task.Delay(20, _stop.Token);
                }
                await stream.FlushAsync(_stop.Token);
                if (end < bytes.Length)
                {
                    // What was sent arrives, and then the connection is gone.
                    client.Client.Shutdown(SocketShutdown.Send);
                    await Task.Delay(50, _stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
