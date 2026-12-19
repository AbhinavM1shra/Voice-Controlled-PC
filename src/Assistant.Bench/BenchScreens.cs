using System.Text.Json;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;

namespace Assistant.Bench;

/// <summary>
/// Real apps' screens as test data (19 Dec 2026): src/Assistant.Bench/Screens/&lt;name&gt;.json, so the planner bench
/// can ask with the 20 to 100 controls a real app has instead of a harness screen's 3 to 9. The screens mode
/// reads one open window by its handle (nothing is brought forward or pressed) and saves its controls without
/// anything of the person's: no Notepad tabs or text, no folder of theirs, no account name.
/// </summary>
public static class BenchScreens
{
    /// <summary>The place in the window that has the cursor, as the live screen model gives it when the app is in front.</summary>
    private static readonly Dictionary<string, (string Title, FocusedField? Field, Func<TopWindow, bool> Is)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["calculator"] = ("Calculator", null, w => w.Title == "Calculator"),
        ["calculator-scientific"] = ("Calculator", null, w => w.Title == "Calculator"),
        ["notepad"] = ("note.txt - Notepad", new FocusedField("Text editor", "Document", FieldKind.PlainText, false), w => w.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase)),
        ["explorer"] = ("bench-sandbox - File Explorer", null, w => w.ClassName == "CabinetWClass" && w.Title.Contains(Desk.SandboxName, StringComparison.OrdinalIgnoreCase)),
        ["settings-display"] = ("Settings", null, w => w.Title == "Settings"),
        ["browser"] = ("New Tab - Google Chrome", new FocusedField("Address and search bar", "Edit", FieldKind.PlainText, false), w => w.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase) && w.Title.StartsWith("New Tab", StringComparison.Ordinal)),
    };

    /// <summary>The only folders kept from File Explorer's side list.</summary>
    private static readonly HashSet<string> Places = new(StringComparer.OrdinalIgnoreCase) { "Home", "Gallery", "Desktop", "Downloads", "Documents", "Pictures", "Music", "Videos", "This PC", "Network" };

    private static string PathOf(string root, string name) => Path.Combine(root, "src", "Assistant.Bench", "Screens", name + ".json");

    public static int Capture(BenchOptions options)
    {
        if (options.Only is not { } name || !Known.TryGetValue(name, out var known))
        {
            Console.Error.WriteLine($"screens --only one of: {string.Join(", ", Known.Keys)}");
            return 64;
        }
        using var windows = new WindowsPlatform();
        if (windows.Platform.Windows.TopLevelWindows().FirstOrDefault(known.Is) is not { } window)
        {
            Console.Error.WriteLine($"No open window for {name}.");
            return 2;
        }
        var seen = new LiveScreenModel(windows, new SystemClock()).CaptureWindow(window.Handle);
        var kept = seen.Controls.Where(c => Keeps(name, c)).Select(c => c.Patterns.Contains(ControlPattern.Window) ? c with { Name = known.Title } : c with { State = c.State?.StartsWith("value=", StringComparison.Ordinal) == true ? null : c.State }).ToList();
        if (name == "notepad") kept.Insert(Math.Min(1, kept.Count), new ControlInfo("c0", "Text editor", "Document", "", [0, 100, 900, 500], [ControlPattern.Value, ControlPattern.Scroll], true) { Landmark = "content" });
        var screen = seen with
        {
            TMs = 0,
            FocusedApp = seen.FocusedApp with { WindowTitle = known.Title },
            FocusedField = known.Field,
            Controls = [.. kept.Select((c, i) => c with { Id = $"c{i + 1}" })],
        };
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(options.Root, name))!);
        File.WriteAllText(PathOf(options.Root, name), ContractJson.Serialize(screen, indented: true).ReplaceLineEndings("\n") + "\n");
        Console.WriteLine($"{name}: {screen.FocusedApp.Name}, {screen.Controls.Count} controls kept, {seen.Controls.Count - screen.Controls.Count} left out");
        return 0;
    }

    private static bool Keeps(string name, ControlInfo c)
    {
        if (c.Name.Contains('@') || c.Name.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Personal", StringComparison.OrdinalIgnoreCase)
            || c.Name.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase)) return false;
        return name switch
        {
            "notepad" => c.ControlType is "Window" or "Button" or "MenuItem" or "SplitButton" or "CheckBox",
            "explorer" => c.ControlType != "TreeItem" || Places.Contains(c.Name),
            _ => true,
        };
    }

    /// <summary>A saved screen, with the open windows of a case: "Notepad - note.txt (hidden)", front first.</summary>
    public static ScreenSnapshot Load(string root, string name, IReadOnlyList<string> open)
    {
        var screen = JsonSerializer.Deserialize<ScreenSnapshot>(File.ReadAllText(PathOf(root, name)), ContractJson.Options)!;
        return open.Count == 0 ? screen : WithOpen(screen, open);
    }

    public static ScreenSnapshot WithOpen(ScreenSnapshot screen, IReadOnlyList<string> open)
    {
        // As if the person had used them in this order, the hidden ones last; "(unused)" is a window that is only there.
        static bool Is(string o, string mark) => o.EndsWith($" ({mark})", StringComparison.Ordinal);
        var used = open.Skip(1).Where(o => Is(o, "hidden")).Concat(open.Skip(1).Where(o => !Is(o, "hidden") && !Is(o, "unused"))).ToList();
        var windows = open.Select(o =>
        {
            int? recent = used.IndexOf(o) is >= 0 and var at ? at + 1 : null;
            if (Is(o, "unused")) o = o[..^" (unused)".Length];
            var hidden = o.EndsWith(" (hidden)", StringComparison.Ordinal);
            var parts = (hidden ? o[..^" (hidden)".Length] : o).Split(" - ", 2);
            return new OpenWindow(parts[0], parts.Length < 2 || parts[1] == parts[0] ? "" : parts[1]) { Minimized = hidden ? true : null, Recent = recent };
        }).ToList();
        return screen with
        {
            OpenWindows = windows,
            OpenApps = [.. windows.Select(w => w.App).Distinct(StringComparer.OrdinalIgnoreCase)],
            MinimizedApps = [.. windows.Where(w => w.Minimized == true).Select(w => w.App).Distinct(StringComparer.OrdinalIgnoreCase)],
        };
    }
}
