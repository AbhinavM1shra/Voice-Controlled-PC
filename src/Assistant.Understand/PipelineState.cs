using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand;

/// <summary>
/// The little state Part 2 owns between utterances: sleep/spelling mode, per-app dictation
/// style overrides ("verbatim mode"), and the numbered-list item counter. These are assistant
/// settings, so Part 2 applies them as soon as it emits the command.
/// </summary>
public sealed class PipelineState
{
    public RouterMode Mode { get; set; } = RouterMode.Normal;

    /// <summary>Dictation style chosen by voice, keyed by focused process.</summary>
    public Dictionary<string, DictationStyle> StyleOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Item number of the current numbered list (0 when not in one).</summary>
    public int ListItem { get; set; }

    internal void Apply(Intent intent, ScreenSnapshot screen)
    {
        if (intent.Kind != IntentKind.Command) return;
        switch (intent.Action)
        {
            case IntentAction.PauseListening:
                Mode = RouterMode.Sleep;
                break;
            case IntentAction.SetMode:
                if (intent.Args["mode"]?.GetValue<string>() is { } mode)
                {
                    Mode = mode == "spelling" ? RouterMode.Spelling : RouterMode.Normal;
                }
                if (intent.Args["dictation_style"]?.GetValue<string>() is { } style)
                {
                    StyleOverrides[screen.FocusedApp.Process] = ContractEnum.Parse<DictationStyle>(style);
                }
                break;
        }
    }
}
