using System.Text.RegularExpressions;

namespace Assistant.App.Engine;

/// <summary>The keys that can be the talk key.</summary>
internal static partial class TalkKeys
{
    /// <summary>By the engine's names, in the order they are offered.</summary>
    public static IReadOnlyList<string> All { get; } = ["RightShift", "RightCtrl", "RightAlt", "CapsLock", "Pause", "F8", "F9", "F10"];

    public static bool IsOne(string key) => All.Contains(key);

    /// <summary>For the user: "Right Shift".</summary>
    public static string NameOf(string key) => Words().Replace(key, " ");

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex Words();
}
