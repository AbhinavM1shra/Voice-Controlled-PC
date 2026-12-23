using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Assistant.App.Engine;

/// <summary>The keys that can be the talk key.</summary>
internal static partial class TalkKeys
{
    /// <summary>By the engine's names, in the order they are offered.</summary>
    public static IReadOnlyList<string> All { get; } = ["RightShift", "RightCtrl", "RightAlt", "CapsLock", "Pause", "F8", "F9", "F10"];

    /// <summary>
    /// The ones to choose from on this PC. Without Right Alt when a keyboard layout of the user types characters with it (AltGr),
    /// such as € in German or ₹ in English (India): as the talk key it would only talk.
    /// </summary>
    public static IReadOnlyList<string> Offered() => Offered(Layouts().Any(UsesAltGr));

    internal static IReadOnlyList<string> Offered(bool typesWithRightAlt) => typesWithRightAlt ? [.. All.Where(k => k != "RightAlt")] : All;

    public static bool IsOne(string key) => All.Contains(key);

    /// <summary>For the user: "Right Shift".</summary>
    public static string NameOf(string key) => Words().Replace(key, " ");

    private static nint[] Layouts()
    {
        var layouts = new nint[GetKeyboardLayoutList(0, null)];
        return layouts[..GetKeyboardLayoutList(layouts.Length, layouts)];
    }

    // Windows has no question for this, so each letter and sign is asked for the keys that type it.
    internal static bool UsesAltGr(nint layout)
    {
        const int CtrlAndAlt = 6;
        for (var c = ' '; c < 0x250; c++)
            if (Types(c)) return true;
        return Types('€') || Types('₹');

        bool Types(char c) => VkKeyScanEx(c, layout) is var keys && keys != -1 && ((keys >> 8) & 7) is CtrlAndAlt or CtrlAndAlt + 1;
    }

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int size, nint[]? layouts);

    [DllImport("user32.dll", EntryPoint = "VkKeyScanExW", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScanEx(char c, nint layout);

    /// <summary>As people say it: "Right Control".</summary>
    public static string SpokenNameOf(string key) => NameOf(key).Replace("Ctrl", "Control", StringComparison.Ordinal);

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex Words();
}
