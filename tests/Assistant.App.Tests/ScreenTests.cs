using Assistant.App.Screens;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>--screen and --screens: the list of screens, the options, and the picture files.</summary>
public class ScreenTests
{
    [Fact]
    public void The_list_is_the_design_folder()
    {
        var ours = ScreenList.All.Where(s => !s.Name.StartsWith("controls/our-", StringComparison.Ordinal)).ToList();
        Assert.Equal(LayoutFile.Names.Order(StringComparer.Ordinal), ours.Select(s => s.Name).Order(StringComparer.Ordinal));
        foreach (var screen in ours) Assert.Equal(LayoutFile.Size(screen.Name), new System.Windows.Size(screen.Width, screen.Height));
    }

    [Fact]
    public void Options_are_read() => Wpf.Run(() =>
    {
        Assert.Equal(new Options(), Options.Parse([]));
        Assert.Equal("controls/01-button", Options.Parse(["--screen", "controls/01-button"]).Screen!.Name);
        Assert.Equal("controls/01-button", Options.Parse(["--screen", @"Controls\01-button.layout.txt"]).Screen!.Name);
        var pictures = Options.Parse(["--screens", "out", "--scale", "150"]);
        Assert.Equal(("out", 150), (pictures.Pictures, pictures.Percent));
        Assert.Equal(new Options(NoAct: true, NoModelServer: true), Options.Parse(["--no-act", "--no-slm-start"]));
        Assert.Equal(new Options(SkipSetUp: true, InBackground: true), Options.Parse(["--skip-set-up", "--in-background"]));
        // Two copies at once only for tests, and models only from this PC.
        // It really clicks and types, so never with the microphone or the user's own files.
        Assert.NotNull(Options.Parse(["--only-in", "Test"]).Error);
        Assert.NotNull(Options.Parse(["--only-in", "Test", "--play", "x"]).Error);
        Assert.NotNull(Options.Parse(["--only-in", "Test", "--user-folder", "x"]).Error);
        Assert.NotNull(Options.Parse(["--play", "x", "--user-folder", "x", "--only-in"]).Error);
        Assert.NotNull(Options.Parse(["--play-new"]).Error);
        Assert.Equal(new Options(OnlyIn: "Test", Play: "x", PlayNew: true, UserFolder: "y"), Options.Parse(["--only-in", "Test", "--play", "x", "--play-new", "--user-folder", "y"]));
        Assert.NotNull(Options.Parse(["--beside"]).Error);
        Assert.NotNull(Options.Parse(["--beside", "--no-act"]).Error);
        Assert.Equal(new Options(NoAct: true, UserFolder: "x", Beside: true), Options.Parse(["--beside", "--no-act", "--user-folder", "x"]));
        Assert.Equal("http://127.0.0.1:5000", Options.Parse(["--models-from", "http://127.0.0.1:5000"]).ModelsFrom);
        foreach (var address in (string[])["http://example.com/", "file:///C:/x", "nonsense"]) Assert.NotNull(Options.Parse(["--models-from", address]).Error);
        // New versions from a folder on this PC, and from nowhere else.
        Assert.Equal(new Options(UpdatesFrom: Path.GetTempPath()), Options.Parse(["--updates-from", Path.GetTempPath()]));
        foreach (var place in (string[])["https://example.com/", @"\\server\share", @"C:\not\there"]) Assert.NotNull(Options.Parse(["--updates-from", place]).Error);
        Assert.Equal(new Options(Pretend: true), Options.Parse(["--pretend"]));
        Assert.Equal(new Options(UserFolder: "me"), Options.Parse(["--user-folder", "me"]));
#if DEBUG
        Assert.Equal(new Options(Play: "clips", PlayRound: true), Options.Parse(["--play", "clips", "--play-round"]));
#else
        Assert.NotNull(Options.Parse(["--play", "clips"]).Error); // only we need it
#endif
        // One without a value between two that have one.
        var mixed = Options.Parse(["--screens", "out", "--pretend", "--scale", "150"]);
        Assert.Equal(("out", 150, true, null), (mixed.Pictures, mixed.Percent, mixed.Pretend, mixed.Error));
    });

    [Theory]
    [InlineData("--screen", "settings/99-nothing", "no screen")]
    [InlineData("--screen", "controls/10-gesture", "not built yet")]
    [InlineData("--screen", "set-up/27-more", "no screen")]
    [InlineData("--screens", null, "needs a value")]
    [InlineData("--scale", "big", "number")]
    [InlineData("--scale", "5000", "number")]
    [InlineData("--colour", "red", "Unknown option")]
    public void Wrong_options_say_what_is_wrong(string option, string? value, string expected) => Wpf.Run(() =>
        Assert.Contains(expected, Options.Parse(value is null ? [option] : [option, value]).Error));

    [Fact]
    public void Pictures_are_saved_with_the_design_next_to_them() => Wpf.Run(() =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "assistant-app-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var said = new List<string>();
            var screens = ((string[])["controls/01-button", "settings/04-general", "controls/10-gesture"]).Select(n => ScreenList.Find(n)!).ToList();
            var count = Pictures.Save(screens, Wpf.App.Theme, folder, 150, said.Add);
            var files = Directory.EnumerateFiles(folder, "*.png", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToHashSet();
            Assert.Equal(3, count);
            Assert.Equal(
                ["controls/01-button.compare.png", "controls/01-button.png", "settings/04-general.dark.compare.png", "settings/04-general.dark.png", "settings/04-general.light.compare.png", "settings/04-general.light.png"],
                files.Order(StringComparer.Ordinal));
            Assert.Contains("Not built yet: 1 screens.", said);

            using var file = File.OpenRead(Path.Combine(folder, "controls/01-button.png"));
            var picture = System.Windows.Media.Imaging.BitmapFrame.Create(file);
            Assert.Equal((666, 252), (picture.PixelWidth, picture.PixelHeight));
        }
        finally
        {
            Wpf.App.Theme.Appearance = Appearance.Light;
            Directory.Delete(folder, recursive: true);
        }
    });
}
