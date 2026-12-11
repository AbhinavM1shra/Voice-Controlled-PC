using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;

// Block 6b probe: the 6b prompt's length in the model's own tokens, on real screens and on the
// harness's. For each app it brings the app's window to the front (starting the app if it is not
// running, and closing it again after), reads it as Assistant.Live does (LiveScreenModel), builds
// the menu with Part 2's own SlmPrompt, and asks the running model server for
// usage.prompt_tokens with a one-token answer, chat template included. The NPU compiles for a
// fixed prompt length (scripts/ovms-npu.ps1 -MaxPromptLen), which must be above the longest.
// Prints counts only: no control names, no words.
//   dotnet run --project src/Assistant.SlmProbe

const string Usage = """
    Usage: dotnet run --project src/Assistant.SlmProbe -- [options]

      --apps <list>      real apps to read, comma separated: notepad, word, edge (default: all three)
      --endpoint <url>   the model server (default: slm.ollama_endpoint when slm.runtime is ollama,
                         else slm.openvino_endpoint, in data/understand.yaml)
      --no-fake          leave out the harness's Outlook and Word screens
      --mode <m>         tool_calls or menu (default: slm.mode in data/understand.yaml). tool_calls counts
                         the tool-call prompt (functions included) with slm.tool_model
      --say <words>      tool_calls only: also ask the model for these words on each screen and print
                         the calls it makes and how long it took (actions and argument keys only)
    """;

// After the menu the live prompt has the recent commands and the words: at their longest here,
// three recent commands (PipelineState keeps three) and a long phrase.
const string LongTail =
    "RECENT COMMANDS: invoke Search or enter web address; scroll; focus Address and search bar\n" +
    "HEARD: \"could you please scroll down a little bit further on this page for me now\"\n";

string[] apps = ["notepad", "word", "edge"];
string? endpoint = null;
var fakes = true;
string? mode = null;
string? say = null;
try
{
    for (var i = 0; i < args.Length; i++)
    {
        string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
        switch (args[i])
        {
            case "--apps": apps = Value().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries); break;
            case "--endpoint": endpoint = Value(); break;
            case "--no-fake": fakes = false; break;
            case "--mode": mode = Value(); break;
            case "--say": say = Value(); break;
            default: throw new ArgumentException($"Unknown option {args[i]}.");
        }
    }
    if (mode is not (null or "tool_calls" or "menu")) throw new ArgumentException("--mode must be tool_calls or menu.");
    if (apps.FirstOrDefault(a => RealApp.Find(a) is null) is { } unknown) throw new ArgumentException($"Unknown app {unknown}.");
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

var data = UnderstandData.Load();
var config = data.Config.Slm;
var tools = SlmModes.UsesTools(mode ?? config.Mode);
var alias = tools ? config.ToolModel : config.Model;
var baseUrl = OpenAiCompatibleAssist.Ipv4(endpoint ?? (config.Runtime == SlmRuntimes.Ollama ? config.OllamaEndpoint : config.OpenVinoEndpoint))!.TrimEnd('/');
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
string model;
try
{
    var listed = await http.GetFromJsonAsync<JsonObject>($"{baseUrl}/models");
    var ids = listed?["data"]?.AsArray().Select(m => m?["id"]?.GetValue<string>()).OfType<string>().ToList() ?? [];
    model = OpenAiCompatibleAssist.PickModel(ids, alias)
        ?? throw new InvalidOperationException($"no model matching \"{alias}\" among {ids.Count} ({string.Join(", ", ids)})");
}
catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
{
    Console.Error.WriteLine($"No model server at {baseUrl}: {e.Message}. Start one first (scripts\\ovms-gpu.ps1).");
    return 1;
}

