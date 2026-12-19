using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>
/// One entry of formatting.yaml modes (20 Dec 2026; idea from Hex): how dictation is written in some
/// apps or on some websites. Where none fits, everything is as understand.yaml dictation_style says.
/// </summary>
/// <param name="Processes">Without ".exe", any case.</param>
/// <param name="Sites">Hosts ("mail.google.com"), each with the hosts below it.</param>
/// <param name="Style">Null: as dictation_style says for the app.</param>
/// <param name="FullStop">False: the full stop the recogniser or the cleaning put at the end is left out (a spoken "full stop" stays).</param>
/// <param name="Capital">False: the first word is not given a capital ("git status").</param>
public sealed record DictationMode(
    string Name, IReadOnlySet<string> Processes, IReadOnlyList<string> Sites, DictationStyle? Style, bool FullStop, bool Capital)
{
    /// <summary>The browsers whose page address is read, and only when a mode names a site.</summary>
    public static IReadOnlySet<string> Browsers { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi" };

    /// <summary>
    /// The mode for what is in front: a site first ("Gmail in Chrome"), then the app; null when none
    /// fits. <paramref name="site"/> is asked only in a browser.
    /// </summary>
    public static DictationMode? For(IReadOnlyList<DictationMode> modes, ScreenSnapshot screen, Func<ScreenSnapshot, string?>? site)
    {
        if (modes.Count == 0) return null;
        var process = DictationYaml.Process(screen.FocusedApp.Process);
        if (site is not null && Browsers.Contains(process) && modes.Any(m => m.Sites.Count > 0) && site(screen) is { Length: > 0 } host)
        {
            var found = modes.FirstOrDefault(m => m.Sites.Any(s => host.Equals(s, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase)));
            if (found is not null) return found;
        }
        return modes.FirstOrDefault(m => m.Processes.Contains(process));
    }

    /// <summary>The host of a page address, or null ("chrome://settings", a file, not an address).</summary>
    public static string? HostOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        // Some browsers leave the scheme out of what they show.
        var text = address.Contains("://", StringComparison.Ordinal) ? address : "https://" + address;
        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.') ? uri.Host.TrimEnd('.') : null;
    }

    /// <summary>The first word without its capital, unless the capital is the word's own ("API", "iPhone", "I").</summary>
    public static string Uncapitalise(string text)
    {
        var end = text.IndexOf(' ');
        var word = end < 0 ? text : text[..end];
        return word.Length > 1 && char.IsUpper(word[0]) && word.Skip(1).Any(char.IsLetter) && !word.Skip(1).Any(char.IsUpper) && !word.StartsWith("I'", StringComparison.Ordinal)
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;
    }
}
