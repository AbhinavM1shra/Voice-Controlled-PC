using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Act.Try;
using Assistant.Contracts;

// Try one Block 10 action on the real desktop: builds the intent, waits --delay seconds so you can
// bring the target window to the front, runs it through Block 9 (gate) and Block 10 (executor),
// and prints the action.result.
//   dotnet run --project src/Assistant.Act.Try -- toggle Bold --state on --conf 0.95 --delay 3

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(TryArgs.Usage);
    return 0;
}

TryRequest request;
try
{
    request = TryArgs.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(TryArgs.Usage);
    return 2;
}

var clock = new SystemClock();
var options = new ExecutorOptions();
using var windows = new WindowsPlatform();
using var executor = new Executor(new SafetyGate(new SafetyOptions { RiskWords = Assistant.Understand.UnderstandData.Load().Config.RiskWords }), HandlerSet.Create(windows.Platform), new NoScreen(clock), clock, options);
using var bus = new IntentBus(executor, clock); // Block 8: the one door to Block 9

// The first UI Automation call takes about a second: make it now, not inside the action's timing.
try
{
    windows.Platform.Tree.FocusedElement();
}
catch (ActException)
{
}

if (request.DelaySeconds > 0)
{
    Console.Error.WriteLine($"Bring the window to the front: {ContractEnum.ToWire(request.Action)} runs in {request.DelaySeconds:0.#} s.");
    await Task.Delay(TimeSpan.FromSeconds(request.DelaySeconds));
}

var result = await bus.Publish(TryArgs.Intent(request, clock));
Print(result);
if (result.Status == ActionStatus.NeedsConfirm)
{
    if (request.Confirm && await bus.Confirm() is { } confirmed)
    {
        Console.Error.WriteLine("--confirm: the user said yes.");
        result = confirmed;
        Print(result);
    }
    else
    {
        Console.Error.WriteLine("Block 9 asks first below confidence 0.85: add --confirm to say yes.");
    }
}
PrintNotes(options.LogPath);
return result.Status is ActionStatus.Done or ActionStatus.Already or ActionStatus.NeedsConfirm ? 0 : 1;

static void Print(ActionResult result) => Console.WriteLine(ContractJson.Serialize(result, indented: true));

// The executor's notes (why it chose what it did) are in the log, not in action.result.
static void PrintNotes(string? logPath)
{
    if (logPath is null || !File.Exists(logPath)) return;
    var last = File.ReadLines(logPath).LastOrDefault(l => l.Length > 0);
    if (last is not null && JsonNode.Parse(last)?["notes"] is JsonArray notes)
    {
        foreach (var note in notes) Console.Error.WriteLine($"  note: {note}");
    }
    Console.Error.WriteLine($"Logged to {logPath}");
}
