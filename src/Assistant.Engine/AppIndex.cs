using System.Diagnostics;
using System.Runtime.InteropServices;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Understand.Text;
using VoicePc.Platform.Windows.Apps;
using VoicePc.Routing.Grammar;

namespace Assistant.Voice;

/// <summary>
/// Block 12's app index, ported from the partner's Block 5 by reference: his Start-menu scan
/// (<see cref="StartMenuApps"/>) and his spoken names (<see cref="AppNameIndex"/>: the full name,
/// and the name without its vendor, "Microsoft Edge" -> "edge"), plus Windows' Apps folder
/// (<see cref="AppsFolder"/>), which has the packaged apps his scan cannot see: Calculator,
/// Notepad, the new Outlook, Teams, the Store apps. Part 2's &lt;app&gt; slot accepts every spoken
/// name, Block 4 is biased towards the display names, and Block 10 starts an app by its shortcut
/// or its AppID. His built-in aliases ("browser", "mail", "files") are left out: they name apps
/// with no shortcut here, and would make everyday words app names.
/// </summary>
public sealed class AppIndex
{
    private AppIndex(IReadOnlyList<string> spoken, IReadOnlyList<string> displayNames, IReadOnlyList<InstalledApp> apps)
    {
        Spoken = spoken;
        DisplayNames = displayNames;
        Apps = new InstalledApps(apps);
        Count = apps.Count;
        FromAppsFolder = apps.Count(a => AppsFolder.IsTarget(a.Shortcut));
    }

    /// <summary>Spoken names, for Part 2 (<c>UnderstandData.WithApps</c>).</summary>
    public IReadOnlyList<string> Spoken { get; }

    /// <summary>Display names, as the recogniser writes them: Block 4's fixed hotwords.</summary>
    public IReadOnlyList<string> DisplayNames { get; }

    /// <summary>Name -> shortcut, for Block 10's open_app and switch_app.</summary>
    public InstalledApps Apps { get; }

