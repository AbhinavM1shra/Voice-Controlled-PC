using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Live;
using Assistant.Understand;
using Assistant.Understand.Assist;

// Part 2 (Blocks 5, 6, 6b, 7) and Blocks 9 + 10 on the real desktop. Type what you would say;
// the foreground window is read with UI Automation (a stand-in for Part 3), Part 2 makes the
// mode.decision and intent, Block 9 gates it and Block 10 acts. Every message is printed.
//   dotnet run --project src/Assistant.Live -- --app notepad

const string Usage = """
    Usage: dotnet run --project src/Assistant.Live -- [--app <app>] [--delay <s>] [--no-act] [--pretty]

      --app <app>   bring this app to the front before each utterance, and the console back after
                    (notepad, word, or any window title). Without it: switch windows yourself
                    during the delay.
      --delay <s>   seconds to switch windows before the screen is read (default 3)
      --no-act      stop after Part 2: show the intent, do nothing
      --pretty      indented JSON

    Type what you would say:  text | confidence | activation | profile
      toggle bold                     hello world this is a test
      open notepad                    toggle bolt | 0.9     (sounds like Bold: 0.765, so Block 9
                                                             asks first: answer yes or no)
    Meta: :screen (what Part 2 sees), :app <app>|off, :delay <s>, :act on|off, :help, :quit
    """;

LiveOptions options;
try
{
    options = LiveOptions.Parse(args);
}
catch (Exception e) when (e is ArgumentException or FormatException)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

var clock = new SystemClock();
var data = UnderstandData.Load();
var assist = LanguageAssist.Create(data.Config.Slm);
using var windows = new WindowsPlatform();
var screen = new LiveScreenModel(windows, clock);
using var executor = new Executor(new SafetyGate(new SafetyOptions { RiskWords = data.Config.RiskWords }), HandlerSet.Create(windows.Platform), screen, clock);
// Block 8: the session publishes on the bus, which alone hands intents to Blocks 9 + 10; Part 2's ids come from it.
using var bus = new IntentBus(executor, clock);
var pipeline = new UnderstandPipeline(data, clock, new Sequence(bus.NextId), assist: assist);
pipeline.Escalation.Log += message => Console.WriteLine($"  (6b: {message})");
var session = new LiveSession(options, pipeline, screen, bus, windows, clock);
session.Watch();

var interactive = !Console.IsInputRedirected;
Console.WriteLine("Part 2 + Blocks 9 and 10, live. Type what you would say, or :help.");
Console.WriteLine(options.App is { } target
    ? $"Before each line {target} is brought to the front."
    : $"After each line you have {options.DelaySeconds:0.#} s to switch to the window to act on.");
if (!options.Act) Console.WriteLine("--no-act: Part 2 only, nothing is done.");

while (true)
{
    if (interactive) Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null) break;
    line = line.Trim().TrimStart('﻿');
    if (line.Length == 0 || line.StartsWith('#')) continue;
    if (!interactive) Console.WriteLine($"> {line}");
    try
    {
        if (!line.StartsWith(':'))
        {
            await session.SayAsync(line);
            continue;
        }
        var parts = line[1..].Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        switch (parts.FirstOrDefault()?.ToLowerInvariant())
        {
            case "quit" or "exit" or "q":
                return 0;
            case "screen":
                await session.ShowScreenAsync();
                break;
            case "app":
                session.Options = session.Options with { App = arg is "" or "off" ? null : arg };
                Console.WriteLine(session.Options.App is null ? "  (no app: switch windows during the delay)" : $"  (before each line: {session.Options.App} to the front)");
                break;
            case "delay":
                session.Options = session.Options with { DelaySeconds = SpeechLine.Number(arg, "delay", 0, 60) };
                break;
            case "act":
                session.Options = session.Options with { Act = arg != "off" };
                Console.WriteLine(session.Options.Act ? "  (acting)" : "  (Part 2 only)");
                break;
            default:
                Console.WriteLine(Usage);
                break;
        }
    }
    catch (Exception e) when (e is FormatException or ArgumentException or ActException)
    {
        Console.WriteLine($"  ! {e.Message}");
    }
}
return 0;
