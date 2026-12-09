using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 12's app index from the partner's Start-menu names: the same names reach Part 2's
/// &lt;app&gt; slot, Block 4's hotwords and Block 10's shortcut lookup, and what Part 2 puts in
/// args.app finds the shortcut.
/// </summary>
public class AppIndexTests
{
    private static readonly string[] Names =
    [
        "Microsoft Edge", "OBS Studio", "Uninstall OBS Studio", "Python 3.12 (64-bit)", "Visual Studio Code", "Git Bash", "Steam Help",
    ];

    private static readonly Dictionary<string, string> Links = Names.ToDictionary(n => n, n => $@"C:\Start Menu\{n}.lnk");

    private static readonly AppIndex Index = AppIndex.Build(Names, Links);

    [Theory]
    [InlineData("microsoft edge", "Microsoft Edge")]
    [InlineData("edge", "Microsoft Edge")]          // his vendor rule
    [InlineData("OBS studio", "OBS Studio")]
    [InlineData("git bash", "Git Bash")]
    [InlineData("visual studio code", "Visual Studio Code")]
    public void Spoken_names_find_the_shortcut(string said, string name)
    {
        var app = Index.Apps.Find(said);

        Assert.NotNull(app);
        Assert.Equal(name, app.Name);
        Assert.Equal($@"C:\Start Menu\{name}.lnk", app.Shortcut);
    }

    [Fact]
    public void His_clean_up_drops_uninstallers_help_and_version_suffixes()
    {
        Assert.Null(Index.Apps.Find("uninstall obs studio"));
        Assert.Null(Index.Apps.Find("steam help"));
        var python = Index.Apps.Find(Understand.Text.TextNorm.Simplify("Python 3.12"));
        Assert.NotNull(python);
        Assert.Equal("Python 3.12", python.Name);
        Assert.DoesNotContain("Python 3.12 (64-bit)", Index.DisplayNames);
    }

    [Fact]
    public void His_built_in_aliases_are_left_out()
    {
        Assert.DoesNotContain("browser", Index.Spoken);
        Assert.DoesNotContain("mail", Index.Spoken);
        Assert.DoesNotContain("files", Index.Spoken);
    }

    [Fact]
    public void Packaged_apps_come_from_the_Apps_folder_and_start_by_AppID()
    {
        var folder = new Dictionary<string, string>
        {
            ["Calculator"] = AppsFolder.Target("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            ["Microsoft Teams"] = AppsFolder.Target("MSTeams_8wekyb3d8bbwe!MSTeams"),
            ["Microsoft Edge"] = AppsFolder.Target("MSEdge"),
        };
        var index = AppIndex.Build(Names, Links, folder);

        Assert.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", index.Apps.Find("calculator")!.Shortcut);
        Assert.Equal("Microsoft Teams", index.Apps.Find("teams")!.Name); // his vendor rule applies here too
        Assert.Equal(@"C:\Start Menu\Microsoft Edge.lnk", index.Apps.Find("edge")!.Shortcut); // a shortcut file wins
        Assert.Contains("Calculator", index.DisplayNames);
        Assert.Contains("calculator", index.Spoken, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, index.FromAppsFolder);
        Assert.Equal(Index.Count + 2, index.Count);
    }

    [Fact]
    public void The_lookup_says_what_a_name_starts_and_suggests_close_names()
    {
        var folder = new Dictionary<string, string> { ["Calculator"] = AppsFolder.Target("Calc!App") };
        var index = AppIndex.Build(Names, Links, folder);

        Assert.Contains(@"Calculator, started by shell:AppsFolder\Calc!App", AppLookup.Describe(index, "Calculator")[0]);
        Assert.Contains("Block 10's own table", AppLookup.Describe(index, "notepad")[0]);
        Assert.Contains("Close: OBS Studio", AppLookup.Describe(index, "studio one")[0]);
    }

    [Fact]
    public void A_name_without_a_shortcut_is_spoken_but_cannot_be_started()
    {
        var index = AppIndex.Build(["Spotify", "Zoom"], new Dictionary<string, string> { ["Spotify"] = @"C:\s.lnk" });

        Assert.Contains("zoom", index.Spoken, StringComparer.OrdinalIgnoreCase);
        Assert.Null(index.Apps.Find("zoom"));
        Assert.Equal(1, index.Count);
    }

    [Fact]
    public void Display_names_are_the_hotwords()
    {
        Assert.Contains("Microsoft Edge", Index.DisplayNames);
        Assert.Contains("OBS Studio", Index.DisplayNames);
    }

    [Theory]
    [InlineData("open obs studio", "OBS Studio")]
    [InlineData("open edge", "Microsoft Edge")]
    [InlineData("switch to git bash", "Git Bash")]
    [InlineData("Open Python 3.12.", "Python 3.12")]
    public async Task What_part_2_hears_is_what_block_10_finds(string said, string name)
    {
        var pipeline = new UnderstandPipeline(Fixtures.Data.WithApps(Index.Spoken), new FixedClock());

        var results = await pipeline.ProcessAllAsync(Fixtures.Speech(said), Fixtures.Screen("explorer"));

        var intent = Assert.Single(results).intent!;
        Assert.Equal(IntentKind.Command, intent.Kind);
        var app = intent.Args["app"]!.GetValue<string>();
        Assert.Equal(name, Index.Apps.Find(app)?.Name);
    }
}