var prompt = new SlmPrompt(new ActionCatalog(data.Commands), config);
var toolSet = new SlmTools(new ActionCatalog(data.Commands), prompt, config);
var system = tools ? toolSet.System : prompt.System;
var clock = new SystemClock();
Console.WriteLine($"Block 6b prompt length ({(tools ? "tool_calls" : "menu")}), counted by {model} at {baseUrl}");
Console.WriteLine($"  {"screen",-14} {"field",-6} {"controls",8} {"menu",5} {"chars",6} {"prewarm",8} {"longest",8} {"read ms",8} {"warm ms",8}");

var longest = 0;
async Task Measure(string name, ScreenSnapshot snapshot)
{
    var menu = prompt.Menu(snapshot);
    var screenPart = tools ? toolSet.ScreenPart(snapshot) : prompt.ScreenPart(menu, snapshot);
    var functions = tools ? toolSet.Tools(snapshot) : null;
    var items = functions?.Count ?? menu.Count; // tool_calls: the functions offered; menu: the items
    // What Prewarm sends (the screen part alone: "read ms" is reading a screen the server has not
    // seen), then the longest live question on that screen ("warm ms": after prewarm).
    int prewarmTokens, fullTokens;
    long readMs, warmMs;
    try
    {
        (prewarmTokens, readMs) = await Count(screenPart, functions);
        (fullTokens, warmMs) = await Count(screenPart + LongTail, functions);
    }
    catch (HttpRequestException e)
    {
        // An NPU server refuses a prompt longer than it was compiled for (--max_prompt_len).
        Console.WriteLine($"  {name,-14} {snapshot.Controls.Count,15} {items,5}  refused by the server ({(int?)e.StatusCode})");
        return;
    }
    longest = Math.Max(longest, fullTokens);
    Console.WriteLine($"  {name,-14} {(snapshot.FocusedField is null ? "none" : "text"),-6} {snapshot.Controls.Count,8} {items,5} " +
                      $"{(system.Length + screenPart.Length + LongTail.Length),6} {prewarmTokens,8} {fullTokens,8} {readMs,8} {warmMs,8}");
    if (tools && say is not null) await Say(snapshot, functions!);
}

JsonObject Body(string user, JsonArray? functions, int maxTokens)
{
    var body = new JsonObject
    {
        ["model"] = model,
        ["temperature"] = 0,
        ["max_tokens"] = maxTokens,
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = system },
            new JsonObject { ["role"] = "user", ["content"] = user }),
    };
    if (functions is not null)
    {
        // As OpenAiCompatibleAssist.CallToolsAsync sends it.
        body["tools"] = functions.DeepClone();
        body["tool_choice"] = "auto";
    }
    OpenAiCompatibleAssist.ThinkingOff(body, config.Runtime, tools: functions is not null);
    return body;
}

// Issue 7: one real tool-call question; prints the calls (action and argument keys, no values) and the time.
async Task Say(ScreenSnapshot snapshot, JsonArray functions)
{
    var user = toolSet.User(say!, snapshot, new PipelineState());
    var watch = Stopwatch.StartNew();
    using var response = await http.PostAsJsonAsync($"{baseUrl}/chat/completions", Body(user, functions, 320));
    var ms = watch.ElapsedMilliseconds;
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"    say: refused ({(int)response.StatusCode}) in {ms} ms: the server does not take tools for {model} (tool parser?)");
        return;
    }
    var message = (await response.Content.ReadFromJsonAsync<JsonObject>())?["choices"]?[0]?["message"];
    var calls = (message?["tool_calls"] as JsonArray ?? [])
        .Select(c => c?["function"] is JsonObject fn ? SlmTools.Call(fn["name"]?.GetValue<string>() ?? "", fn["arguments"]) : null)
        .OfType<SlmToolCall>().ToList();
    var content = message?["content"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
    var parsed = calls.Count > 0 ? calls : SlmTools.Calls(new SlmToolReply([], content));
    var where = calls.Count > 0 ? "tool_calls" : parsed.Count > 0 ? "content (the parser left them in the text)" : "none";
    var bad = parsed.Select(c => SlmTools.CheckAgainstSchema(c, functions)).OfType<string>().ToList();
    Console.WriteLine($"    say: {ms} ms, {parsed.Count} call(s) from {where}: " +
        string.Join("; ", parsed.Select(c => $"{c.Name}({string.Join(", ", c.Arguments?.Select(a => a.Key) ?? [])})")) +
        (bad.Count > 0 ? $"  INVALID: {string.Join("; ", bad)}" : ""));
}

