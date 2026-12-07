using System.Diagnostics;
using System.Globalization;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Live;

/// <summary>Command-line options.</summary>
public sealed record LiveOptions
{
    /// <summary>Bring this app to the front before each utterance (and the console back after). Null: wait <see cref="DelaySeconds"/>.</summary>
    public string? App { get; init; }
    public double DelaySeconds { get; init; } = 3;
    /// <summary>False: stop after Part 2 (show the intent, act on nothing).</summary>
    public bool Act { get; init; } = true;
    public bool Pretty { get; init; }

    public static LiveOptions Parse(IReadOnlyList<string> args)
    {
        var options = new LiveOptions();
        for (var i = 0; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            options = args[i] switch
            {
                "--app" => options with { App = Value() },
                "--delay" => options with { DelaySeconds = SpeechLine.Number(Value(), "--delay", 0, 60) },
                "--no-act" => options with { Act = false },
                "--pretty" => options with { Pretty = true },
                _ => throw new ArgumentException($"Unknown option {args[i]}."),
            };
        }
        return options;
    }
}

/// <summary>A typed line as Part 1 would hand it over: "text | confidence | activation | profile".</summary>
public static class SpeechLine
{
    public static SpeechResult Parse(string line, int utteranceId, long tMs)
    {
        var parts = line.Split('|', StringSplitOptions.TrimEntries);
        var text = parts[0];
        if (text.Length == 0) throw new FormatException("Nothing to say.");
        var confidence = parts.Length > 1 && parts[1].Length > 0 ? Number(parts[1], "confidence", 0, 1) : 0.95;
        var activation = Activation.PushToTalk;
        var profile = Profile.Default;
        foreach (var flag in parts.Skip(2))
        {
            if (ContractEnum.TryParse<Activation>(flag, out var a)) activation = a;
            else if (ContractEnum.TryParse<Profile>(flag, out var p)) profile = p;
            else throw new FormatException($"Unknown flag '{flag}': an activation (push_to_talk, hands_free, wake_word, switch) or a profile (default, stammer).");
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, null)).ToList();
        return new SpeechResult
        {
            TMs = tMs,
            UtteranceId = utteranceId,
            Text = text,
            Confidence = confidence,
            Words = words,
            Activation = activation,
            EndReason = EndReason.KeyReleased,
            Profile = profile,
            AudioMs = 300 * words.Count,
            LatencyMs = 0,
            Model = "typed",
        };
    }

    public static double Number(string text, string what, double min, double max) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : throw new FormatException($"{what} must be a number from {min} to {max}, not '{text}'.");
}

