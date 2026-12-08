using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using VoicePc.Execution;
using VoicePc.Feedback;

namespace VoicePc.Bar;

/// <summary>Icon glyphs from Segoe Fluent Icons (Windows 11), with the same code points in Segoe MDL2 Assets (Windows 10).</summary>
internal static class Glyph
{
    public const string Mic = "";
    public const string Moon = "";
    public const string MicOff = "\uEC54"; // Segoe Fluent Icons / MDL2 "MicOff"
    public const string Warning = "";
    public const string Error = "";
    public const string Info = "";
    public const string Help = "";
    public const string History = "";
    public const string Pin = "";
    public const string Unpin = "";
    public const string Close = "";
    public const string Stop = "";
    public const string Check = "";
    public const string Cancel = "";
    public const string Play = "";
    public const string Sync = "";
    public const string Keyboard = "";
    public const string View = "";
}

/// <summary>
/// Colours and fonts, following the Windows app theme (light or dark) and high contrast, as Voice
/// Access does. Recreated when the user changes the theme; the bar rebuilds itself with the new one.
/// </summary>
internal sealed class Theme
{
    public required bool IsDark { get; init; }
    public required bool IsHighContrast { get; init; }
    public required Brush Background { get; init; }
    public required Brush Panel { get; init; }
    public required Brush Border { get; init; }
    public required Brush Subtle { get; init; }
    public required Brush Hover { get; init; }
    public required Brush Selected { get; init; }
    public required Brush Text { get; init; }
    public required Brush TextSecondary { get; init; }
    public required Brush TextTertiary { get; init; }
    public required Brush Accent { get; init; }
    public required Brush OnAccent { get; init; }
    public required Brush AccentText { get; init; }
    public required Brush ChipBackground { get; init; }
    public required Brush ChipText { get; init; }
    public required Brush Success { get; init; }
    public required Brush Error { get; init; }
    public required Brush ErrorFill { get; init; }
    public required Brush Warning { get; init; }
    public required Brush CommandTint { get; init; }
    public required Brush DictationTint { get; init; }
    public required Brush SpellingTint { get; init; }
    public required Brush SleepTint { get; init; }

    public FontFamily Font { get; } = new("Segoe UI Variable Text, Segoe UI");
    public FontFamily Icons { get; } = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public FontFamily Mono { get; } = new("Cascadia Mono, Consolas");

    public Brush ModeTint(RecognitionMode mode) => mode switch
    {
        RecognitionMode.Command => CommandTint,
        RecognitionMode.Dictation => DictationTint,
        RecognitionMode.Spelling => SpellingTint,
        _ => SleepTint,
    };

    public Brush NoticeBrush(NoticeKind kind) => kind switch
    {
        NoticeKind.Error => Error,
        NoticeKind.Warning => Warning,
        NoticeKind.Question => AccentText,
        _ => TextSecondary,
    };

    public static Theme Detect()
    {
        if (SystemParameters.HighContrast)
        {
            return HighContrast();
        }
        bool light = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                light = value != 0;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return light ? Light() : Dark();
    }

    private static Theme Dark() => new()
    {
        IsDark = true,
        IsHighContrast = false,
        Background = B("#FF1F1F1F"),
        Panel = B("#FF2B2B2B"),
        Border = B("#FF3D3D3D"),
        Subtle = B("#FF383838"),
        Hover = B("#FF3A3A3A"),
        Selected = B("#FF474A4F"),
        Text = B("#FFFFFFFF"),
        TextSecondary = B("#FFC8C8C8"),
        TextTertiary = B("#FF8A8A8A"),
        Accent = B("#FF60CDFF"),
        OnAccent = B("#FF000000"),
        AccentText = B("#FF60CDFF"),
        ChipBackground = B("#3360CDFF"),
        ChipText = B("#FFB8E8FF"),
        Success = B("#FF6CCB5F"),
        Error = B("#FFFF99A4"),
        ErrorFill = B("#FFFF99A4"),
        Warning = B("#FFFCE100"),
        CommandTint = B("#3360CDFF"),
        DictationTint = B("#336CCB5F"),
        SpellingTint = B("#33C4A0FF"),
        SleepTint = B("#338A8A8A"),
    };

    private static Theme Light() => new()
    {
        IsDark = false,
        IsHighContrast = false,
        Background = B("#FFF3F3F3"),
        Panel = B("#FFFBFBFB"),
        Border = B("#FFDDDDDD"),
        Subtle = B("#FFE4E4E4"),
        Hover = B("#FFE9E9E9"),
        Selected = B("#FFD9D9D9"),
        Text = B("#FF1B1B1B"),
        TextSecondary = B("#FF5C5C5C"),
        TextTertiary = B("#FF8E8E8E"),
        Accent = B("#FF005FB8"),
        OnAccent = B("#FFFFFFFF"),
        AccentText = B("#FF005FB8"),
        ChipBackground = B("#1F005FB8"),
        ChipText = B("#FF003E7A"),
        Success = B("#FF0F7B0F"),
        Error = B("#FFC42B1C"),
        ErrorFill = B("#FFC42B1C"),
        Warning = B("#FF9D5D00"),
        CommandTint = B("#1F005FB8"),
        DictationTint = B("#240F7B0F"),
        SpellingTint = B("#246B2FBA"),
        SleepTint = B("#248E8E8E"),
    };

    private static Theme HighContrast() => new()
    {
        IsDark = false,
        IsHighContrast = true,
        Background = SystemColors.WindowBrush,
        Panel = SystemColors.WindowBrush,
        Border = SystemColors.WindowTextBrush,
        Subtle = SystemColors.WindowBrush,
        Hover = SystemColors.HighlightBrush,
        Selected = SystemColors.HighlightBrush,
        Text = SystemColors.WindowTextBrush,
        TextSecondary = SystemColors.WindowTextBrush,
        TextTertiary = SystemColors.GrayTextBrush,
        Accent = SystemColors.HighlightBrush,
        OnAccent = SystemColors.HighlightTextBrush,
        AccentText = SystemColors.HotTrackBrush,
        ChipBackground = SystemColors.HighlightBrush,
        ChipText = SystemColors.HighlightTextBrush,
        Success = SystemColors.WindowTextBrush,
        Error = SystemColors.WindowTextBrush,
        ErrorFill = SystemColors.HighlightBrush,
        Warning = SystemColors.WindowTextBrush,
        CommandTint = SystemColors.WindowBrush,
        DictationTint = SystemColors.WindowBrush,
        SpellingTint = SystemColors.WindowBrush,
        SleepTint = SystemColors.WindowBrush,
    };

    private static SolidColorBrush B(string argb)
    {
        uint v = uint.Parse(argb.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var brush = new SolidColorBrush(Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v));
        brush.Freeze();
        return brush;
    }
}
