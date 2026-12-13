using System.Runtime.Versioning;

namespace VoicePc.Platform.Windows.Apps;

/// <summary>
/// Display names of the apps in the Start menu (the shortcut files in the per-machine and per-user
/// Start-menu folders). A stand-in for Layer 7's app index, which will add packaged apps and launch
/// targets; this is enough to validate "open {app}" while dictating and to bias recognition towards
/// installed app names.
/// </summary>
[SupportedOSPlatform("windows")]
public static class StartMenuApps
{
    public static IReadOnlyList<string> DisplayNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.StartMenu })
        {
            string root = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                continue;
            }
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }))
                {
                    if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
                        || file.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase))
                    {
                        names.Add(Path.GetFileNameWithoutExtension(file));
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return names.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
