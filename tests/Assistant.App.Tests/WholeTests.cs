using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Xml.Linq;
using Assistant.App.Dialogs;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Step 8: what must be true for the whole app.</summary>
public partial class WholeTests
{
    public static TheoryData<string> All => [.. ScreenList.All.Where(s => s.IsBuilt && !BarSceneTests.IsOnTheScreen(s.Name)).Select(s => s.Name)];

    /// <summary>The screens and the control sheets.</summary>
    [Theory]
    [MemberData(nameof(All))]
    public void A_screen_opens_in_light_dark_and_high_contrast(string name) => Wpf.Run(() =>
    {
        foreach (var set in Enum.GetValues<ColorSet>())
        {
            using var colors = new UseColors(set);
            using var errors = new WpfErrors();
            using var stage = Open(name);
            Assert.True(Look.All<TextBlock>(stage.View).Any() || name is "controls/04-toggle" or "controls/05-tick-box", $"{name} is empty in {set}");
            errors.AssertNone();
        }
    });

    /// <summary>A wrong name of a brush or icon is no error in WPF. ControlTests looks at the names in the XAML files.</summary>
    [Fact]
    public void Every_resource_name_in_the_code_exists() => Wpf.Run(() =>
    {
        var missing = new List<string>();
        var count = 0;
        foreach (var file in Sources("Assistant.App").Concat(Sources("Assistant.Theme")))
            foreach (Match m in ResourceName().Matches(File.ReadAllText(file)))
            {
                count++;
                if (Wpf.App.TryFindResource(m.Groups[1].Value) is null) missing.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");
            }
        Assert.True(count > 30);
        Assert.Equal([], missing);
    });

    /// <summary>
    /// Every "CLICK opens" in the layout files, used the way our voice commands do it: by the control at that place. A link
    /// to a later stage gives the tip "Not working yet".
    /// </summary>
    [Fact]
    public void Every_link_of_the_design_opens_its_screen() => Wpf.Run(() =>
    {
        var wrong = new List<string>();
        var (links, later) = (0, 0);
        // The cards' buttons close them or do something, which UpdatePagesTests and BarCardTests look at.
        var built = LayoutFile.Names.Where(n => ScreenList.Find(n)!.IsBuilt && !n.StartsWith("updates/", StringComparison.Ordinal) && !BarSceneTests.IsOnTheScreen(n)).ToList();
        foreach (var name in built)
        {
            var items = LayoutFile.Read(name).Where(i => i.Rest.Contains("CLICK opens", StringComparison.Ordinal)).ToList();
            if (items.Count == 0) continue;
            using var stage = Open(name);
            foreach (var item in items)
            {
                var (opened, tips) = (new List<string>(), new List<ToolTip>());
                using var catching = new Catch(opened, tips);
                // The windows on top and the end of set-up close themselves, so they need to be real windows.
                // Only the gesture guide stays below what it opens.
                var closes = stage.View is DialogView and not GestureGuideView || (stage.View is SetUpView && item.Opens == MainView.Home);
                var went = closes ? Closing(name, item) : Going(stage, name, item, opened);
                if (item.Opens is null) later++;
                else links++;
                if (item.Opens is null ? tips.Count != 1 || went is not null : went != item.Opens || tips.Count > 0) wrong.Add($"{name}: {item.Name} opens {went ?? "nothing"}, the design has {item.Opens ?? "a later stage"}");
            }
        }
        Assert.Equal([], wrong);
        // As many as the text files have, so none was missed by reading them wrongly.
        var lines = built.SelectMany(n => File.ReadLines(Path.Combine(LayoutFile.Folder, n + ".layout.txt"))).Count(l => l.Contains("CLICK opens", StringComparison.Ordinal));
        Assert.Equal((lines, 7), (links + later, later));

        static string? Going(Stage stage, string name, LayoutItem item, List<string> opened)
        {
            Use(At(stage.View, item));
            var went = opened.SingleOrDefault() ?? (Page(stage) is { } page && page != name ? page : null);
            // Back for the next link of this file.
            if (stage.View is MainView main) main.Shell.Open(name);
            if (stage.View is SetUpView setUp) setUp.Open(name);
            Stage.Wait();
            stage.View.UpdateLayout();
            return went;
        }

        // These don't open a page, they go back to the one below them.
        static string? Closing(string name, LayoutItem item)
        {
            var window = WindowFor(name);
            var closed = false;
            window.Closed += (_, _) => closed = true;
            var show = Windows.Show;
            var home = false;
            try
            {
                Windows.Show = w => home = w is MainWindow { View.Shell.Current.Screen: MainView.Home };
                InWindow(window, () =>
                {
                    Use(At((FrameworkElement)window.Content, item));
                    if (item.Opens is not null) SetUpTests.Until(() => closed);
                    // Not by closing it here.
                    if (!closed) item = item with { Rest = "" };
                });
            }
            finally
            {
                Windows.Show = show;
            }
            return !closed || item.Rest.Length == 0 ? null : window is SetUpWindow && !home ? null : item.Opens;
        }
    });