async Task<(int Tokens, long Ms)> Count(string user, JsonArray? functions)
{
    var body = Body(user, functions, 1);
    var watch = Stopwatch.StartNew();
    using var response = await http.PostAsJsonAsync($"{baseUrl}/chat/completions", body);
    response.EnsureSuccessStatusCode();
    var json = await response.Content.ReadFromJsonAsync<JsonObject>();
    return (json?["usage"]?["prompt_tokens"]?.GetValue<int>() ?? throw new InvalidOperationException("no usage.prompt_tokens"), watch.ElapsedMilliseconds);
}

if (fakes)
{
    foreach (var (app, field) in new[] { (FakeApp.Outlook, true), (FakeApp.Outlook, false), (FakeApp.Word, true) })
    {
        var fake = new FakeScreenModel(clock, app);
        fake.SetFieldFocused(field);
        await Measure($"harness {app.ToString().ToLowerInvariant()}", fake.Current);
    }
}

if (apps.Length > 0)
{
    using var windows = new WindowsPlatform();
    var screen = new LiveScreenModel(windows, clock);
    var manager = windows.Platform.Windows;
    foreach (var name in apps)
    {
        var app = RealApp.Find(name)!;
        var started = false;
        var window = app.Window(manager);
        if (window is null)
        {
            Process.Start(new ProcessStartInfo(app.Start, app.Arguments) { UseShellExecute = true });
            started = true;
            var wait = Stopwatch.StartNew();
            while ((window = app.Window(manager)) is null && wait.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(250);
        }
        if (window is null)
        {
            Console.WriteLine($"  {name,-14} (no window within 30 s)");
            continue;
        }
        await Task.Delay(started ? 3000 : 300); // a page or document still loading has fewer controls
        for (var tries = 0; tries < 5 && !manager.BringToFront(window.Handle); tries++) await Task.Delay(400);
        await Task.Delay(500);
        var snapshot = screen.Capture();
        if (!snapshot.FocusedApp.Process.Contains(app.Process, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"  {name,-14} (did not come to the front: {snapshot.FocusedApp.Name} was)");
        }
        else
        {
            await Measure(name, snapshot);
        }
        if (started) manager.PostClose(window.Handle);
    }
}

Console.WriteLine();
Console.WriteLine($"  longest prompt: {longest} tokens (with the system prompt, chat template, three recent commands and a long phrase)");
Console.WriteLine($"  scripts\\ovms-npu.ps1 -MaxPromptLen must be above it: {RoundUp(longest + longest / 4, 256)} leaves a quarter spare");
return 0;

static int RoundUp(int value, int step) => (value + step - 1) / step * step;

/// <summary>A real app to read: its process, and how to start it when it is not running.</summary>
internal sealed record RealApp(string Name, string Process, string Start, string Arguments)
{
    private static readonly RealApp[] All =
    [
        new("notepad", "notepad", "notepad.exe", ""),
        new("word", "winword", "winword.exe", "/w"),
        new("edge", "msedge", "msedge.exe", "--new-window about:blank"),
    ];

    public static RealApp? Find(string name) => All.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The app's first visible, titled window (Edge keeps hidden ones while it runs in the background).</summary>
    public TopWindow? Window(IWindowManager windows) => windows.TopLevelWindows()
        .FirstOrDefault(w => w.ProcessName.Equals(Process, StringComparison.OrdinalIgnoreCase) && w.Title.Length > 0 && Native.IsWindowVisible(w.Handle));
}

internal static partial class Native
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint window);
}
