using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Chat;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;
using Remarks = Assistant.Understand.Assist.V2.RemarkCheck;

namespace Assistant.Understand.Tests;

/// <summary>
/// Talk and act in one sentence (21 Dec 2026): the short planner's reply, compose and rewrite steps, the
/// written text's layout, and the answers and texts the model writes beside the plan.
/// </summary>
public class ChatTests
{
    /// <summary>The short planner, with hands-free questions needing the address word and the chat rules on (both off in understand.yaml), so they are tested.</summary>
    private static readonly UnderstandData V2 = Run.Data with
    {
        Config = Run.Data.Config with
        {
            Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 },
            Chat = Run.Data.Config.Chat with { HandsFreeNeedsAddress = true, Repairs = true },
        },
    };

    private static UnderstandData Chat(Func<ChatConfig, ChatConfig> change) => V2 with { Config = V2.Config with { Chat = change(V2.Config.Chat) } };

    private static ShortPlanner Short(ChatConfig? chat = null) => new(V2.Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps, chat: chat ?? new ChatConfig());

    private static SlmPlanner Planner => new Run(data: V2).Pipeline.Escalation.Planner;

    private static string Steps(string answer, ChatConfig? chat = null)
    {
        var steps = Planner.Read(Short(chat).Read(answer), out var problem);
        return steps is null ? $"refused: {problem}" : string.Join(" > ", steps.Select(s =>
            $"{s.Tool} {string.Join(' ', s.Args.Where(a => a.Key is not ("recipe" or "select_only")).Select(a => a.Value!.ToString()))}".Trim()));
    }

    /// <summary>One line answer per planner request; ChatAsync answers with <see cref="Written"/>.</summary>
    internal sealed class Talker(params string[] answers) : ILanguageAssist
    {
        private int _next;
        public List<SlmChatRequest> Chats { get; } = [];
        public List<SlmToolRequest> Asked { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public string Written { get; init; } = "Thank you all for coming.";
        public bool Fails { get; init; }
        public string RemarkAnswer { get; init; } = "yes";

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) =>
            Task.FromResult<SlmReply?>(new SlmReply(request.Ask == SlmAsk.Remark ? RemarkAnswer : "0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Asked.Add(request);
            var answer = _next < answers.Length ? answers[_next++] : "none";
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer));
        }

        public Task<SlmReply?> ChatAsync(SlmChatRequest request, CancellationToken ct)
        {
            lock (Chats) Chats.Add(request);
            return Task.FromResult<SlmReply?>(Fails ? null : new SlmReply(Written, 1));
        }
    }

    private static async Task<Intent> SayAsync(Run run, string line)
    {
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return intent;
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static async Task<Intent?> NextAsync(Run run, Intent intent)
    {
        run.Screen.SetFieldFocused(true);
        var next = await run.Pipeline.NextStepAsync(Done(intent), run.Screen.Current);
        var step = next.Intents.Count > 0 ? next.Intents[0] : null;
        if (step is not null) ContractSchema.AssertValid(step);
        return step;
    }

    // ---- Settings ------------------------------------------------------------------------------

    [Fact]
    public void Understand_yaml_turns_chat_on_with_the_planned_values()
    {
        var chat = UnderstandData.Load().Config.Chat;
        Assert.Equal(new ChatConfig { HandsFreeNeedsAddress = false, Repairs = false, ThinkMoreTokens = 0 }, chat);
        Assert.True(chat.Enabled);
        Assert.Equal("computer", chat.AddressWord);
    }

    [Fact]
    public void A_value_out_of_range_names_the_setting() =>
        Assert.Contains("chat.answer_max_tokens", Assert.Throws<InvalidDataException>(() => ChatYaml.ToConfig(new ChatYaml { AnswerMaxTokens = 0 })).Message, StringComparison.Ordinal);

    // ---- The planner's new lines ---------------------------------------------------------------

    [Fact]
    public void Reply_compose_and_rewrite_lines_are_read_into_steps()
    {
        Assert.Equal("open_app notepad > compose a thank-you note for my birthday party",
            Steps("open notepad\ncompose a thank-you note for my birthday party"));
        Assert.Equal("reply how are you doing today", Steps("reply how are you doing today"));
        Assert.EndsWith(" > reply tell me a joke", Steps("close paint\nreply tell me a joke"), StringComparison.Ordinal);
        Assert.Equal("rewrite a bit shorter", Steps("rewrite a bit shorter"));
    }

    [Fact]
    public void With_chat_off_the_planner_neither_reads_nor_is_told_of_them()
    {
        var off = new ChatConfig { Enabled = false };
        Assert.StartsWith("refused", Steps("reply how are you doing today", off), StringComparison.Ordinal);
        Assert.Equal(ShortPlanner.System, Short(off).SystemPrompt);
        Assert.Equal(ShortPlanner.ChatSystem, Short().SystemPrompt);
        Assert.DoesNotContain("compose WHAT", ShortPlanner.System, StringComparison.Ordinal);
        Assert.Contains("compose WHAT", ShortPlanner.ChatSystem, StringComparison.Ordinal);
    }

    // ---- What the model writes -----------------------------------------------------------------

    [Fact]
    public void Written_text_is_read_into_blocks_without_the_chatter_around_it()
    {
        var blocks = ChatText.Parse("""
            Sure! Here's a thank-you note for your birthday party:

            # Thank You!

            Thank you **so much** for coming to my party.

            - the cake
            - the music
            1. first
            2. second

            Let me know if you'd like any changes!
            """);
        Assert.Equal(
            [
                new ComposedBlock(ComposedBlock.Heading, "Thank You!"),
                new ComposedBlock(ComposedBlock.Normal, "Thank you so much for coming to my party."),
                new ComposedBlock(ComposedBlock.Bullet, "the cake"),
                new ComposedBlock(ComposedBlock.Bullet, "the music"),
                new ComposedBlock(ComposedBlock.Numbered, "first"),
                new ComposedBlock(ComposedBlock.Numbered, "second"),
            ], blocks);
        Assert.Equal("Thank You!\n\nThank you so much for coming to my party.\n\n- the cake\n- the music\n\n1. first\n2. second", ChatText.Plain(blocks));
        Assert.Equal(17, ChatText.Words(blocks));
    }

    [Theory]
    [InlineData("write a 50 word poem about rain", 50)]
    [InlineData("a two hundred words email", 200)]
    [InlineData("a short note", null)]
    public void The_length_asked_for_is_read(string what, int? words) => Assert.Equal(words, ChatPrompts.WordsAsked(what));

    [Fact]
    public void The_token_limit_follows_the_length_up_to_the_most() =>
        Assert.Equal((120, 400), (ChatPrompts.TokensFor(50, 400), ChatPrompts.TokensFor(1000, 400)));

    // ---- Through the pipeline ------------------------------------------------------------------

    [Fact]
    public async Task A_question_alone_is_answered_and_nothing_is_done()
    {
        var assist = new Talker("reply what is the capital of france") { Written = "Paris." };
        var run = new Run(assist: assist, data: V2);
        var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Pipeline.Escalation.Answered += (_, answer) => answered.TrySetResult(answer);

        var intent = await SayAsync(run, "could you tell me what the capital of france is | 0.95");

        Assert.Equal((IntentKind.None, SlmEscalation.ReasonAnswers), (intent.Kind, intent.Args["reason"]!.GetValue<string>()));
        Assert.Equal("Paris.", await answered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ChatPrompts.AnswerSystem, Assert.Single(assist.Chats).SystemPrompt);
        Assert.Single(run.Pipeline.Escalation.History.Turns);
    }

    [Fact]
    public async Task Open_and_write_types_the_written_text_with_its_layout()
    {
        var assist = new Talker("open notepad\ncompose a thank-you note for my birthday party")
        {
            Written = "# Thank You\n\nThank you all for coming to my birthday party.\n\n- the cake\n- the songs",
        };
        var run = new Run(assist: assist, data: V2);

        var first = await SayAsync(run, "open notepad and write a thank-you note for my birthday party | 0.95");
        Assert.Equal(IntentAction.OpenApp, first.Action);
        var typed = await NextAsync(run, first);

        Assert.NotNull(typed);
        Assert.Equal(IntentAction.TypeText, typed.Action);
        Assert.Equal("Thank You\n\nThank you all for coming to my birthday party.\n\n- the cake\n- the songs", typed.Args["text"]!.GetValue<string>());
        Assert.True(typed.Args[SlmEscalation.ComposedArg]!.GetValue<bool>());
        var layout = Assert.IsType<JsonArray>(typed.Args["layout"]);
        Assert.Equal(["heading_1", "normal", "bullet", "bullet"], layout.Select(b => b!["style"]!.GetValue<string>()));
        Assert.Null(typed.Args[SlmEscalation.ConfirmTextArg]);
        var asked = Assert.Single(assist.Chats);
        Assert.Equal(ChatPrompts.WriteSystem, asked.SystemPrompt);
        Assert.Contains("birthday party", asked.UserPrompt, StringComparison.Ordinal);
    }

    /// <summary>29 Dec 2026: "write a poem about rain" at the desktop was written, and then had nowhere to go.</summary>
    [Theory]
    [InlineData("desk", true)]
    [InlineData("video", true)]
    [InlineData("files", true)]
    [InlineData("docs", false)]     // Google Docs: its cursor may not be seen
    [InlineData("note", false)]
    [InlineData("word", false)]
    public async Task A_text_gets_a_new_page_where_nothing_takes_text(string place, bool page)
    {
        var assist = new Talker("compose a short poem about rain") { Written = "The rain falls on the roof." };
        var run = new Run(assist: assist, data: V2);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("could you write a short poem about rain | 0.95"), PlainWordsTests.Places[place]);
        var intent = results[^1].intent;
        List<string> did = [];
        while (intent is not null && did.Count < 6)
        {
            did.Add(intent.Action switch { IntentAction.OpenApp => "open " + intent.Args["app"], IntentAction.PressKeys => "keys " + string.Join('+', intent.Args["keys"]!.AsArray()), var other => other.ToString() });
            var next = await run.Pipeline.NextStepAsync(Done(intent), PlainWordsTests.Places["note"]);
            intent = next.Intents.Count > 0 ? next.Intents[0] : null;
        }
        Assert.Equal(page ? ["open Word", "keys ctrl+n", "TypeText"] : ["TypeText"], did);
    }

    [Fact]
    public async Task Long_written_text_is_marked_to_ask_first_when_set()
    {
        var assist = new Talker("compose a thank-you note") { Written = "Thank you all for coming to my birthday party, it meant a lot." };
        var run = new Run(assist: assist, data: Chat(c => c with { ComposeConfirmOverWords = 5 }));
        var typed = await SayAsync(run, "could you write a thank-you note for me | 0.95");
        Assert.Equal(IntentAction.TypeText, typed.Action);
        Assert.True(typed.Args[SlmEscalation.ConfirmTextArg]!.GetValue<bool>());
    }

    [Fact]
    public async Task Nothing_written_stops_the_plan_with_a_reason()
    {
        var assist = new Talker("open notepad\ncompose a thank-you note") { Fails = true };
        var run = new Run(assist: assist, data: V2);
        var first = await SayAsync(run, "open notepad and write a thank-you note for my party | 0.95");
        Assert.Null(await NextAsync(run, first));
    }

    [Fact]
    public async Task Written_text_can_be_scratched_like_dictation()
    {
        var assist = new Talker("open notepad\ncompose a thank-you note");
        var run = new Run(assist: assist, data: V2);
        var first = await SayAsync(run, "open notepad and write a thank-you note for my party | 0.95");
        var typed = (await NextAsync(run, first))!;
        Assert.Equal(typed.IntentId, run.Pipeline.State.LastDictation?.IntentId);
    }

    // ---- Who is being talked to (step 5) -------------------------------------------------------

    private static async Task<(Intent Intent, Task<string> Answer)> AskAsync(Run run, string line, bool field = false)
    {
        var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Pipeline.Escalation.Answered += (_, answer) => answered.TrySetResult(answer);
        run.Screen.SetFieldFocused(field);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return (intent, answered.Task);
    }

    private static async Task<bool> AnsweredAsync(Task<string> answer) =>
        await Task.WhenAny(answer, Task.Delay(TimeSpan.FromSeconds(2))) == answer;

    [Theory]
    [InlineData("how are you", true)]
    [InlineData("computer tell me a joke", true)]
    [InlineData("what's the capital of france", true)]
    [InlineData("lovely weather", false)]
    public void Questions_and_the_address_word_pass_the_pre_filter_with_chat_on(string heard, bool passes)
    {
        var screen = new Run(data: V2).Screen.Current;
        Assert.Equal(passes, new Run(data: V2).Pipeline.Escalation.PassesPreFilter(heard, screen));
    }

    [Fact]
    public void With_chat_off_a_short_question_does_not_pass_the_pre_filter()
    {
        var off = new Run(data: Chat(c => c with { Enabled = false }));
        Assert.False(off.Pipeline.Escalation.PassesPreFilter("how are you", off.Screen.Current));
    }

    [Fact]
    public async Task Hands_free_small_talk_without_the_address_word_is_not_answered()
    {
        var (intent, answer) = await AskAsync(new Run(assist: new Talker("reply how are you doing today"), data: V2), "how are you doing today | 0.95 | hands_free");
        Assert.Equal((IntentKind.None, SlmEscalation.ReasonAnswers), (intent.Kind, intent.Args["reason"]!.GetValue<string>())); // planned, then held back
        Assert.True(intent.Args[SlmEscalation.ChatHeldArg]!.GetValue<bool>()); // and the log can tell
        Assert.False(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task Hands_free_questions_need_no_address_word_as_shipped()
    {
        // Run log, 21 Dec 2026: "can you tell me something about brown bears" was planned as a reply and held back.
        var shipped = Chat(c => c with { HandsFreeNeedsAddress = false });
        var (intent, answer) = await AskAsync(new Run(assist: new Talker("reply tell me something about brown bears") { Written = "Brown bears are big." }, data: shipped),
            "can you tell me something about brown bears | 0.95 | hands_free");
        Assert.Null(intent.Args[SlmEscalation.ChatHeldArg]);
        Assert.True(await AnsweredAsync(answer));
        // ... and "what are polar bears", planned as nothing, is answered instead.
        var (_, second) = await AskAsync(new Run(assist: new Talker("none") { Written = "Polar bears live in the Arctic." }, data: shipped), "what are polar bears | 0.95 | hands_free");
        Assert.True(await AnsweredAsync(second));
    }

    [Theory]
    [InlineData("can you please write me an essay on polar bears | 0.95", "open wispr flow\ntype an essay on polar bears\nkeys enter")]
    [InlineData("write an essay on polar bears | 0.95", "keys ctrl+a\ntype essay on polar bears")]
    [InlineData("write a thank you note for my birthday | 0.95", "type thank you note for my birthday")]
    public async Task A_request_to_write_writes_where_the_cursor_is(string line, string plan)
    {
        // Run log, 21 Dec 2026: typed as said, written into Wispr Flow, or over the whole page.
        var run = new Run(assist: new Talker(plan) { Written = "Polar bears live in the Arctic." }, data: V2);
        var (intent, _) = await AskAsync(run, line);
        Assert.Equal(IntentAction.TypeText, intent.Action);
        Assert.True(intent.Args[SlmEscalation.ComposedArg]!.GetValue<bool>());
        Assert.Null(await NextAsync(run, intent)); // nothing after it: no Enter
    }

    [Fact]
    public void Text_just_written_in_the_window_in_front_is_named_in_the_request()
    {
        // Chat bench, 21 Dec 2026: "can you cut that down a bit" was typed, as the model was never told what "that" was.
        var run = new Run(data: V2);
        var planner = run.Pipeline.Escalation.ShortPlanner;
        Assert.DoesNotContain("You just wrote here", planner.User("make it shorter", run.Screen.Current, run.Pipeline.State)); // nothing written yet
        planner.JustWrote = _ => "Thank you all for coming.";
        Assert.Contains("You just wrote here: \"Thank you all for coming.\"\n", planner.User("make it shorter", run.Screen.Current, run.Pipeline.State));
    }

    [Fact]
    public async Task With_the_chat_rules_off_the_answer_is_taken_as_it_comes()
    {
        // chat.repairs: false, to measure the planner on its own.
        var run = new Run(assist: new Talker("open wispr flow\ntype an essay on polar bears") { Written = "Polar bears live in the Arctic." },
            data: Chat(c => c with { Repairs = false }));
        var (intent, _) = await AskAsync(run, "can you please write me an essay on polar bears | 0.95");
        Assert.Equal(IntentAction.OpenApp, intent.Action);
    }

    [Theory]
    [InlineData("hey computer how are you doing today | 0.95 | hands_free")]
    [InlineData("ok computer how are you doing today | 0.95 | hands_free")]
    public async Task Hands_free_a_greeting_before_the_address_word_still_counts(string line)
    {
        var (intent, answer) = await AskAsync(new Run(assist: new Talker("reply how are you doing today") { Written = "Very well, thanks." }, data: V2), line);
        Assert.Null(intent.Args[SlmEscalation.ChatHeldArg]);
        Assert.True(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task Hands_free_small_talk_with_the_address_word_is_answered()
    {
        var (_, answer) = await AskAsync(new Run(assist: new Talker("reply how are you doing today") { Written = "Very well, thanks." }, data: V2),
            "computer how are you doing today | 0.95 | hands_free");
        Assert.True(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task Hands_free_a_follow_up_soon_after_an_answer_needs_no_address_word()
    {
        var run = new Run(assist: new Talker("reply how are you doing today", "reply what about tomorrow"), data: V2);
        var now = DateTimeOffset.Parse("2026-12-21T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        run.Pipeline.Escalation.Now = () => now;
        var (_, first) = await AskAsync(run, "computer how are you doing today | 0.95 | hands_free");
        Assert.True(await AnsweredAsync(first));
        now = now.AddSeconds(5);
        var (_, second) = await AskAsync(run, "and what about tomorrow then | 0.95 | hands_free");
        Assert.True(await AnsweredAsync(second));
    }

    [Fact]
    public async Task Held_talk_key_small_talk_is_answered_without_the_address_word()
    {
        var (_, answer) = await AskAsync(new Run(assist: new Talker("reply how are you doing today"), data: V2), "how are you doing today | 0.95");
        Assert.True(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task In_a_text_field_a_question_is_typed_unless_it_starts_with_the_address_word()
    {
        var typed = await AskAsync(new Run(assist: new Talker("reply what is the capital of france"), data: V2), "what is the capital of france | 0.95", field: true);
        Assert.Equal(IntentKind.Dictation, typed.Intent.Kind);
        Assert.False(await AnsweredAsync(typed.Answer));

        var asked = await AskAsync(new Run(assist: new Talker("reply what is the capital of france") { Written = "Paris." }, data: V2), "computer what is the capital of france | 0.95", field: true);
        Assert.NotEqual(IntentKind.Dictation, asked.Intent.Kind);
        Assert.Equal("Paris.", await asked.Answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void With_chat_on_the_remark_check_counts_questions_for_the_assistant()
    {
        Assert.Equal(Remarks.System, Remarks.Request("how are you").SystemPrompt);
        Assert.Equal(Remarks.ChatSystem, Remarks.Request("how are you", chat: true).SystemPrompt);
        Assert.Contains(("how are you doing today", "yes"), Remarks.Request("x", chat: true).Turns!);
    }

    // ---- Follow-ups on written text (step 6) ---------------------------------------------------

    /// <summary>29 Dec 2026: "can you write me a to do list" with Settings in front typed 149 words into nothing.</summary>
    [Fact]
    public async Task With_no_text_field_in_front_a_new_document_comes_first()
    {
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { GoalAgent = false } } };
        var run = new Run(app: FakeApp.Chrome, assist: new Talker("compose a to do list"), data: data);
        run.Screen.SetFieldFocused(false);
        var first = await SayAsync(run, "write me a to do list | 0.95");
        Assert.Equal((IntentAction.OpenApp, "Word"), (first.Action, first.Args["app"]!.GetValue<string>()));
        var inWord = new Run(app: FakeApp.Word, assist: new Talker("compose a to do list"), data: data);
        Assert.Equal(IntentAction.TypeText, (await SayAsync(inWord, "write me a to do list | 0.95")).Action);
    }

    /// <summary>29 Dec 2026: an email to a landlord ended with "[Name]".</summary>
    [Theory]
    [InlineData("Hi there,\n\nThe tap is leaking.\n\nBest regards,\n\n[Name]", "Hi there,|The tap is leaking.|Best regards,")]
    [InlineData("Dear [Landlord's Name],\n\nThe tap is leaking.\n\nBest regards,\n[Your Name]", "Hello,|The tap is leaking.|Best regards,")]
    [InlineData("The list [draft] stays.", "The list [draft] stays.")]
    public void Gaps_to_fill_in_are_left_out(string answer, string blocks) => Assert.Equal(blocks, string.Join('|', ChatText.Parse(answer).Select(b => b.Text)));

    /// <summary>29 Dec 2026: "now add three facts about it as a bulleted list" wrote the text anew, and half of it was gone.</summary>
    [Fact]
    public async Task Something_to_add_leaves_the_text_as_it_is()
    {
        Assert.False(SlmEscalation.AsksToAdd("add it before the first line"));
        Assert.False(SlmEscalation.AsksToAdd("make it shorter"));
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { GoalAgent = false } } };
        var run = new Run(app: FakeApp.Word, assist: new Talker("compose a thank-you note", "rewrite add three facts"), data: data);
        await run.Pipeline.NextStepAsync(Done(await SayAsync(run, "write a thank you note | 0.95")), run.Screen.Current);
        Assert.Equal(IntentAction.TypeText, (await SayAsync(run, "now add three facts about it | 0.95")).Action);
    }

    [Theory]
    [InlineData("write a short thank you note to my team", true)]
    [InlineData("please write a poem about rain", true)]
    [InlineData("write that in a kinder way", false)]
    [InlineData("write that a bit shorter", false)]
    [InlineData("make it more friendly", false)]
    [InlineData("write a shorter version", false)]
    public async Task A_new_text_is_no_change_of_the_last_one(string heard, bool isNew)
    {
        Assert.Equal(isNew, SlmEscalation.AsksForANewText(heard));
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { GoalAgent = false } } };
        var run = new Run(app: FakeApp.Word, assist: new Talker("compose a thank-you note", "rewrite the note"), data: data); // the model says "rewrite" each time
        await run.Pipeline.NextStepAsync(Done(await SayAsync(run, "write a thank you note | 0.95")), run.Screen.Current);
        Assert.Equal(isNew ? IntentAction.TypeText : IntentAction.Delete, (await SayAsync(run, $"{heard} | 0.95")).Action);
    }

    /// <summary>
    /// 29 Dec 2026: another window came in front while a note was written, so it was never typed. Every request to write was then a change of that note, and
    /// failed, because it was not there to be taken out.
    /// </summary>
    [Theory]
    [InlineData(ActionStatus.Cancelled, false)]
    [InlineData(ActionStatus.Blocked, false)]
    [InlineData(ActionStatus.Done, true)]
    public async Task Only_a_text_that_was_typed_can_be_changed(ActionStatus status, bool isThere)
    {
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { GoalAgent = false } } }; // its look afterwards would take the second answer
        var run = new Run(app: FakeApp.Word, assist: new Talker("compose a thank-you note", "rewrite shorter"), data: data);
        var typed = await SayAsync(run, "write a thank you note | 0.95");
        Assert.Equal(IntentAction.TypeText, typed.Action);
        await run.Pipeline.NextStepAsync(Done(typed) with { Status = status }, run.Screen.Current);
        Assert.Equal(isThere, (await SayAsync(run, "make it shorter | 0.95")).Action == IntentAction.Delete);
    }

    [Fact]
    public async Task Make_it_shorter_takes_out_the_written_text_and_types_the_new_one()
    {
        var assist = new Talker("open notepad\ncompose a thank-you note", "rewrite shorter") { Written = "Thank you all for coming to my party." };
        var run = new Run(assist: assist, data: V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { GoalAgent = false } } });
        var typed = (await NextAsync(run, await SayAsync(run, "open notepad and write a thank-you note for my party | 0.95")))!;
        await NextAsync(run, typed); // it has been typed

        var removed = await SayAsync(run, "make it a bit shorter | 0.95");
        Assert.Equal(IntentAction.Delete, removed.Action);
        Assert.Equal("last_dictation", removed.Args["scope"]!.GetValue<string>());
        Assert.Equal(typed.IntentId, removed.Args["intent_id"]!.GetValue<int>());
        var retyped = (await NextAsync(run, removed))!;
        Assert.Equal(IntentAction.TypeText, retyped.Action);
        Assert.True(retyped.Args[SlmEscalation.ComposedArg]!.GetValue<bool>());
        var rewrite = assist.Chats[^1];
        Assert.Contains("Thank you all for coming to my party.", rewrite.UserPrompt, StringComparison.Ordinal);
        Assert.Contains("shorter", rewrite.UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Make_it_shorter_with_nothing_written_does_nothing_and_says_so()
    {
        var run = new Run(assist: new Talker("rewrite shorter"), data: V2);
        string? note = null;
        run.Pipeline.Escalation.ChatNotice += (_, n) => note = n;
        var intent = await SayAsync(run, "make it a bit shorter | 0.95");
        Assert.NotEqual(IntentAction.Delete, intent.Action);
        Assert.NotEqual(IntentAction.TypeText, intent.Action);
        Assert.Equal("I haven't written anything here to change.", note);
    }

    [Fact]
    public async Task Make_it_shorter_long_after_does_nothing()
    {
        var assist = new Talker("open notepad\ncompose a thank-you note", "rewrite shorter");
        var run = new Run(assist: assist, data: V2);
        var now = DateTimeOffset.Parse("2026-12-21T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        run.Pipeline.Escalation.Now = () => now;
        await NextAsync(run, await SayAsync(run, "open notepad and write a thank-you note for my party | 0.95"));
        now = now.AddMinutes(6);
        Assert.NotEqual(IntentAction.Delete, (await SayAsync(run, "make it a bit shorter | 0.95")).Action);
    }

    // ---- Field log fixes (21 Dec 2026, afternoon run) -------------------------------------------

    [Theory]
    [InlineData("what is the capital of france", "question")]
    [InlineData("computer how are you", "question")]
    [InlineData("please tell me a joke", "question")]
    [InlineData("what's the time", "question")]
    [InlineData("write a note to my mum", "write")]
    [InlineData("open notepad", null)]
    [InlineData("my sister wrote a poem", null)]
    [InlineData("good morning", "question")]
    [InlineData("hello there", "question")]
    [InlineData("i want to know why the sky is blue", "question")]
    [InlineData("i'd like to know how tall everest is", "question")]
    [InlineData("i wonder what the weather is like", "question")]
    [InlineData("hey computer what time is it", "question")]
    [InlineData("i want to open notepad", null)]
    [InlineData("thanks for the update", null)]
    [InlineData("good job everyone", null)]
    [InlineData("can you please write me an essay on polar bears", "write")]
    [InlineData("could you draft a reply to john", "write")]
    [InlineData("can you tell me a joke", "question")]
    public void The_shape_of_a_sentence_is_read(string heard, string? shape) =>
        Assert.Equal(shape, ChatPrompts.Shape(Assistant.Understand.Text.TextNorm.Parts(Assistant.Understand.Text.TextNorm.Simplify(heard)), ["computer"]));

    [Fact]
    public async Task A_hands_free_question_heard_with_low_confidence_still_reaches_the_model()
    {
        var (intent, answer) = await AskAsync(new Run(assist: new Talker("reply what is the capital of france") { Written = "Paris." }, data: V2),
            "computer what is the capital of france | 0.45 | hands_free");
        Assert.Equal(SlmEscalation.ReasonAnswers, intent.Args["reason"]!.GetValue<string>());
        Assert.True(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task Low_confidence_words_that_are_not_a_question_are_still_not_sent()
    {
        var assist = new Talker("open notepad");
        var (intent, _) = await AskAsync(new Run(assist: assist, data: V2), "get notepad going for me right now | 0.45 | hands_free");
        Assert.NotEqual("slm", intent.Args["source"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_question_typed_back_whole_is_answered_instead()
    {
        var (intent, answer) = await AskAsync(new Run(assist: new Talker("type what is the capital of france") { Written = "Paris." }, data: V2),
            "what is the capital of france | 0.95");
        Assert.Equal(SlmEscalation.ReasonAnswers, intent.Args["reason"]!.GetValue<string>());
        Assert.Equal("Paris.", await answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_request_to_write_typed_back_whole_is_written()
    {
        var run = new Run(assist: new Talker("type a short note to my mum") { Written = "Hi Mum, see you soon." }, data: V2);
        var (intent, _) = await AskAsync(run, "write a short note to my mum | 0.95");
        Assert.Equal(IntentAction.TypeText, intent.Action);
        Assert.True(intent.Args[SlmEscalation.ComposedArg]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("none")]
    [InlineData("system_get")] // a setting with none named: unreadable twice
    public async Task A_question_that_comes_to_nothing_is_answered(string plan)
    {
        var (intent, answer) = await AskAsync(new Run(assist: new Talker(plan, plan) { Written = "It is Monday." }, data: V2), "what day of the week was it then | 0.95");
        Assert.Equal(SlmEscalation.ReasonAnswers, intent.Args["reason"]!.GetValue<string>());
        Assert.Equal("It is Monday.", await answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_remark_the_planner_answers_is_answered_and_nothing_is_done()
    {
        // Run log, 21 Dec 2026 (utterance 113): the remark check said "not a request" and the reply went too.
        var run = new Run(assist: new Talker("open notepad\nreply that sounds lovely") { RemarkAnswer = "no", Written = "That sounds lovely!" }, data: V2);
        var (intent, answer) = await AskAsync(run, "i had such a lovely weekend with my family | 0.95");
        Assert.Equal((IntentKind.None, SlmEscalation.ReasonAnswers), (intent.Kind, intent.Args["reason"]!.GetValue<string>()));
        Assert.True(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task A_remark_that_comes_to_nothing_stays_nothing()
    {
        var (intent, answer) = await AskAsync(new Run(assist: new Talker("none"), data: V2), "my sister wrote me a lovely poem yesterday | 0.95");
        Assert.Equal(SlmEscalation.ReasonNotACommand, intent.Args["reason"]!.GetValue<string>());
        Assert.False(await AnsweredAsync(answer));
    }

    [Fact]
    public async Task Hands_free_a_question_that_comes_to_nothing_needs_the_address_word()
    {
        var (_, answer) = await AskAsync(new Run(assist: new Talker("none"), data: V2), "what day of the week is it today | 0.95 | hands_free");
        Assert.False(await AnsweredAsync(answer));
    }

    [Theory]
    [InlineData("a thank you note for my birthday party", true)]
    [InlineData("an email to my boss asking for friday off", true)]
    [InlineData("me a short poem about rain", true)]
    [InlineData("essay on polar bears", true)]
    [InlineData("thank you note for my", true)]
    [InlineData("the meeting is moved to friday", false)]
    [InlineData("see you at six", false)]
    public void Words_that_describe_text_are_told_from_the_text(string text, bool describes) =>
        Assert.Equal(describes, ChatPrompts.DescribesText(text));
}
