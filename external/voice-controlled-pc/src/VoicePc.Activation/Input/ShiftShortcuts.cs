namespace VoicePc.Activation.Input;

/// <summary>
/// The Windows accessibility shortcuts a Shift talk key would set off: Sticky Keys (Shift pressed five
/// times) and Filter Keys (Right Shift held for eight seconds; a dictation hold easily lasts that long).
/// Windows runs its accessibility key handling ahead of the normal key processing, so swallowing the
/// key in the hook is not relied on to stop them. Instead the talk-key hook pauses these two shortcuts
/// while it runs and puts them back afterwards, as Microsoft's guidance for games does. This class is
/// the flag arithmetic; the Windows calls live in VoicePc.Platform.Windows.
/// </summary>
public static class ShiftShortcuts
{
    // STICKYKEYS.dwFlags and FILTERKEYS.dwFlags (winuser.h) use the same values for these bits.
    /// <summary>SKF_STICKYKEYSON / FKF_FILTERKEYSON: the feature itself is on.</summary>
    public const uint FeatureOn = 0x00000001;

    /// <summary>SKF_HOTKEYACTIVE / FKF_HOTKEYACTIVE: the keyboard shortcut works.</summary>
    public const uint HotkeyActive = 0x00000004;

    /// <summary>SKF_CONFIRMHOTKEY / FKF_CONFIRMHOTKEY: the shortcut asks for confirmation (the pop-up).</summary>
    public const uint ConfirmHotkey = 0x00000008;

    private const uint ShortcutBits = HotkeyActive | ConfirmHotkey;

    /// <summary>Which shortcuts holding or repeatedly pressing this talk key can set off.</summary>
    public static (bool StickyKeys, bool FilterKeys) SetOffBy(int talkKey) => talkKey switch
    {
        KeyNames.RightShift => (true, true),
        KeyNames.LeftShift or 0x10 => (true, false),
        _ => (false, false),
    };

    /// <summary>
    /// Flags with the shortcut paused. Unchanged when the feature itself is on, since someone is using
    /// it (Microsoft's guidance leaves it alone too).
    /// </summary>
    public static uint Paused(uint flags) => (flags & FeatureOn) != 0 ? flags : flags & ~ShortcutBits;

    /// <summary>
    /// Flags with the shortcut bits of <paramref name="original"/> put back, keeping any other change
    /// made in the meantime.
    /// </summary>
    public static uint Restored(uint current, uint original) => current | (original & ShortcutBits);
}
