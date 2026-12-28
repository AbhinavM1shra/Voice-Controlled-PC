using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 23 Dec 2026: several controls with one name.
/// </summary>
public class SecondLookTests
{
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<string> Prompts { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Prompts.Add(request.UserPrompt);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static UnderstandData Data(PlannerVersion planner = PlannerVersion.V1) => Run.Data with
    {
        Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { GoalAgent = false, GoalLaneSecondLook = false, Planner = planner } },
    };

    // ---- Several controls with one name ------------------------------------------------------------

    private static ControlInfo Button(string id, string name, int y) => new(id, name, "Button", "", [500, y, 60, 30], [ControlPattern.Invoke], true);

    private static ScreenSnapshot With(ScreenSnapshot screen, params ControlInfo[] more) => screen with { Controls = [.. screen.Controls, .. more] };

    [Fact]
    public void Click_delete_with_a_delete_on_each_row_asks_which_with_all_of_them()
    {
        var run = new Run();
        var screen = With(run.Screen.Current, Button("c5", "Delete", 100), Button("c6", "Delete", 140), Button("c7", "Delete", 180));

        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click delete | 0.95"), screen);

        Assert.Equal(IntentKind.Clarify, intent!.Kind);
        var ask = IntentArgs.Read<ClarifyArgs>(intent.Args);
        Assert.Equal("Which Delete? There are 3: say a number.", ask.Question);
        Assert.Equal(["c5", "c6", "c7"], ask.Options.Select(o => o.ControlId));
        ContractSchema.AssertValid(intent);
    }

    [Fact]
    public async Task The_models_list_of_controls_is_no_longer_for_copies()
    {
        async Task<string> Prompt(params ControlInfo[] more)
        {
            var assist = new Answers([Call("click", """{"name":"Send"}""")]);
            var run = new Run(assist: assist, data: Data());
            run.Screen.SetFieldFocused(false);
            await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("go ahead and hit send | 0.95"), With(run.Screen.Current, more));
            return Assert.Single(assist.Prompts);
        }

        Assert.Equal(await Prompt(Button("c5", "Delete", 100)), await Prompt(Button("c5", "Delete", 100), Button("c6", "Delete", 140), Button("c7", "Delete", 180)));
    }
}
