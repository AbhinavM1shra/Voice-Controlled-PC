using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// 21 Dec 2026 (the user: "when I am saying amazon.in it goes to amazon.com, remove that kind of hardcodedness").
/// "go to amazon dot in" reached the planner as words and the model wrote amazon.com; a bare name the model wrote got
/// ".com" from the code. Now the address is the one said: spoken dots are joined before the model reads the words,
/// the ending said replaces the model's, and nothing adds an ending.
/// </summary>
public class SpokenAddressTests
{
    private static readonly IReadOnlySet<string> Endings = UnderstandData.Load().Formatting.EmailTlds;

    [Theory]
    [InlineData("go to amazon dot in", "go to amazon.in")]
    [InlineData("Go to Amazon dot in.", "Go to amazon.in.")]
    [InlineData("open bbc dot co dot uk", "open bbc.co.uk")]
    [InlineData("open www dot amazon dot in", "open www.amazon.in")]
    [InlineData("open amazon dot in in a new tab", "open amazon.in in a new tab")]
    [InlineData("go to amazon dot in and search for shoes", "go to amazon.in and search for shoes")]
    [InlineData("go to amazon.in", "go to amazon.in")]                           // the recogniser's own dot
    [InlineData("go to amazon", "go to amazon")]                                 // nothing is added
    [InlineData("click the dot in the corner", "click the dot in the corner")]   // "the" is not a site
    [InlineData("scroll to the red dot in the chart", "scroll to the red dot in the chart")] // "in the ...": a place, not an ending
    [InlineData("open foo dot qqq", "open foo dot qqq")]                         // not an ending the settings know
    [InlineData("dot com", "dot com")]
    public void Spoken_addresses_are_joined(string heard, string expected) =>
        Assert.Equal(expected, SpokenAddress.Join(heard, Endings));

    [Fact]
    public void Endings_come_from_the_settings()
    {
        Assert.Contains("in", Endings); // formatting.yaml email.tlds
        Assert.Equal("go to amazon dot in", SpokenAddress.Join("go to amazon dot in", new HashSet<string>()));
    }

    [Theory]
    [InlineData("amazon.com", "go to amazon.in", "amazon.in")]
    [InlineData("https://www.amazon.com/s?k=shoes", "search amazon.in for shoes", "https://amazon.in/s?k=shoes")]
    [InlineData("amazon", "go to amazon.in", "amazon.in")]
    [InlineData("bbc.com", "open bbc.co.uk", "bbc.co.uk")]
    [InlineData("amazon.in", "go to amazon.in", null)]              // already as said
    [InlineData("www.amazon.in", "go to amazon.in", null)]
    [InlineData("amazon.com", "go to amazon", null)]                // no ending said: the model's address stands
    [InlineData("mail.google.com", "open google.co.in", null)]      // another site
    public void The_ending_said_replaces_the_models(string written, string heard, string? expected) =>
        Assert.Equal(expected, SlmPlanner.AsSaid(written, heard));

    [Fact]
    public void A_bare_name_is_typed_as_it_is()
    {
        var steps = SlmPlanner.WebsiteSteps(new PlannedStep(SlmPlanner.GoToWebsite, new JsonObject { ["address"] = "amazon" }));
        Assert.Equal("amazon", steps[1].Text("text")); // the browser finds it: no ".com"
    }

    // ---- Through the pipeline, with a scripted planner -------------------------------------------------------------

    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    private sealed class Answers(params SlmToolCall[] calls) : ILanguageAssist
    {
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(Requests.Count == 1 ? calls : [], ""));
        }
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Theory]
    [InlineData("go to amazon dot in | 0.95", "amazon.com")]  // the model guessed the ending
    [InlineData("go to amazon dot in | 0.95", "amazon")]      // the model wrote the bare name
    [InlineData("go to amazon dot in | 0.95", "amazon.in")]
    public async Task Amazon_dot_in_is_typed_as_amazon_in(string line, string written)
    {
        var assist = new Answers(Call("go_to_website", $$"""{"address":"{{written}}"}"""));
        var run = new Run(app: FakeApp.Chrome, assist: assist);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var first = Assert.Single(results).intent!;
        ContractSchema.AssertValid(first);

        Assert.EndsWith("HEARD: \"go to amazon.in\"\n", assist.Requests[0].UserPrompt); // the model reads the address as said
        Assert.Equal(IntentAction.PressKeys, first.Action); // Ctrl+L
        var next = await run.Pipeline.NextStepAsync(Done(first), run.Screen.Current, default);
        var typed = Assert.Single(next.Intents);
        Assert.Equal(IntentAction.TypeText, typed.Action);
        Assert.Equal("amazon.in", typed.Args["text"]!.GetValue<string>());
    }
}