    /// <summary>The theme and the engine, and nothing else: no other packages than the installer's, which the user has allowed (24 Dec 2026), and no network of its own.</summary>
    [Fact]
    public void The_app_uses_only_the_theme_and_the_engine()
    {
        Assert.Equal(["Assistant.Bar", "Assistant.Engine", "Assistant.Theme"], References("Assistant.App").Order(StringComparer.Ordinal));
        Assert.Equal([], References("Assistant.Theme"));
        // The bar and the engine don't know each other: the app joins them.
        // Both know the list of what one tells the other, which is in a project of its own.
        Assert.Equal(["Assistant.Bar.Facts", "Assistant.Theme", "VoicePc.Feedback"], References("Assistant.Bar").Order(StringComparer.Ordinal));
        Assert.Equal(["VoicePc.Core"], References("Assistant.Bar.Facts"));
        Assert.DoesNotContain("Assistant.Bar", Engine());
        foreach (var assembly in (System.Reflection.Assembly[])[typeof(App).Assembly, typeof(ThemeManager).Assembly, typeof(Bar.StatusBar).Assembly])
        {
            var others = assembly.GetReferencedAssemblies().Select(a => a.Name!).Where(n => !WindowsOwn().IsMatch(n) && n != "Assistant.Theme" && (assembly != typeof(App).Assembly || n is not ("Assistant.Engine" or "Assistant.Understand" or "Assistant.Speech.VoicePc" or "Assistant.Bar" or "Velopack")) && n is not ("Assistant.Bar.Facts" or "VoicePc.Core" or "VoicePc.Feedback"));
            Assert.Equal([], others);
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("System.Net", StringComparison.Ordinal));
        }

        // The windows don't know it, as they don't know the engine.
        Assert.All(Sources("Assistant.App").Where(f => File.ReadAllText(f).Contains("using Velopack", StringComparison.Ordinal)), f => Assert.Equal("Engine", Path.GetFileName(Path.GetDirectoryName(f))));

        static List<string> Engine() => [.. XDocument.Load(Path.Combine(Repo.Root, "src", "Assistant.Engine", "Assistant.Engine.csproj")).Descendants("ProjectReference").Select(r => Path.GetFileNameWithoutExtension((string)r.Attribute("Include")!))];

