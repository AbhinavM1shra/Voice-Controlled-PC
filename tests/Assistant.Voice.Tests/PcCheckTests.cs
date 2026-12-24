namespace Assistant.Voice.Tests;

/// <summary>Which PC can do what (24 Dec 2026), with made-up PCs.</summary>
public class PcCheckTests
{
    private static readonly PcFacts Good = new("Windows 11", 26100, "X64", "Intel Core Ultra 7 258V", 32, 210, ["Intel Arc 140V GPU (16GB)"], "Intel AI Boost", 1, 1);

    [Fact]
    public void A_good_pc_can_do_everything_with_the_best_versions()
    {
        var check = new PcCheck(Good);
        Assert.All(FeatureList.All, v => Assert.True(check.Of(v).Can));
        Assert.Equal((FeatureList.Talking, FeatureList.LongerRequests, FeatureList.FaceAndHands), (check.Best(Part.Talking), check.Best(Part.LongerRequests), check.Best(Part.FaceAndHands)));
    }

    [Theory]
    [InlineData(31, "qwen3-4b-int4")]
    [InlineData(16, "qwen3-4b-int4")]
    [InlineData(32, "qwen3-4b-int8")]
    public void Less_memory_takes_the_smaller_language_model(int memory, string id) => Assert.Equal(id, new PcCheck(Good with { MemoryGb = memory }).Best(Part.LongerRequests)!.Id);

    [Fact]
    public void Too_little_memory()
    {
        var check = new PcCheck(Good with { MemoryGb = 8 });
        Assert.True(check.Of(Part.Talking).Can);
        Assert.Equal("Needs 16 GB of memory. This PC has 8 GB", check.Of(Part.LongerRequests).WhyNot);
        Assert.Equal("Needs 8 GB of memory. This PC has 4 GB", new PcCheck(Good with { MemoryGb = 4 }).Of(Part.Talking).WhyNot);
        Assert.False(check.Of(Part.LongerRequests).OnlySpace);
    }

