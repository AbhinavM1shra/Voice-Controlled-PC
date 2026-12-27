using System.IO;
using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;

namespace Assistant.RealRun;

/// <summary>
/// "typing": only Block 10 and the test window, without the app, voices or models: half a minute. Short texts into a box that is quick, that hangs with each key,
/// and that shows its letters late and wrong, as Notepad did on 27 Dec 2026. First as it was typed until then, to see that the box goes wrong like that one.
/// </summary>
internal static class Typing
{
    private sealed class NoScreen : IScreenModel
    {
        public ScreenSnapshot Current => throw new InvalidOperationException("There is no picture of the screen here.");
    }

    public static async Task<int> GoAsync(string program, Action<string> say)
    {
        using var window = new TheWindow(program);
        using var hands = new Hands(window);
        using var windows = new WindowsPlatform(onlyIn: TheWindow.Process);
        // With the clipboard as in the app, and as when nothing can be pasted.
        using var pastes = Block10(windows.Platform with { Insertion = new TextInsertion(windows.Fence!.Around(new Win32Clipboard())) });
        using var types = Block10(windows.Platform);
        static Executor Block10(ActPlatform platform) => new(new SafetyGate(new SafetyOptions()), HandlerSet.Create(platform), new NoScreen(), new SystemClock(), new ExecutorOptions { LogPath = null, SlowAppTime = TimeSpan.FromSeconds(8) });
        for (var i = 0; window.Handle == 0 && i < 100; i++) await Task.Delay(100);
        if (window.Handle == 0 || !hands.BringTestWindow())
        {
            say($"the test window can't come to the front: {hands.WhyNot()}");
            return 3;
        }
        await Task.Delay(400);
        var (id, wrong) = (0, 0);
        foreach (var (way, executor) in ((string, Executor)[])[("slow 0", pastes), ("slow 150", pastes), ("late 150", pastes), ("late 300", types), ("late 400", pastes)])
        {
            window.Do(way, "clear", "focus Message");
            hands.TypeBlind("hello");
            await Task.Delay(2200);
            say($"{way}: typed as before, \"hello\" is \"{window.Text}\"{(executor == types ? "; without the clipboard" : "")}");
            foreach (var (stands, words) in ((string, string)[])[("", "See you on Friday."), ("Dear Ana, ", "good morning")])
            {
                window.Do("slow 0", "clear", $"text {stands}", "focus Message", way);
                await Task.Delay(200);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var typed = Make(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = words });
                var result = await executor.Run(typed);
                var took = watch.ElapsedMilliseconds;
                await Task.Delay(600);
                var text = window.Text;
                var back = await executor.Run(Make(IntentKind.Command, IntentAction.Delete, new JsonObject { ["scope"] = DeleteHandler.ScopeLastDictation, ["intent_id"] = typed.IntentId, ["recovery"] = "scratch_that" }));
                await Task.Delay(600);
                var good = result.Status == ActionStatus.Done && text == stands + words && back.Status == ActionStatus.Done && window.Text == stands;
                if (!good) wrong++;
                say($"  {(good ? "ok   " : "WRONG")} {took,5} ms: \"{text}\" ({result.Status}{(result.StateAfter is { } why ? $", {why}" : "")}); after \"scratch that\": \"{window.Text}\" ({back.Status})");
                if (hands.WhyNot() is not { } outside) continue;
                say($"stopped: {outside}");
                return 3;
            }
        }
        return wrong == 0 ? 0 : 1;

        Intent Make(IntentKind kind, IntentAction action, JsonObject args) => new()
        {
            TMs = Environment.TickCount64, IntentId = ++id, UtteranceId = id, SnapshotId = 1, Source = IntentSource.Speech, Kind = kind, Action = action, Target = null, Args = args, Confidence = 0.95, TStartMs = 0, TEndMs = 1,
        };
    }
}
