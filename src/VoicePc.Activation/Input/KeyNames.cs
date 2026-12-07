using System.Globalization;

namespace VoicePc.Activation.Input;

/// <summary>Names for talk-key candidates, mapped to Windows virtual-key codes as low-level hooks report them.</summary>
public static class KeyNames
{
    public const int RightShift = 0xA1;
    public const int LeftShift = 0xA0;
    public const int RightCtrl = 0xA3;
    public const int RightAlt = 0xA5;
    public const int CapsLock = 0x14;

    // First name per code is the one Describe returns.
    private static readonly Dictionary<string, int> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RightShift"] = RightShift,
        ["RShift"] = RightShift,
        ["LeftShift"] = LeftShift,
        ["LShift"] = LeftShift,
        ["RightCtrl"] = RightCtrl,
        ["RCtrl"] = RightCtrl,
        ["RightControl"] = RightCtrl,
        ["RightAlt"] = RightAlt,
        ["RAlt"] = RightAlt,
        ["AltGr"] = RightAlt,
        ["LeftCtrl"] = 0xA2,
        ["LeftAlt"] = 0xA4,
        ["CapsLock"] = CapsLock,
        ["ScrollLock"] = 0x91,
        ["Pause"] = 0x13,
        ["Insert"] = 0x2D,
        ["Apps"] = 0x5D,
        ["Menu"] = 0x5D,
        ["ContextMenu"] = 0x5D,
        ["Backquote"] = 0xC0,
        ["Grave"] = 0xC0,
        ["NumpadPlus"] = 0x6B,
        ["NumpadMinus"] = 0x6D,
        ["Numpad0"] = 0x60,
        ["Space"] = 0x20,
    };

    /// <summary>Parses a key name ("RightShift", "F9", "CapsLock") or a hex code ("0xA1").</summary>
    public static int Parse(string name)
    {
        if (TryParse(name, out int vk))
        {
            return vk;
        }
        throw new ArgumentException(
            $"Unknown key '{name}'. Use one of {string.Join(", ", Known.Keys.Distinct())}, F1–F24, or a hex virtual-key code like 0xA1.",
            nameof(name));
    }

    public static bool TryParse(string name, out int virtualKey)
    {
        name = name.Trim();
        if (Known.TryGetValue(name, out virtualKey))
        {
            return true;
        }
        if (name.Length is 2 or 3 && (name[0] == 'F' || name[0] == 'f')
            && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 24)
        {
            virtualKey = 0x70 + n - 1;
            return true;
        }
        if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out virtualKey)
            && virtualKey is > 0 and < 0xFF)
        {
            return true;
        }
        virtualKey = 0;
        return false;
    }

    /// <summary>A readable name for a virtual-key code.</summary>
    public static string Describe(int virtualKey)
    {
        if (virtualKey is >= 0x70 and <= 0x87)
        {
            return $"F{virtualKey - 0x70 + 1}";
        }
        foreach (var (name, vk) in Known)
        {
            if (vk == virtualKey)
            {
                return name;
            }
        }
        return $"0x{virtualKey:X2}";
    }

    /// <summary>Shift, either side (low-level hooks report the sided codes; injected input may use the generic one).</summary>
    public static bool IsShift(int virtualKey) => virtualKey is 0x10 or LeftShift or RightShift;

    /// <summary>Shift, Ctrl, Alt or Windows key, either side.</summary>
    public static bool IsModifier(int virtualKey) => virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    /// <summary>
    /// How to press the talk key "with Shift" (Layer 4: force typing). When the talk key is itself a
    /// Shift key, the escape is the other Shift.
    /// </summary>
    public static string WithShift(int talkKey) => talkKey switch
    {
        RightShift => $"{Describe(LeftShift)}+{Describe(RightShift)}",
        LeftShift => $"{Describe(RightShift)}+{Describe(LeftShift)}",
        _ => $"Shift+{Describe(talkKey)}",
    };
}