    [Fact]
    public void No_room()
    {
        var check = new PcCheck(Good with { FreeGb = 7.25 });
        Assert.Equal(FeatureList.LongerRequestsSmaller, check.Best(Part.LongerRequests)); // the smaller one still fits
        check = new PcCheck(Good with { FreeGb = 1.5 });
        Assert.Equal(new Verdict("Needs 6 GB of free space. This PC has 1.5 GB", OnlySpace: true), check.Of(Part.LongerRequests));
        Assert.Equal(new Verdict("Needs 2 GB of free space. This PC has 1.5 GB", OnlySpace: true), check.Of(Part.Talking));
        // What is there already needs no room.
        check = new PcCheck(Good with { FreeGb = 0.1 }, isHere: v => v == FeatureList.Talking || v == FeatureList.LongerRequests);
        Assert.True(check.Of(Part.Talking).Can && check.Of(Part.LongerRequests).Can);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4060", null, false, false)]
    [InlineData("AMD Radeon 780M Graphics", null, false, false)]
    [InlineData("AMD Radeon 780M Graphics", "AMD IPU Device", false, false)] // OpenVINO is Intel's
    [InlineData("Microsoft Basic Display Adapter", "Intel AI Boost", false, true)]
    [InlineData("Intel UHD Graphics 620", null, true, true)]
    [InlineData("Intel UHD Graphics", null, true, true)]
    [InlineData("Intel HD Graphics", null, false, false)]
    [InlineData("Intel Iris Xe Graphics", null, true, true)]
    [InlineData("Intel HD Graphics 520", null, true, true)]
    [InlineData("Intel HD Graphics 4600", null, false, false)]
    [InlineData("Intel HD Graphics Family", null, false, false)]
    public void The_graphics_have_to_be_ones_that_OpenVINO_can_use(string graphics, string? chip, bool longer, bool face)
    {
        var check = new PcCheck(Good with { Graphics = [graphics], AiChip = chip });
        Assert.Equal((longer, face), (check.Of(Part.LongerRequests).Can, check.Of(Part.FaceAndHands).Can));
        Assert.Equal(longer ? null : "Needs an Intel graphics chip", check.Of(Part.LongerRequests).WhyNot);
        Assert.Equal(face ? null : "Needs an Intel graphics or AI chip", check.Of(Part.FaceAndHands).WhyNot);
    }

    [Fact]
    public void Two_graphics_chips_are_fine_when_one_of_them_is() =>
        Assert.True(new PcCheck(Good with { Graphics = ["NVIDIA GeForce RTX 4060", "Intel Iris Xe Graphics"] }).Of(Part.LongerRequests).Can);

    [Fact]
    public void No_camera_and_a_processor_for_arm()
    {
        Assert.Equal("Needs a camera", new PcCheck(Good with { Cameras = 0 }).Of(Part.FaceAndHands).WhyNot);
        var arm = new PcCheck(Good with { Architecture = "Arm64" });
        Assert.All(FeatureList.All, v => Assert.Equal("Needs an Intel or AMD processor. This PC has another kind", arm.Of(v).WhyNot));
    }

    [Fact]
    public async Task This_pc_is_read_without_names_of_people_or_folders()
    {
        var pc = await PcFacts.ReadAsync(AppContext.BaseDirectory);
        Assert.True(pc.MemoryGb > 0 && pc.FreeGb > 0 && pc.Build > 10000);
        Assert.StartsWith("Windows 1", pc.Windows, StringComparison.Ordinal);
        Assert.DoesNotContain("(R)", pc.Processor);
        var report = new PcCheck(pc).Report();
        Assert.Contains("Memory: ", report);
        foreach (var secret in (string[])[Environment.UserName, Environment.MachineName, "Users", "\\"]) Assert.DoesNotContain(secret, report, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the console says to "check pc", and to "check pc" with a file.</summary>
    [Fact]
    public async Task It_can_be_said_and_saved()
    {
        var folder = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;
        try
        {
            var said = new List<string>();
            await PcCheck.SayAsync("", said.Add, new PartsOnDisk([folder], folder, folder));
            Assert.Contains("Talking and typing, Parakeet v2 int8: ", Assert.Single(said));
            Assert.DoesNotContain("(on this PC)", said[0]); // this folder is empty
            var file = Path.Combine(folder, "this pc.txt");
            await PcCheck.SayAsync($" \"{file}\" ", said.Add, new PartsOnDisk([folder], folder, folder));
            Assert.Contains("Memory: ", File.ReadAllText(file));
            Assert.Equal($"  (saved: {file})", said[^1]);
            await PcCheck.SayAsync(Path.Combine(folder, "none", "x.txt"), said.Add, new PartsOnDisk([folder], folder, folder));
            Assert.StartsWith("  (not saved: ", said[^1]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The speech model is in VoicePc's own list, too. When that changes, this one has to.</summary>
    [Fact]
    public void The_list_of_files_is_right()
    {
        var speech = VoicePc.Recognition.Models.ModelCatalog.ParakeetTdtV2Int8;
        Assert.All(speech.Files, f => Assert.Contains(new FeatureFile($"{speech.Folder}/{f.Name}", f.Size, f.Sha256), FeatureList.Talking.Files));
        Assert.Contains(FeatureList.Talking.Files, f => f.Name == "silero_vad.onnx");
        Assert.All(FeatureList.All, v => Assert.Equal(v, FeatureList.Find(v.Id)));
        Assert.All(FeatureList.All.SelectMany(v => v.Files), f =>
        {
            Assert.True(f.Bytes > 0);
            Assert.Matches("^[0-9a-f]{64}$", f.Sha256);
            Assert.DoesNotContain('\\', f.Name);
        });
        Assert.Equal(FeatureList.All.Sum(v => v.Files.Count), FeatureList.All.SelectMany(v => v.Files).Select(f => f.Name).Distinct().Count());
        // As the page Features shows it.
        Assert.InRange(FeatureList.LongerRequests.Bytes, 4_000_000_000, 4_100_000_000);
    }
}
