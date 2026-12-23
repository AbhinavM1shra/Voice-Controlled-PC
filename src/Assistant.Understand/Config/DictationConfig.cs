namespace Assistant.Understand.Config;

/// <summary>
/// understand.yaml dictation: (20 Dec 2026): how dictation is recorded and put into apps. The ideas come
/// from Hex (open-source dictation app, MIT licence), written anew for this pipeline. Every one
/// has a switch, and the section may be left out (these defaults).
/// </summary>
public sealed record DictationConfig
{
    /// <summary>The user has turned dictation off in the app (Features): nothing is typed by voice. Not in understand.yaml.</summary>
    public bool IsOff { get; init; }

    /// <summary>Silence around the talk key's release that ends listening (150: as before 20 Dec 2026).</summary>
    public int ReleasePadMs { get; init; } = 100;

    /// <summary>Long text goes in through the clipboard (which is put back) instead of key by key.</summary>
    public bool Paste { get; init; } = true;

    /// <summary>Text longer than this many characters is pasted.</summary>
    public int PasteOverChars { get; init; } = 40;

    /// <summary>Processes where every dictation is pasted, however short.</summary>
    public IReadOnlySet<string> PasteAlwaysIn { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Processes where nothing is pasted.</summary>
    public IReadOnlySet<string> PasteNeverIn { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mintty" };

    /// <summary>Never typed at the desktop or the taskbar: the words go on the clipboard instead, and the bar says so.</summary>
    public bool CheckTarget { get; init; } = true;

    /// <summary>Another window came in front while the user spoke: the one they spoke at is brought back first.</summary>
    public bool ReturnToApp { get; init; } = true;

    /// <summary>Processes where Enter is pressed after a dictation ("slack"): empty, so off.</summary>
    public IReadOnlySet<string> PressEnterIn { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Said at the end of hands-free speech, these end hands-free listening and are not typed; empty: off.</summary>
    public IReadOnlyList<string> StopPhrases { get; init; } = ["stop dictation"];

    /// <summary>What happens to other apps' sound while the user speaks.</summary>
    public QuietAudio QuietAudio { get; init; } = QuietAudio.Duck;

    /// <summary>With duck: other apps' volume while the user speaks, as a share of what it was.</summary>
    public double DuckTo { get; init; } = 0.2;

    /// <summary>Music and videos are paused while the user speaks, and started again after.</summary>
    public bool PauseMedia { get; init; }

    /// <summary>The PC does not go to sleep while the user speaks.</summary>
    public bool KeepAwake { get; init; } = true;

    /// <summary>Cancelling a long recording asks for a second press.</summary>
    public bool ConfirmCancel { get; init; } = true;

    public int ConfirmCancelAfterS { get; init; } = 15;

    public int ConfirmCancelWithinS { get; init; } = 3;

    /// <summary>How many of the last dictations are kept for "type that again" (0: none).</summary>
    public int History { get; init; } = 20;

    /// <summary>The history is also written to a file only this user can read, under %LOCALAPPDATA%\VoiceAccess.</summary>
    public bool HistoryOnDisk { get; init; }

    public int HistoryDays { get; init; } = 7;

    /// <summary>The shortcut that types the last dictation again ("" for none).</summary>
    public string TypeLastKey { get; init; } = "ctrl+alt+v";

    /// <summary>A word the user corrects the same way twice becomes vocabulary.</summary>
    public bool LearnCorrections { get; init; } = true;

    /// <summary>Finished stretches of a long utterance are decoded while the user is still speaking.</summary>
    public bool DecodeWhileSpeaking { get; init; }
}

/// <summary>understand.yaml dictation.quiet_audio.</summary>
public enum QuietAudio { Off, Duck, Mute }

/// <summary>understand.yaml dictation, as written.</summary>
public sealed class DictationYaml
{
    public int? ReleasePadMs { get; set; }
    public bool? Paste { get; set; }
    public int? PasteOverChars { get; set; }
    public List<string>? PasteAlwaysIn { get; set; }
    public List<string>? PasteNeverIn { get; set; }
    public bool? CheckTarget { get; set; }
    public bool? ReturnToApp { get; set; }
    public List<string>? PressEnterIn { get; set; }
    public List<string>? StopPhrases { get; set; }
    public string? QuietAudio { get; set; }
    public double? DuckTo { get; set; }
    public bool? PauseMedia { get; set; }
    public bool? KeepAwake { get; set; }
    public bool? ConfirmCancel { get; set; }
    public int? ConfirmCancelAfterS { get; set; }
    public int? ConfirmCancelWithinS { get; set; }
    public int? History { get; set; }
    public bool? HistoryOnDisk { get; set; }
    public int? HistoryDays { get; set; }
    public string? TypeLastKey { get; set; }
    public bool? LearnCorrections { get; set; }
    public bool? DecodeWhileSpeaking { get; set; }

    internal static DictationConfig ToConfig(DictationYaml? y)
    {
        var d = new DictationConfig();
        if (y is null) return d;
        static int Range(int? value, int fallback, int min, int max, string name) =>
            value is null ? fallback : value >= min && value <= max ? value.Value : throw new InvalidDataException($"dictation.{name} must be {min} to {max}.");
        static IReadOnlySet<string> Processes(List<string>? names, IReadOnlySet<string> fallback) =>
            names is null ? fallback : names.Select(Process).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new DictationConfig
        {
            ReleasePadMs = Range(y.ReleasePadMs, d.ReleasePadMs, 60, 300, "release_pad_ms"),
            Paste = y.Paste ?? d.Paste,
            PasteOverChars = Range(y.PasteOverChars, d.PasteOverChars, 0, 10_000, "paste_over_chars"),
            PasteAlwaysIn = Processes(y.PasteAlwaysIn, d.PasteAlwaysIn),
            PasteNeverIn = Processes(y.PasteNeverIn, d.PasteNeverIn),
            CheckTarget = y.CheckTarget ?? d.CheckTarget,
            ReturnToApp = y.ReturnToApp ?? d.ReturnToApp,
            PressEnterIn = Processes(y.PressEnterIn, d.PressEnterIn),
            StopPhrases = y.StopPhrases ?? d.StopPhrases,
            QuietAudio = y.QuietAudio?.Trim().ToLowerInvariant() switch
            {
                null => d.QuietAudio,
                "off" or "false" => Config.QuietAudio.Off, // YAML reads a bare off as text here, but accept both
                "duck" => Config.QuietAudio.Duck,
                "mute" => Config.QuietAudio.Mute,
                var other => throw new InvalidDataException($"dictation.quiet_audio: '{other}' is not off, duck or mute."),
            },
            DuckTo = y.DuckTo is null ? d.DuckTo : y.DuckTo is >= 0 and <= 1 ? y.DuckTo.Value : throw new InvalidDataException("dictation.duck_to must be 0 to 1."),
            PauseMedia = y.PauseMedia ?? d.PauseMedia,
            KeepAwake = y.KeepAwake ?? d.KeepAwake,
            ConfirmCancel = y.ConfirmCancel ?? d.ConfirmCancel,
            ConfirmCancelAfterS = Range(y.ConfirmCancelAfterS, d.ConfirmCancelAfterS, 1, 600, "confirm_cancel_after_s"),
            ConfirmCancelWithinS = Range(y.ConfirmCancelWithinS, d.ConfirmCancelWithinS, 1, 30, "confirm_cancel_within_s"),
            History = Range(y.History, d.History, 0, 200, "history"),
            HistoryOnDisk = y.HistoryOnDisk ?? d.HistoryOnDisk,
            HistoryDays = Range(y.HistoryDays, d.HistoryDays, 1, 365, "history_days"),
            TypeLastKey = y.TypeLastKey?.Trim().ToLowerInvariant() ?? d.TypeLastKey,
            LearnCorrections = y.LearnCorrections ?? d.LearnCorrections,
            DecodeWhileSpeaking = y.DecodeWhileSpeaking ?? d.DecodeWhileSpeaking,
        };
    }

    /// <summary>"Slack.exe" and "slack" are the same process.</summary>
    internal static string Process(string name)
    {
        var n = name.Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }
}
