using System.Globalization;
using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Try;

/// <summary>What to try, from the command line.</summary>
public sealed record TryRequest
{
    public required IntentAction Action { get; init; }
    public string? Name { get; init; }
    public string? ControlType { get; init; }
    public string? App { get; init; }
    public string? State { get; init; }
    public string? Text { get; init; }
    public string? Direction { get; init; }
    public int? Amount { get; init; }
    public string? Scope { get; init; }
    public string? Mode { get; init; }
    public double Confidence { get; init; } = 0.95;
    public double DelaySeconds { get; init; } = 3;
    public bool Confirm { get; init; }
}

/// <summary>Parses the command line and builds the intent a spoken command would give.</summary>
public static class TryArgs
{
    public const string Usage = """
        Usage: dotnet run --project src/Assistant.Act.Try -- <action> [words] [options]

        <action> is an intent action's wire name. [words] mean, by action:
          open_app, switch_app      the app            open_app notepad
          type_text                 the text           type_text "hello world"
          scroll                    up or down         scroll down --amount 3
          focus                     next, previous or a control name
          select                    the scope          select all
          set_mode                  the mode           set_mode dictation
          anything else             the control name   toggle Bold --state on

        Options:
          --state on|off     toggle: the state wanted (default: flip)
          --conf <0..1>      intent confidence (default 0.95; below 0.85 Block 9 asks first)
          --confirm          say yes when Block 9 asks
          --delay <s>        seconds to bring the window to the front first (default 3)
          --type <type>      the control's UIA control type, for example Button (default: any)
          --app <app>        the target's app (open_app / switch_app: the app)
          --direction <d>    scroll up|down, focus next|previous
          --amount <n>       scroll lines (default 1)
          --scope <s>        select scope (only all is supported)

        Prints the action.result JSON on stdout; notes and the log path go to stderr.
        """;

    public static TryRequest Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) throw new ArgumentException("No action given.");
        if (!ContractEnum.TryParse<IntentAction>(args[0], out var action))
        {
            throw new ArgumentException($"Unknown action '{args[0]}'. Use a wire name such as toggle, open_app or type_text.");
        }

        var words = new List<string>();
        var request = new TryRequest { Action = action };
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                words.Add(arg);
                continue;
            }
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{arg} needs a value.");
            request = arg switch
            {
                "--state" => request with { State = Value().ToLowerInvariant() },
                "--conf" => request with { Confidence = Number(arg, Value(), 0, 1) },
                "--delay" => request with { DelaySeconds = Number(arg, Value(), 0, 60) },
                "--confirm" => request with { Confirm = true },
                "--type" => request with { ControlType = Value() },
                "--app" => request with { App = Value() },
                "--direction" => request with { Direction = Value().ToLowerInvariant() },
                "--amount" => request with { Amount = (int)Number(arg, Value(), 1, 50) },
                "--scope" => request with { Scope = Value().ToLowerInvariant() },
                _ => throw new ArgumentException($"Unknown option {arg}."),
            };
        }

        var said = words.Count == 0 ? null : string.Join(' ', words);
        return action switch
        {
            IntentAction.OpenApp or IntentAction.SwitchApp => request with { App = request.App ?? said },
            IntentAction.TypeText => request with { Text = said ?? "" },
            IntentAction.Scroll => request with { Direction = request.Direction ?? said?.ToLowerInvariant() },
            IntentAction.Focus when said?.ToLowerInvariant() is "next" or "previous" => request with { Direction = said.ToLowerInvariant() },
            IntentAction.Select => request with { Scope = request.Scope ?? said?.ToLowerInvariant() },
            IntentAction.SetMode => request with { Mode = said?.ToLowerInvariant() },
            _ => request with { Name = said },
        };
    }

    /// <summary>
    /// The intent: snapshot_id -1 (there is no screen snapshot, so the focus_changed check is
    /// skipped and the target is found by name). type_text is dictation, ask_user clarify.
    /// </summary>
    public static Intent Intent(TryRequest request, IClock clock)
    {
        var args = new JsonObject();
        void Put(string key, JsonNode? value)
        {
            if (value is not null) args[key] = value;
        }
        Put("state", request.State);
        Put("text", request.Text);
        Put("direction", request.Direction);
        Put("amount", request.Amount);
        Put("scope", request.Scope);
        Put("mode", request.Mode);
        if (request.Action is IntentAction.OpenApp or IntentAction.SwitchApp) Put("app", request.App);

        var target = request.Name is { Length: > 0 } name
            ? new IntentTarget(null, name, request.ControlType ?? "", request.App ?? "")
            : null;
        var now = clock.NowMs;
        return new Intent
        {
            TMs = now,
            IntentId = 1,
            UtteranceId = 1,
            SnapshotId = -1,
            Source = IntentSource.Speech,
            Kind = request.Action switch
            {
                IntentAction.TypeText => IntentKind.Dictation,
                IntentAction.AskUser => IntentKind.Clarify,
                _ => IntentKind.Command,
            },
            Action = request.Action,
            Target = target,
            Args = args,
            Confidence = request.Confidence,
            TStartMs = now,
            TEndMs = now,
        };
    }

    private static double Number(string option, string text, double min, double max) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : throw new ArgumentException($"{option} needs a number from {min} to {max}, not '{text}'.");
}

/// <summary>No screen model: snapshot 0, nothing known about the focused app or field.</summary>
public sealed class NoScreen(IClock clock) : IScreenModel
{
    public ScreenSnapshot Current { get; } = new()
    {
        TMs = clock.NowMs,
        SnapshotId = 0,
        FocusedApp = new FocusedApp("", "", ""),
        FocusedField = null,
        ListState = ListState.None,
        Controls = [],
    };
}
