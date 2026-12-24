using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Vision lane, Step 4: the calibration profile on disk is numbers only, encrypted for this Windows user.</summary>
public class VisionProfileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vision-profile-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void A_saved_profile_loads_back_and_is_not_plain_text()
    {
        var store = new ProfileStore(Path.Combine(_folder, "vision-profile.dat"));
        Assert.Null(store.Load());
        var profile = new HeadProfile(1.5, -2, 20, -18, 9, -12)
        {
            Made = "2026-12-18",
            Gestures = new Dictionary<string, GestureRange> { ["raise_eyebrows"] = new(0.05, 0.71) },
        };
        store.Save(profile);
        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(profile with { Gestures = loaded.Gestures }, loaded);
        Assert.Equal(new GestureRange(0.05, 0.71), loaded.Gestures["raise_eyebrows"]);
        var bytes = File.ReadAllText(store.Path!, System.Text.Encoding.Latin1);
        Assert.DoesNotContain("raise_eyebrows", bytes);
        Assert.DoesNotContain("NeutralYaw", bytes);
    }

    [Fact]
    public void A_damaged_profile_is_ignored()
    {
        var store = new ProfileStore(Path.Combine(_folder, "vision-profile.dat"));
        store.Save(new HeadProfile(0, 0, 15, -15, 10, -10));
        var bytes = File.ReadAllBytes(store.Path!);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(store.Path!, bytes);
        Assert.Null(store.Load());
    }
}
