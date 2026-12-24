using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.App.Engine;
using Assistant.App.ViewModels;

namespace Assistant.App.Tests;

/// <summary>Stage 7b, step 2: what the installer needs. Nothing is installed here.</summary>
public class InstallerTests
{
    /// <summary>The installer starts the program to say that it is being removed. A copy that nobody has installed must do nothing then: Velopack itself does not look.</summary>
    [Theory]
    [InlineData("--veloapp-uninstall")]
    [InlineData("--veloapp-install")]
    [InlineData("--veloapp-updated")]
    [InlineData("--veloapp-obsolete")]
    public void A_copy_that_is_not_installed_ends_at_once(string option)
    {
        Assert.False(OwnPlaces.IsInstalled); // these tests run inside the repository
        Assert.True(Installer.IsForInstaller([option, "0.1.0"]));
        Assert.Equal(0, Startup.Main([option, "0.1.0"]));
    }

    [Fact]
    public void Our_own_options_are_not_the_installers()
    {
        Assert.False(Installer.IsForInstaller([]));
        Assert.False(Installer.IsForInstaller(["--no-act", "--veloapp-uninstall"])); // it puts its own first
        // Before the options are read, and before the look for another copy.
        var main = File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", "Startup.cs"));
        Assert.True(main.IndexOf("Installer.Of(args).Run()", StringComparison.Ordinal) is > 0 and var first && first < main.IndexOf("Options.Parse(args)", StringComparison.Ordinal) && first < main.IndexOf("OneCopy.First()", StringComparison.Ordinal));
    }

    [Fact]
    public void The_version_is_in_one_place()
    {
        var projects = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src"), "*.csproj", SearchOption.AllDirectories).Append(Path.Combine(Repo.Root, "Directory.Build.props"));
        var version = Assert.Single(projects.SelectMany(f => Regex.Matches(File.ReadAllText(f), "<(Version|VersionPrefix|FileVersion|AssemblyVersion)>([^<]+)<").Select(m => (File: Path.GetFileName(f), m.Groups[2].Value))));
        Assert.Equal(("Assistant.App.csproj", AppInfo.Version), version);
        // The library in the app and the tool that packs it belong together.
        var tool = (string)JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root, ".config", "dotnet-tools.json")))!["tools"]!["vpk"]!["version"]!;
        Assert.Contains($"\"Velopack\" Version=\"{tool}\"", File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", "Assistant.App.csproj")));
    }

    /// <summary>The script reads them in the source with these patterns, and stops when there is not exactly one.</summary>
    [Fact]
    public void The_script_finds_the_names_and_the_cameras_models()
    {
        var script = File.ReadAllText(Path.Combine(Repo.Root, "scripts", "make-setup.ps1"));
        var names = File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", "AppInfo.cs"));
        foreach (var (pattern, value) in ((string, string)[])[("const string Id = \"([A-Za-z0-9]+)\"", AppInfo.Id), ("const string InstalledName = \"([^\"]+)\"", AppInfo.InstalledName)])
        {
            Assert.Contains($"'{pattern}'", script);
            Assert.Equal(value, Assert.Single(Regex.Matches(names, pattern)).Groups[1].Value);
        }
        var pattern2 = Regex.Match(script, @"Matches\(\$list, '([^']+)'\)").Groups[1].Value;
        var list = File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.Engine", "Features", "FeatureList.cs"));
        Assert.Equal(7, Regex.Matches(list, pattern2).Count);
        Assert.Contains("MediaPipe", Licences.Models.Select(m => m.Name)); // they are in the setup file, so About has their licence
        // For this user only, and nothing on the desktop.
        Assert.Contains("'--shortcuts', 'StartMenuRoot'", script);
        Assert.DoesNotContain("--msi", script);
    }

    /// <summary>For whoever tries it on another PC: short, and it says what Windows and the company may say.</summary>
    [Fact]
    public void The_text_of_the_test_kit_is_short_and_says_what_can_go_wrong()
    {
        var script = File.ReadAllText(Path.Combine(Repo.Root, "scripts", "make-test-kit.ps1")).Replace("\r\n", "\n");
        var text = Regex.Match(script, "(?s)\\$text = @'\n(.*?)\n'@").Groups[1].Value;
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(lines.Length, 5, 12);
        Assert.All(lines, line => Assert.InRange(line.Length, 1, 115));
        foreach (var words in (string[])["Run anyway", "IT", "Get from a folder", "Uninstall", AppInfo.InstalledName]) Assert.Contains(words, text);
        // The names it uses are those of the app.
        Assert.Equal("Get from a folder", ModelWords.FromFolder);
        Assert.Contains("Not everything is here yet", File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", "ViewModels", "RealSetUp.cs")));
        // Five files of the speech model.
        var list = File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.Engine", "Features", "FeatureList.cs"));
        var talking = Regex.Match(list, @"(?s)FeatureVersion Talking .*?\]\);").Value;
        Assert.Equal(5, Regex.Matches(talking, Regex.Match(script, @"Matches\(\$talking, '([^']+)'\)").Groups[1].Value).Count);
    }

    /// <summary>The installed copy's folders have the ID in their names, and so does the text that lies next to the program.</summary>
    [Fact]
    public void The_text_next_to_the_program_names_the_right_folders()
    {
        var text = File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", "installed.txt"));
        foreach (var folder in (string[])["user", "models", "logs", "cache"]) Assert.Contains($"%LOCALAPPDATA%\\{AppInfo.Id}Data\\{folder} ", text);
        Assert.DoesNotContain("VoiceAccess", text);
        Assert.Matches("^[A-Za-z0-9]+$", AppInfo.Id);
    }
}