/// <summary>
/// One typed utterance at a time: bring the target window forward, read it (live screen model),
/// run Part 2, run Blocks 9 + 10 through Block 8, print every message.
/// </summary>
public sealed class LiveSession(
    LiveOptions options, IUnderstandPipeline pipeline, LiveScreenModel screen, IntentBus bus, WindowsPlatform windows, IClock clock)
{
    private readonly nint _console = windows.Platform.Windows.Foreground();
    private int _utteranceId = 1;
    private int? _askedIntentId;

    public LiveOptions Options { get; set; } = options;

    /// <summary>Prints an expired question: the executor drops it on its own, outside any call.</summary>
    public void Watch() => bus.ResultPublished += result =>
    {
        if (result.IntentId == _askedIntentId && result.Status == ActionStatus.Dropped && result.Say is null)
        {
            _askedIntentId = null;
            Console.WriteLine("  (Block 9: no yes or no within 10 s: dropped)");
        }
    };

    public async Task SayAsync(string line)
    {
        if (bus.Pending is not null && line.ToLowerInvariant() is "yes" or "no")
        {
            await AnswerAsync(line.Equals("yes", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(false);
            return;
        }
        var speech = SpeechLine.Parse(line, _utteranceId, clock.NowMs);
        _utteranceId++;
        if (await ReadScreenAsync().ConfigureAwait(false) is not { } snapshot) return;

        var watch = Stopwatch.StartNew();
        var results = await pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        Console.WriteLine($"  Part 2 took {watch.ElapsedMilliseconds} ms");
        foreach (var (decision, intent) in results)
        {
            Print("mode.decision", decision);
            Print("intent", intent);
            if (intent is null || !Options.Act) continue;
            if (ActsOnForeground(intent.Action) && windows.Platform.Windows.Foreground() == _console)
            {
                Console.WriteLine($"  ! Not run: {ContractEnum.ToWire(intent.Action)} would act on this console. Switch windows during the delay, or use --app.");
                continue;
            }
            var result = await bus.Publish(intent).ConfigureAwait(false); // Block 8: the only way to Block 9
            Report(result);
        }
        ReturnToConsole();
    }

    /// <summary>Everything but opening or switching apps, stop and the internal actions acts on the window in front.</summary>
    private static bool ActsOnForeground(IntentAction action) =>
        action is not (IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop) && !InternalHandler.Actions.Contains(action);

    /// <summary>:screen: what Part 2 would see now.</summary>
    public async Task ShowScreenAsync()
    {
        if (await ReadScreenAsync().ConfigureAwait(false) is not { } snapshot) return;
        foreach (var c in snapshot.Controls.Take(40))
        {
            Console.WriteLine($"  {c.Id,-5} {c.ControlType,-12} {c.Name}  [{string.Join(", ", c.Patterns.Select(ContractEnum.ToWire))}]");
        }
        if (snapshot.Controls.Count > 40) Console.WriteLine($"  ... and {snapshot.Controls.Count - 40} more (nearest the focus first)");
        ReturnToConsole();
    }

    private async Task AnswerAsync(bool yes)
    {
        if (!yes)
        {
            if (await bus.Reject().ConfigureAwait(false) is { } rejected) Report(rejected);
            _askedIntentId = null;
            return;
        }
        // The pending intent acts on the window it was meant for: bring it back first.
        if (!await BringTargetAsync().ConfigureAwait(false)) return;
        if (await bus.Confirm().ConfigureAwait(false) is { } confirmed)
        {
            _askedIntentId = null;
            Report(confirmed);
        }
        else
        {
            Console.WriteLine("  (nothing is waiting for a yes any more)");
        }
        ReturnToConsole();
    }

    private async Task<ScreenSnapshot?> ReadScreenAsync()
    {
        if (!await BringTargetAsync().ConfigureAwait(false)) return null;
        var watch = Stopwatch.StartNew();
        var snapshot = screen.Capture();
        var field = snapshot.FocusedField is { } f ? $"field \"{f.Name}\" ({ContractEnum.ToWire(f.Kind)}{(f.IsPassword ? ", password" : "")})" : "no text field (command mode)";
        Console.WriteLine($"  screen: {snapshot.FocusedApp.Name} \"{snapshot.FocusedApp.WindowTitle}\", {field}, {snapshot.Controls.Count} controls, snapshot {snapshot.SnapshotId}, read in {watch.ElapsedMilliseconds} ms");
        return snapshot;
    }

    /// <summary>--app: bring that app to the front. Otherwise wait the delay so the user can.</summary>
    private async Task<bool> BringTargetAsync()
    {
        var w = windows.Platform.Windows;
        if (Options.App is { } app)
        {
            var (window, name) = SwitchAppHandler.FindWindow(w.TopLevelWindows(), app);
            if (window is null)
            {
                Console.WriteLine($"  (no {name} window is open: reading the window in front; \"open {app}\" opens it)");
                return true;
            }
            if (w.IsMinimized(window.Handle)) w.Restore(window.Handle);
            w.BringToFront(window.Handle);
            await Task.Delay(300).ConfigureAwait(false); // let it take the focus
            return true;
        }
        if (Options.DelaySeconds > 0)
        {
            Console.WriteLine($"  (switch to the window: reading it in {Options.DelaySeconds:0.#} s)");
            await Task.Delay(TimeSpan.FromSeconds(Options.DelaySeconds)).ConfigureAwait(false);
        }
        return true;
    }

    private void ReturnToConsole()
    {
        if (Options.App is not null && _console != 0) windows.Platform.Windows.BringToFront(_console);
    }

    private void Report(ActionResult result)
    {
        Print("action.result", result);
        var say = result.Say is { } s ? $"{s.Key} {s.Args.ToJsonString()}" : "(nothing)";
        Console.WriteLine($"  Block 11 would say: {say}");
        if (result.Status == ActionStatus.NeedsConfirm)
        {
            _askedIntentId = result.IntentId;
            Console.WriteLine("  Block 9 asks first: type yes or no within 10 s.");
        }
    }

    private void Print(string label, IContractMessage? message)
    {
        if (message is null)
        {
            Console.WriteLine($"-- {label}: (none)");
            return;
        }
        Console.WriteLine($"-- {label}");
        Console.WriteLine(ContractJson.Serialize(message, Options.Pretty));
    }
}
