using System.Diagnostics;
using Assistant.Act.Handlers;
using Assistant.Understand.Text;
using VoicePc.Platform.Windows.Apps;
using VoicePc.Routing.Grammar;

namespace Assistant.Voice;

/// <summary>
/// Block 12's app index, ported from the partner's Block 5 by reference: his Start-menu scan
/// (<see cref="StartMenuApps"/>) and his spoken names (<see cref="AppNameIndex"/>: the full name,
/// and the name without its vendor, "Microsoft Edge" -> "edge"). Part 2's &lt;app&gt; slot accepts
/// every spoken name, Block 4 is biased towards the display names, and Block 10 starts an app by
/// its shortcut. His built-in aliases ("browser", "mail", "files") are left out: they name apps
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
    }

    /// <summary>Spoken names, for Part 2 (<c>UnderstandData.WithApps</c>).</summary>
    public IReadOnlyList<string> Spoken { get; }

    /// <summary>Display names, as the recogniser writes them: Block 4's fixed hotwords.</summary>
    public IReadOnlyList<string> DisplayNames { get; }

    /// <summary>Name -> shortcut, for Block 10's open_app and switch_app.</summary>
    public InstalledApps Apps { get; }

    /// <summary>Apps with a shortcut.</summary>
    public int Count { get; }

    public long ScanMs { get; private set; }

    /// <summary>Reads the Start menu now (tens of ms).</summary>
    public static AppIndex Scan()
    {
        var watch = Stopwatch.StartNew();
        var index = Build(StartMenuApps.DisplayNames(), StartMenuShortcuts.Paths());
        index.ScanMs = watch.ElapsedMilliseconds;
        return index;
    }

    /// <param name="displayNames">Start-menu names, as his scan gives them.</param>
    /// <param name="shortcuts">Display name -> shortcut path; a name without one is still a spoken name.</param>
    public static AppIndex Build(IReadOnlyList<string> displayNames, IReadOnlyDictionary<string, string> shortcuts)
    {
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
/// returns names only, and Block 10 needs something to start (docs/requests-for-voicepc.md).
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
