using Assistant.Act.Handlers;
using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Understand.Text;

namespace Assistant.Voice;

/// <summary>What can be a short name for an app: "open" and the name must not mean something else already.</summary>
public static class AppNameRules
{
    private const int MaxWords = 3, MaxLetters = 30;

    /// <param name="say">The short name the user wants.</param>
    /// <param name="app">The app it is for.</param>
    /// <param name="names">The other short names there are, without the one that is being changed.</param>
    /// <returns>Why not, for the user to read; null: it can.</returns>
    public static string? WhyNot(string say, string app, IEnumerable<AppShortName> names, AppIndex apps, UnderstandData data)
    {
        var simple = TextNorm.Simplify(say);
        if (!simple.Any(char.IsLetter)) return simple.Length == 0 ? "Type a short name first." : $"“{say.Trim()}” has no letters in it.";
        if (simple.Length > MaxLetters || simple.Split(' ').Length > MaxWords) return $"“{say.Trim()}” is too long. Use up to {MaxWords} words.";
        if (IsCommand(simple)) return $"“{say.Trim()}” is a command already.";
        if (names.FirstOrDefault(n => AppShortNames.IsSame(n.Say, simple)) is { } taken && !taken.App.Equals(app, StringComparison.OrdinalIgnoreCase)) return $"“{say.Trim()}” opens {taken.App} already.";
        return Opens(simple, apps, data) is { } other && !IsOne(other, app, apps) ? $"“{say.Trim()}” opens {other} already." : null;

        // On its own, or after "open" and "switch to".
        bool IsCommand(string name) => data.Config.DeicticWords.Contains(name)
            || data.Commands.Commands.SelectMany(c => c.Patterns).Where(p => p.Slot is null).Select(p => TextNorm.Simplify(p.Text)).Any(p => p == name || p == "open " + name || p == "switch to " + name);
    }

    /// <summary>The app that a name opens without the user's own names; null: none.</summary>
    public static string? Opens(string name, AppIndex apps, UnderstandData data)
    {
        if (data.Config.AppAliases.TryGetValue(TextNorm.Simplify(name), out var alias)) name = alias;
        return AppTable.Find(name)?.Name ?? apps.Apps.Find(name)?.Name;
    }

    /// <summary>It is on this PC.</summary>
    public static bool IsInstalled(string app, AppIndex apps) => AppTable.Find(app) is not null || apps.Apps.Find(app) is not null;

    // "Word" and "Microsoft Word" can be the same one.
    private static bool IsOne(string one, string other, AppIndex apps) => one.Equals(other, StringComparison.OrdinalIgnoreCase)
        || (AppTable.Find(one) is { } entry && AppTable.Find(other) == entry) || (apps.Apps.Find(one) is { } app && apps.Apps.Find(other) == app);
}
