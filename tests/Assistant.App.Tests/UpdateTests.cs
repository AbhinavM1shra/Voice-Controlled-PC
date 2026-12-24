using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Assistant.App.Engine;
using Velopack.Locators;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 7b, step 4: new versions, without windows. The installer is never started here: the packages are made up, and where Velopack itself is
/// used it is only asked and never told to install.
/// </summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;
    private DateTimeOffset _time = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private bool _metered;

    private readonly List<UpdateMemory> _memories = [];

    public void Dispose()
    {
        Task.WaitAll([.. _memories.Select(m => m.Written)]);
        Directory.Delete(_folder, recursive: true);
    }

    private UpdateMemory Memory()
    {
        var memory = new UpdateMemory(_folder);
        _memories.Add(memory);
        return memory;
    }

    /// <summary>Packages that are what a test says.</summary>
    private sealed class Packages(string folder, string own) : IUpdatePackages
    {
        public UpdatePackage? There { get; set; }

        public UpdatePackage? Early { get; set; }

        public Exception? Fails { get; set; }

        public string? Words { get; set; }

        public string? InPlace { get; set; }

        public int Looked, Got;

        public TaskCompletionSource? Waits { get; set; }

        public List<(string? Version, string? File, string Options)> Installed { get; } = [];

        public Task<UpdatePackage?> FindAsync(bool early)
        {
            Looked++;
            return Fails is { } why ? Task.FromException<UpdatePackage?>(why) : Task.FromResult(early ? Early ?? There : There);
        }

        public async Task GetAsync(UpdatePackage package, Action<int> percent, CancellationToken stop)
        {
            Got++;
            percent(50);
            if (Waits is { } waits) await waits.Task.WaitAsync(stop);
            InPlace = package.Version;
        }

        public UpdatePackage? Here() => InPlace is { } version ? new UpdatePackage(version, 1, false) : null;

        public string? FileOfThis(string version)
        {
            var file = Path.Combine(folder, $"App-{version}-full.nupkg");
            if (version == own) File.WriteAllText(file, version);
            return File.Exists(file) ? file : null;
        }

        public void Install(UpdatePackage? package, string? file, IReadOnlyList<string> options)
        {
            if (Fails is { } why) throw why;
            Installed.Add((package?.Version, file, string.Join(' ', options)));
        }

        public string? ReadMessage() => Words;
    }

    private Packages New(string version = "0.1.0") => new(_folder, version) { There = new("0.1.1", 100, false) };

    private RealUpdates Updates(Packages packages, string version = "0.1.0", string? news = null) => Updates(packages, Memory(), version, news);

    private RealUpdates Updates(Packages packages, UpdateMemory memory, string version, string? news = null) => new(packages, memory, version, Path.Combine(_folder, "cache"), ["--no-act"], news, new UpdateHelp { Clock = () => _time, IsMetered = () => _metered });

    /// <summary>A start of the program, up to where it is decided whether another version takes over.</summary>
    private (RealUpdates Updates, bool Ends) Start(Packages packages, string version, bool byThemselves = true, bool comesUp = true, string? news = null)
    {
        var memory = Memory();
        var back = memory.Begin(version, File.Exists);
        var updates = Updates(packages, memory, version, news);
        var ends = RealUpdates.GoesToAnother(updates, byThemselves, back);
        if (!ends && comesUp) updates.Started();
        memory.Written.Wait();
        return (updates, ends);
    }

    private async Task GetNewAsync(Packages packages)
    {
        var updates = Start(packages, "0.1.0").Updates;
        await updates.TickAsync();
        Assert.Equal(UpdateState.Ready, updates.Now.State);
        await updates.Saved;
    }

    // ---- Looking and getting ---------------------------------------------------------------------------

    [Fact]
    public async Task It_looks_at_the_start_and_as_often_as_wanted_and_gets_what_is_new()
    {
        var packages = New();
        packages.There = null;
        var updates = Updates(packages);
        await updates.TickAsync();
        Assert.Equal((new UpdateNow(UpdateState.UpToDate, Looked: _time), 1), (updates.Now, packages.Looked));
        await updates.TickAsync();
        _time += TimeSpan.FromHours(5.9);
        await updates.TickAsync();
        Assert.Equal(1, packages.Looked);
        packages.There = new("0.1.1", 100, false);
        _time += TimeSpan.FromHours(0.2);
        await updates.TickAsync();
        Assert.Equal((2, 1, UpdateState.Ready, "0.1.1"), (packages.Looked, packages.Got, updates.Now.State, updates.Now.Version));
        updates.Use(new UpdateWishes(EveryHours: 168));
        _time += TimeSpan.FromHours(7); // the last look had said when the next one is
        await updates.TickAsync();
        _time += TimeSpan.FromDays(6);
        await updates.TickAsync();
        Assert.Equal((3, 1), (packages.Looked, packages.Got)); // it is here already
        Assert.Empty(packages.Installed); // nothing is installed while it runs
    }

    [Fact]
    public async Task Without_internet_it_is_quiet_and_tries_again_and_says_so_to_who_asks()
    {
        var packages = New();
        packages.Fails = new HttpRequestError_("no internet");
        var updates = Updates(packages);
        await updates.TickAsync();
        Assert.Equal(new UpdateNow(), updates.Now);
        _time += TimeSpan.FromMinutes(29);
        await updates.TickAsync();
        Assert.Equal(1, packages.Looked);
        await updates.CheckAsync(); // "Check now"
        Assert.Equal(UpdateState.NoAnswer, updates.Now.State);
        packages.Fails = null;
        _time += TimeSpan.FromMinutes(31);
        await updates.TickAsync();
        Assert.Equal(UpdateState.Ready, updates.Now.State);
    }

    private sealed class HttpRequestError_(string message) : Exception(message);

    [Fact]
    public async Task Off_in_privacy_nothing_is_ever_asked()
    {
        var packages = New();
        var updates = Updates(packages);
        updates.Use(new UpdateWishes(MayAsk: false));
        await updates.TickAsync();
        await updates.CheckAsync();
        await updates.GetAsync();
        Assert.Equal((0, 0), (packages.Looked, packages.Got));
        updates.Use(new UpdateWishes());
        await updates.TickAsync();
        Assert.Equal(1, packages.Looked);
    }

    [Theory]
    [InlineData(false, false, true)] // the user gets them
    [InlineData(true, true, true)] // the internet has a limit
    [InlineData(true, true, false)] // and nobody wants to be asked
    public async Task Otherwise_it_only_says_that_there_is_one(bool byThemselves, bool metered, bool asks)
    {
        var packages = New();
        _metered = metered;
        var updates = Updates(packages);
        updates.Use(new UpdateWishes(ByThemselves: byThemselves, AsksWhenMetered: asks));
        await updates.TickAsync();
        if (byThemselves && !asks) Assert.Equal(UpdateState.Ready, updates.Now.State);
        else
        {
            Assert.Equal((UpdateState.There, "0.1.1", 0), (updates.Now.State, updates.Now.Version, packages.Got));
            await updates.GetAsync(); // the user's yes
            Assert.Equal((UpdateState.Ready, 1), (updates.Now.State, packages.Got));
        }
    }

    [Fact]
    public async Task Early_versions_are_only_for_those_who_want_them()
    {
        var packages = New();
        (packages.There, packages.Early) = (null, new("0.2.0-beta.1", 100, true));
        var updates = Updates(packages);
        await updates.TickAsync();
        Assert.Equal(UpdateState.UpToDate, updates.Now.State);
        updates.Use(new UpdateWishes(Early: true)); // it looks at once
        await updates.TickAsync();
        Assert.Equal((UpdateState.Ready, "0.2.0-beta.1"), (updates.Now.State, updates.Now.Version));
        // Turned off again before it was installed.
        updates.Use(new UpdateWishes());
        await updates.Saved;
        Assert.False(updates.InstallNow());
        Assert.False(Start(packages, "0.1.0").Ends);
        Assert.Empty(packages.Installed);
    }

    [Fact]
    public async Task Turning_checks_off_stops_a_download()
    {
        var packages = New();
        packages.Waits = new TaskCompletionSource();
        var updates = Updates(packages);
        var work = updates.TickAsync();
        LiveAppTests.Until(() => updates.Now is { State: UpdateState.Getting, Percent: 50 });
        updates.Use(new UpdateWishes(MayAsk: false));
        await work;
        Assert.Equal((UpdateState.Unknown, null), (updates.Now.State, packages.InPlace));
    }

    // ---- Installing -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_version_is_installed_at_the_next_start_and_says_what_is_new()
    {
        var packages = New();
        var (first, ends) = Start(packages, "0.1.0");
        Assert.False(ends);
        await first.TickAsync();
        await first.Saved;
        Assert.True(File.Exists(Path.Combine(_folder, "cache", "version-before", "App-0.1.0-full.nupkg"))); // to go back to

        Assert.True(Start(packages, "0.1.0").Ends);
        Assert.Equal([("0.1.1", null, "--no-act")], packages.Installed);
        packages.InPlace = null; // the installer has done it
        const string news = "# New\n\n- **Better at names**: It was trained\n- **Fixed: Word**: No first letter is lost\nnot this line";
        var (next, again) = Start(packages, "0.1.1", news: news);
        Assert.False(again);
        Assert.Equal([new News("Better at names", "It was trained"), new News("Fixed: Word", "No first letter is lost")], next.WhatsNew!);
        Assert.Null(next.WentBackFrom);
        next.Seen();
        await next.Saved;
        Assert.Null(Start(packages, "0.1.1", news: news).Updates.WhatsNew);
        // The first version somebody has is not new to them.
        Directory.Delete(_folder, true);
        Directory.CreateDirectory(_folder);
        Assert.Null(Start(packages, "0.1.1", news: news).Updates.WhatsNew);
    }

    [Fact]
    public async Task The_user_can_restart_at_once_and_is_asked_once_after_three_days()
    {
        var packages = New();
        var updates = Updates(packages);
        await updates.TickAsync();
        Assert.False(updates.AsksToRestart());
        _time += TimeSpan.FromDays(3.1);
        Assert.True(updates.AsksToRestart());
        Assert.False(updates.AsksToRestart());
        await updates.CheckAsync();
        await updates.Saved;
        Assert.False(Updates(packages).AsksToRestart()); // also not after a new start
        Assert.True(updates.InstallNow());
        Assert.Equal("0.1.1", Assert.Single(packages.Installed).Version);
    }

    [Fact]
    public async Task With_that_turned_off_a_start_installs_nothing_and_what_cannot_be_installed_is_not_tried_for_ever()
    {
        var packages = New();
        await GetNewAsync(packages);
        Assert.False(Start(packages, "0.1.0", byThemselves: false).Ends);
        // The installer does nothing, twice: the same version starts again each time.
        Assert.True(Start(packages, "0.1.0").Ends);
        Assert.True(Start(packages, "0.1.0").Ends);
        Assert.False(Start(packages, "0.1.0").Ends);
        // It can't even be started.
        packages.Fails = new IOException();
        Assert.False(Updates(packages).InstallNow());
    }

    /// <summary>The version ends before it is up, two times.</summary>
    [Fact]
    public async Task A_version_that_does_not_start_goes_back_to_the_one_before()
    {
        var packages = New();
        await GetNewAsync(packages);
        Assert.True(Start(packages, "0.1.0").Ends);
        packages.Installed.Clear();
        Assert.False(Start(packages, "0.1.1", comesUp: false).Ends);
        Assert.False(Start(packages, "0.1.1", comesUp: false).Ends);
        Assert.True(Start(packages, "0.1.1", comesUp: false).Ends);
        var kept = Path.Combine(_folder, "cache", "version-before", "App-0.1.0-full.nupkg");
        Assert.Equal([(null, kept, "--no-act")], packages.Installed);

        // The one before is back, and says it once. The bad one is not got again, and a newer one is.
        var (back, ends) = Start(packages, "0.1.0");
        Assert.Equal((false, "0.1.1", null), (ends, back.WentBackFrom, back.WhatsNew));
        await back.TickAsync();
        Assert.Equal(UpdateState.UpToDate, back.Now.State);
        back.Seen();
        await back.Saved;
        Assert.Null(Start(packages, "0.1.0").Updates.WentBackFrom);
        packages.There = new("0.1.2", 100, false);
        await back.CheckAsync();
        Assert.Equal((UpdateState.Ready, "0.1.2"), (back.Now.State, back.Now.Version));
    }

    [Fact]
    public async Task Going_back_is_tried_once_and_only_with_something_to_go_back_to()
    {
        // Never updated: there is no version before.
        var packages = New("0.1.1");
        for (var i = 0; i < 4; i++) Assert.False(Start(packages, "0.1.1", comesUp: false).Ends);
        Directory.Delete(_folder, true);
        Directory.CreateDirectory(_folder);

        packages = New();
        await GetNewAsync(packages);
        Start(packages, "0.1.0");
        for (var i = 0; i < 2; i++) Start(packages, "0.1.1", comesUp: false);
        Assert.True(Start(packages, "0.1.1", comesUp: false).Ends);
        // The installer could not do it, and this version is started again: it goes on, and doesn't try for ever.
        for (var i = 0; i < 3; i++) Assert.False(Start(packages, "0.1.1", comesUp: false).Ends);
    }

    [Fact]
    public void One_start_that_was_cut_off_does_not_count()
    {
        var packages = New();
        Start(packages, "0.1.0", comesUp: false);
        Start(packages, "0.1.0");
        Start(packages, "0.1.0", comesUp: false);
        Assert.Equal(1, new UpdateMemory(_folder).Notes.Starts);
        File.WriteAllText(Path.Combine(_folder, UpdateMemory.FileName), "{ broken");
        Assert.Equal(new UpdateNotes().Last, new UpdateMemory(_folder).Notes.Last); // and it starts
    }

    [Fact]
    public async Task A_message_of_the_developers_is_there_until_it_is_read()
    {
        var packages = New();
        packages.Words = """{ "id": "1", "title": "Dictation in Word has a problem", "text": "A fix is on its way. Notepad works" }""";
        var updates = Updates(packages);
        await updates.TickAsync();
        Assert.Equal(new DeveloperMessage("1", "Dictation in Word has a problem", "A fix is on its way. Notepad works"), updates.Message);
        updates.ReadMessage();
        await updates.CheckAsync();
        Assert.Null(updates.Message);
        packages.Words = "{ nonsense";
        await updates.CheckAsync();
        Assert.Equal((null, UpdateState.Ready), (updates.Message, updates.Now.State));
    }

    [Theory]
    [InlineData("0.1.10", "0.1.9", true)]
    [InlineData("0.1.9", "0.1.10", false)]
    [InlineData("0.2.0", "0.2.0-beta.1", true)]
    [InlineData("0.2.0-beta.10", "0.2.0-beta.9", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("nonsense", "0.1.0", false)]
    public void Newer_is_by_number(string one, string other, bool newer) => Assert.Equal(newer, UpdateMemory.IsNewer(one, other));

    [Fact]
    public void There_is_no_address_and_only_a_folder_of_this_pc_is_taken_for_tests()
    {
        Assert.Null(UpdatePlace.Ours);
        Assert.True(UpdatePlace.IsFolderHere(_folder));
        foreach (var place in (string[])["https://example.com/", "http://127.0.0.1/", @"\\server\share", "//server/share", "versions", _folder + "none", ""]) Assert.False(UpdatePlace.IsFolderHere(place), place);
        // And the text that comes with the app can be read.
        Assert.InRange(RealUpdates.Read(File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", RealUpdates.NewsFile))).Count, 1, 4);
    }

    // ---- Velopack itself, with a small package made here --------------------------------------------------

    private static string Package(string folder, string version, string channel)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{AppInfo.Id}-{version}{(channel == "win" ? "" : "-" + channel)}-full.nupkg");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using var spec = new StreamWriter(zip.CreateEntry(AppInfo.Id + ".nuspec").Open());
            spec.Write($"""<?xml version="1.0" encoding="utf-8"?><package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd"><metadata><id>{AppInfo.Id}</id><title>x</title><description>x</description><authors>x</authors><version>{version}</version><channel>{channel}</channel><mainExe>x.exe</mainExe><os>win</os><rid>win-x64</rid></metadata></package>""");
        }
        var bytes = File.ReadAllBytes(file);
        File.WriteAllText(Path.Combine(folder, $"releases.{channel}.json"), $$"""{"Assets":[{"PackageId":"{{AppInfo.Id}}","Version":"{{version}}","Type":"Full","FileName":"{{Path.GetFileName(file)}}","SHA1":"{{Convert.ToHexString(SHA1.HashData(bytes))}}","SHA256":"{{Convert.ToHexString(SHA256.HashData(bytes))}}","Size":{{bytes.Length}},"NotesMarkdown":"","NotesHTML":""}]}""", new UTF8Encoding(false));
        return file;
    }

    [Fact]
    public async Task Velopack_finds_and_gets_them_from_a_folder()
    {
        var (feed, here) = (Path.Combine(_folder, "feed"), Directory.CreateDirectory(Path.Combine(_folder, "app", "packages")).FullName);
        Package(feed, "0.1.1", "win");
        Package(feed, "0.2.0-beta.1", "beta");
        var own = Package(here, "0.1.0", "win");
        var packages = new VelopackPackages(feed, new TestVelopackLocator(AppInfo.Id, "0.1.0", here, logger: null));
        Assert.Equal(own, packages.FileOfThis("0.1.0"));
        Assert.Null(packages.FileOfThis("0.0.9"));
        Assert.Null(packages.Here());
        Assert.Equal(("0.2.0-beta.1", true), await packages.FindAsync(early: true) is { } early ? (early.Version, early.IsEarly) : default);
        var found = (await packages.FindAsync(early: false))!;
        Assert.Equal(("0.1.1", false), (found.Version, found.IsEarly));
        await packages.GetAsync(found, _ => { }, default);
        Assert.Equal("0.1.1", packages.Here()!.Version);
        Assert.Null(packages.ReadMessage());
        File.WriteAllText(Path.Combine(feed, VelopackPackages.MessageName), "{}");
        Assert.Equal("{}", packages.ReadMessage());
        Directory.Delete(feed, true);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => packages.FindAsync(early: false)); // not "up to date"
    }
}