        static List<string> References(string project)
        {
            var file = XDocument.Load(Path.Combine(Repo.Root, "src", project, project + ".csproj"));
            Assert.Equal(project == "Assistant.App" ? ["Velopack"] : [], file.Descendants("PackageReference").Select(p => (string)p.Attribute("Include")!));
            Assert.Empty(file.Descendants("Reference"));
            return [.. file.Descendants("ProjectReference").Select(r => Path.GetFileNameWithoutExtension((string)r.Attribute("Include")!))];
        }
    }

    /// <summary>
    /// The windows and view models know voice control only as IVoice, so that they can't wait for the engine by accident. The
    /// reader and the user's words are parts of the same place.
    /// </summary>
    [Fact]
    public void Only_one_place_uses_the_engine()
    {
        var users = Sources("Assistant.App").Concat(Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", "Assistant.App"), "*.xaml", SearchOption.AllDirectories))
            .Where(f => UsesEngine().IsMatch(File.ReadAllText(f))).ToList();
        Assert.Contains(users, f => Path.GetFileName(f) == "RealVoice.cs");
        Assert.All(users, f => Assert.Equal("Engine", Path.GetFileName(Path.GetDirectoryName(f))));
    }

    /// <summary>It writes no files, except the settings and the pictures of --screens.</summary>
    [Fact]
    public void Only_the_settings_and_the_pictures_are_written_to_files()
    {
        var writers = Sources("Assistant.App").Concat(Sources("Assistant.Theme")).Where(f => WritesFiles().IsMatch(File.ReadAllText(f))).Select(f => Path.GetFileName(f));
        Assert.Equal(["Pictures.cs", "SettingsFile.cs"], writers.Order(StringComparer.Ordinal));
    }

    /// <summary>What the README says must stay true.</summary>
    [Fact]
    public void The_readme_names_things_that_exist()
    {
        var folder = Path.Combine(Repo.Root, "src", "Assistant.App");
        var readme = File.ReadAllText(Path.Combine(folder, "README.md"));
        var links = MarkdownLink().Matches(readme).Select(m => m.Groups[1].Value).Where(l => !l.StartsWith("http", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, l => Assert.True(Path.Exists(Path.Combine(folder, l)), $"{l} does not exist"));
        foreach (var option in (string[])["--screen ", "--screens ", "--scale ", "--pretend", "--no-act", "--no-slm-start", "--settings "]) Assert.Contains(option, readme, StringComparison.Ordinal);
        foreach (Match m in ScreenOption().Matches(readme)) Assert.True(ScreenList.Find(m.Groups[1].Value) is { IsBuilt: true }, m.Value);
    }

    private static UIElement At(FrameworkElement view, LayoutItem item) =>
        Look.All<Control>(view).Where(c => c is ButtonBase or TabItem).MinBy(c =>
        {
            var at = Look.Bounds(c, view);
            return (new Point(at.X + at.Width / 2, at.Y + at.Height / 2) - new Point(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2)).Length;
        })!;

    // What a screen reader and our voice commands do with a control: press it, or select it.
    private static void Use(UIElement control)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(control);
        if (control is TabItem tab) tab.IsSelected = true;
        else if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider item) item.Select();
        else ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        Stage.Wait();
    }

    private static IEnumerable<string> Sources(string project) =>
        Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", project), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"));

    [GeneratedRegex("\"((?:Brush|Text|Icon|Gap|Size|Pad|Button|State|Corner|Shadow|Focus)\\.[A-Za-z0-9.]+)\"")]
    private static partial Regex ResourceName();

    [GeneratedRegex(@"^(System(\..+)?|Microsoft\.Win32\..+|PresentationCore|PresentationFramework|WindowsBase|UIAutomation(Types|Provider)|netstandard|mscorlib)$")]
    private static partial Regex WindowsOwn();

    [GeneratedRegex(@"\bFile\.(Create|Write|Append|Open|Copy|Move|Delete)|StreamWriter|new FileStream|Directory\.(Create|Delete|Move)|IsolatedStorage|Registry\.SetValue|(Create|Delete)SubKey")]
    private static partial Regex WritesFiles();

    [GeneratedRegex(@"Assistant\.(Voice|Contracts|Understand|Act|Vision|Perception|Feedback|Speech)\b|\bVoicePc\b")]
    private static partial Regex UsesEngine();

    [GeneratedRegex(@"\]\(([^)#]+)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"--screen ([a-z0-9/-]+)")]
    private static partial Regex ScreenOption();
}

/// <summary>The app has the colours of one file, whatever Windows says, as long as this lives.</summary>
internal sealed class UseColors : IDisposable
{
    private readonly ResourceDictionary _before, _now;

    public UseColors(ColorSet set)
    {
        _before = Wpf.App.Resources.MergedDictionaries.Single(d => d.MergedDictionaries.Count == 0 && d.Contains("Brush.Primary.Base"));
        _now = ThemeManager.Load(set);
        Swap(_before, _now);
    }

    public void Dispose() => Swap(_now, _before);

    private static void Swap(ResourceDictionary from, ResourceDictionary to)
    {
        var all = Wpf.App.Resources.MergedDictionaries;
        all[all.IndexOf(from)] = to;
    }
}