    /// <summary>The name of each app that can be started, for a list to choose from.</summary>
    public IReadOnlyList<string> Names => [.. Apps.All.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Apps that can be started (a shortcut or an AppID).</summary>
    public int Count { get; }

    /// <summary>Of <see cref="Count"/>, the apps known only from the Apps folder (started by AppID).</summary>
    public int FromAppsFolder { get; }

    public long ScanMs { get; private set; }

    /// <summary>
    /// What else means the program all this runs in, after "open" and "switch to". The speech model writes "Q" or "queue" for "Cue" (30 Dec 2026: in 14 of 15
    /// recordings of three computer voices), and "voice control" is what it was called before.
    /// </summary>
    private static readonly Dictionary<string, string[]> OtherNames = new(StringComparer.OrdinalIgnoreCase) { ["Cue"] = ["q", "queue", "voice control"] };

    /// <summary>The name of the program all this runs in, when it has a window (<see cref="With"/>).</summary>
    private string? Program { get; init; }

    /// <summary>The nicknames of apps, with ours. The user's own, and an app that is really called that, come first.</summary>
    public IReadOnlyDictionary<string, string> WithOtherNames(IReadOnlyDictionary<string, string> aliases)
    {
        if (Program is not { } name || !OtherNames.TryGetValue(name, out var others)) return aliases;
        var all = new Dictionary<string, string>(aliases);
        foreach (var other in others.Where(o => Apps.Find(o) is null)) all.TryAdd(other, name);
        return all;
    }

    /// <summary>
    /// The same with the program all this runs in, which may not be in the Start menu: "open &lt;name&gt;" then asks it to show its
    /// window. Its name comes before any other app's.
    /// </summary>
    public AppIndex With(HostProgram program) => new([program.Name, .. Spoken], [program.Name, .. DisplayNames],
        [new InstalledApp(program.Name, HostProgram.Shortcut, [TextNorm.Simplify(program.Name)]), .. Apps.All]) { ScanMs = ScanMs, Program = program.Name };

    /// <summary>Reads the Start menu and the Apps folder now (a few hundred ms).</summary>
    public static AppIndex Scan()
    {
        var watch = Stopwatch.StartNew();
        var index = Build(StartMenuApps.DisplayNames(), StartMenuShortcuts.Paths(), AppsFolder.Targets(TimeSpan.FromSeconds(5)));
        index.ScanMs = watch.ElapsedMilliseconds;
        return index;
    }

    /// <param name="displayNames">Start-menu names, as his scan gives them.</param>
    /// <param name="shortcuts">Display name -> shortcut path; a name without one is still a spoken name.</param>
    /// <param name="appsFolder">Display name -> shell:AppsFolder target (<see cref="AppsFolder.Targets"/>). A
    /// shortcut file wins for the same name; the others are added.</param>
    public static AppIndex Build(IReadOnlyList<string> displayNames, IReadOnlyDictionary<string, string> shortcuts,
        IReadOnlyDictionary<string, string>? appsFolder = null)
    {
        if (appsFolder is { Count: > 0 })
        {
            var targets = new Dictionary<string, string>(shortcuts, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, target) in appsFolder) targets.TryAdd(name, target);
            shortcuts = targets;
            displayNames = [.. displayNames.Concat(appsFolder.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        }
        var index = new AppNameIndex(displayNames, includeWellKnown: false);
        var apps = new List<InstalledApp>();
        foreach (var raw in displayNames)
        {
            if (!shortcuts.TryGetValue(raw, out var path)) continue;
            var one = new AppNameIndex([raw], includeWellKnown: false);
            if (one.DisplayNames.Count == 0) continue; // his clean-up dropped it ("Uninstall ...", "... Help")
            var name = one.DisplayNames[0];
            // His spoken forms, and the same in Part 2's own normal form (args.app is Part 2's text).
            var aliases = one.Spoken.Concat(one.Spoken.Select(TextNorm.Simplify)).Append(TextNorm.Simplify(name))
                .Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            apps.Add(new InstalledApp(name, path, aliases));
        }
        var spoken = index.Spoken.Concat(index.DisplayNames).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        return new AppIndex(spoken, index.DisplayNames, apps);
    }
}

/// <summary>
/// Each Start-menu shortcut's path by display name. The partner's <see cref="StartMenuApps"/>
/// returns names only, and Block 10 needs something to start.
/// </summary>
internal static class StartMenuShortcuts
{
    private static readonly string[] Extensions = [".lnk", ".url", ".appref-ms"];

    public static IReadOnlyDictionary<string, string> Paths()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.StartMenu })
        {
            var root = Environment.GetFolderPath(folder);
            if (root.Length == 0 || !Directory.Exists(root)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.*", options))
                {
                    if (Extensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                        paths.TryAdd(Path.GetFileNameWithoutExtension(file), file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read adds nothing.
            }
        }
        return paths;
    }
}

/// <summary>
/// Block 12: Windows' Apps folder (shell:AppsFolder, what Get-StartApps lists): each app's display
/// name and the target the shell starts, shell:AppsFolder\&lt;AppID&gt;. Packaged apps (Store, MSIX)
/// are only here: they have no shortcut file in the Start-menu folders.
/// </summary>
public static class AppsFolder
{
    private const string Prefix = @"shell:AppsFolder\";

    /// <summary>What the shell starts for an AppID ("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App").</summary>
    public static string Target(string appId) => Prefix + appId;

    public static bool IsTarget(string shortcut) => shortcut.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Display name -> target. Empty when the shell cannot be asked within <paramref name="wait"/>.</summary>
    public static IReadOnlyDictionary<string, string> Targets(TimeSpan wait)
    {
        var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // The Shell objects are apartment-threaded: ask from an STA thread of our own.
        var thread = new Thread(() => Read(targets)) { IsBackground = true, Name = "Block 12 Apps folder" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(wait) ? targets : new Dictionary<string, string>();
    }

    private static void Read(Dictionary<string, string> targets)
    {
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic? folder = shell.NameSpace("shell:AppsFolder");
            if (folder is null) return;
            dynamic items = folder.Items();
            int count = items.Count;
            for (var i = 0; i < count; i++)
            {
                dynamic item = items.Item(i);
                string name = item.Name;
                string appId = item.Path;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(appId)) targets.TryAdd(name.Trim(), Target(appId));
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // No Apps folder: the Start-menu shortcuts alone.
        }
    }
}

/// <summary>Block 12, for :apps in the voice console: what a spoken app name finds, or the whole list.</summary>
public static class AppLookup
{
    public static IReadOnlyList<string> Describe(AppIndex index, string name)
    {
        if (name.Length == 0) return [$"  Block 12: {index.Count} apps: {string.Join(", ", index.DisplayNames)}"];
        var said = TextNorm.Simplify(name);
        var heard = index.Spoken.Contains(said, StringComparer.OrdinalIgnoreCase) ? "Part 2's <app> slot takes it" : "not in Part 2's <app> slot";
        if (AppTable.Find(said) is { } entry) return [$"  \"{name}\": {entry.Name}, from Block 10's own table ({entry.Launch}); {heard}"];
        if (index.Apps.Find(said) is { } app) return [$"  \"{name}\": {app.Name}, started by {app.Shortcut}; {heard}"];
        var words = TextNorm.Parts(said).Where(w => w.Length >= 3).ToList();
        var close = index.DisplayNames.Where(n => words.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(10).ToList();
        return [$"  \"{name}\": no installed app by that name{(close.Count > 0 ? $". Close: {string.Join(", ", close)}" : "")}"];
    }
}
