using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Block 10's side of the recovery commands: the delete of the last dictation ("make that a
/// command", "scratch that") takes exactly what Block 10 typed, and only while that type_text is
/// still the last thing it did, in the same element, and stands right before the cursor
/// (<see cref="OwnTextTests"/>).
/// And Block 11's hint for a command-mode kind none: "Heard '...'. Say 'type that' to type it."
/// </summary>
public class RecoveryTests
{
    private static Intent DeleteLast(int typedIntentId, string scope = DeleteHandler.ScopeLastDictation) =>
        Intents.Command(IntentAction.Delete, args: new JsonObject
        {
            ["matched_phrase"] = "make that a command",
            ["scope"] = scope,
            ["intent_id"] = typedIntentId,
            ["recovery"] = "make_that_a_command",
        });

    private static (FakePlatform Fake, TestExecutor Run) Desktop()
    {
        var fake = new FakePlatform();
        return (fake, new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen)));
    }

    private static int Backspaces(FakePlatform fake) => fake.Input.Pressed.Count(p => p == nameof(Platform.Key.Backspace));

    private static async Task<ActionResult> Valid(Task<ActionResult> run)
    {
        var result = await run;
        ContractSchema.AssertValid(result);
        return result;
    }

    // ---- The delete of the last dictation -------------------------------------------------------

    [Fact]
    public async Task It_removes_exactly_what_was_typed()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Select all.");
        Assert.Equal(ActionStatus.Done, (await Valid(run.Executor.Run(typed))).Status);
        Assert.Equal(new TypedRecord(typed.IntentId, 11, fake.Body, "OUTLOOK.EXE") with { LastChar = '.', Text = "Select all." }, run.Executor.LastTyped);

        var result = await Valid(run.Executor.Run(DeleteLast(typed.IntentId)));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(ExecMethod.Keyboard, result.Method);
        Assert.Equal(SayKeys.DeletedDictation, result.Say!.Key);
        Assert.Equal(11, result.Say.Args["chars"]!.GetValue<int>());
        Assert.Equal((1, ""), (Backspaces(fake), fake.Body.Editor!.Text)); // once, for all that is selected
        Assert.Null(run.Executor.LastTyped); // used up
    }

    [Fact]
    public async Task The_act_log_keeps_lengths_and_keys_never_the_words()
    {
        var (_, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Select all.");
        var typedResult = await run.Executor.Run(typed);
        await run.Executor.Run(DeleteLast(typed.IntentId));
        var hint = await run.Executor.Run(None("no_match", heard: "thanks for the update"));

        // Block 11 gets the words...
        Assert.Equal("Select all.", typedResult.Say!.Args["text"]!.GetValue<string>());
        Assert.Equal("thanks for the update", hint.Say!.Args["heard"]!.GetValue<string>());
        // ...the log does not.
        var lines = File.ReadAllLines(run.LogPath).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.Equal([11, 11], lines.Take(2).Select(l => l["text_length"]!.GetValue<int>()));
        Assert.Equal([SayKeys.Typed, SayKeys.DeletedDictation, SayKeys.HeardTypeThat], lines.Select(l => l["result"]!["say"]!["key"]!.GetValue<string>()));
        Assert.All(lines, l => ContractSchema.AssertValid(l["result"]!));
        var text = File.ReadAllText(run.LogPath);
        Assert.DoesNotContain("Select", text);
        Assert.DoesNotContain("thanks", text);
    }

    [Fact]
    public async Task A_setting_in_between_keeps_it()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello there.");
        await run.Executor.Run(typed);
        await run.Executor.Run(Intents.Command(IntentAction.SetMode, args: new JsonObject { ["mode"] = "command" }));

        var result = await run.Executor.Run(DeleteLast(typed.IntentId));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal((1, ""), (Backspaces(fake), fake.Body.Editor!.Text));
    }

    [Fact]
    public async Task Anything_that_acted_in_between_ends_it()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello there.");
        await run.Executor.Run(typed);
        await run.Executor.Run(Intents.Command(IntentAction.NewLine));

        var result = await Valid(run.Executor.Run(DeleteLast(typed.IntentId)));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionErrors.NothingToDelete, result.Error);
        Assert.Equal(SayKeys.FailedNothingToDelete, result.Say!.Key);
        Assert.Equal(0, Backspaces(fake));
    }

    [Fact]
    public async Task A_dropped_or_unsupported_intent_in_between_does_not()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello.");
        await run.Executor.Run(typed);
        await run.Executor.Run(Intents.NoneKind());                       // dropped by Block 9
        await run.Executor.Run(Intents.Command(IntentAction.Restore));    // not_supported

        await run.Executor.Run(DeleteLast(typed.IntentId));

        Assert.Equal((1, ""), (Backspaces(fake), fake.Body.Editor!.Text));
    }

    [Fact]
    public async Task Another_intent_id_removes_nothing()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var first = Intents.Dictation("One.");
        var second = Intents.Dictation("Two.");
        await run.Executor.Run(first);
        await run.Executor.Run(second);

        var result = await run.Executor.Run(DeleteLast(first.IntentId));

        Assert.Equal(ActionErrors.NothingToDelete, result.Error);
        Assert.Equal(0, Backspaces(fake));
    }

    [Fact]
    public async Task Focus_on_another_element_removes_nothing()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello.");
        await run.Executor.Run(typed);
        fake.Tree.Focused = fake.AddControl("To", "Edit"); // the user clicked into the To field

        var result = await run.Executor.Run(DeleteLast(typed.IntentId));

        Assert.Equal(ActionErrors.NothingToDelete, result.Error);
        Assert.Equal(0, Backspaces(fake));
    }

    [Fact]
    public async Task Nothing_typed_yet_removes_nothing()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await run.Executor.Run(DeleteLast(42));

        Assert.Equal(ActionErrors.NothingToDelete, result.Error);
        Assert.Equal(0, Backspaces(fake));
    }

    [Fact]
    public async Task A_type_text_that_did_not_finish_cannot_be_removed()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        fake.Input.OnType = cancel => cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
        var typed = Intents.Dictation("A long sentence that is still being typed.");
        var typing = run.Executor.Run(typed);
        await Task.Delay(50);
        await run.Executor.Run(Intents.Command(IntentAction.Stop));
        Assert.Equal(ActionStatus.Cancelled, (await typing).Status);
        fake.Input.OnType = null;

        var result = await run.Executor.Run(DeleteLast(typed.IntentId));

        Assert.Equal(ActionErrors.NothingToDelete, result.Error);
        Assert.Equal(0, Backspaces(fake));
    }

    [Fact]
    public async Task Any_other_delete_is_still_not_supported()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello.");
        await run.Executor.Run(typed);

        var result = await run.Executor.Run(Intents.Command(IntentAction.Delete, args: new JsonObject { ["matched_phrase"] = "delete that" }));

        Assert.Equal(ActionStatus.NotSupported, result.Status);
        Assert.Equal(0, Backspaces(fake));
        Assert.NotNull(run.Executor.LastTyped); // "delete that" did nothing, so the dictation can still be removed
    }

    [Fact]
    public async Task Scratch_that_sends_the_same_delete()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello there.");
        await run.Executor.Run(typed);
        var scratch = Intents.Command(IntentAction.Delete, args: new JsonObject
        {
            ["matched_phrase"] = "scratch that",
            ["scope"] = DeleteHandler.ScopeLastDictation,
            ["intent_id"] = typed.IntentId,
            ["recovery"] = "scratch_that",
        });

        var result = await Valid(run.Executor.Run(scratch));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(SayKeys.DeletedDictation, result.Say!.Key);
        Assert.Equal((1, ""), (Backspaces(fake), fake.Body.Editor!.Text));
    }

    // ---- Block 11's hint -----------------------------------------------------------------------

    private static Intent None(string reason, string? heard = "thanks for the update", string? source = null)
    {
        var args = new JsonObject { ["heard"] = heard, ["matched_phrase"] = null, ["reason"] = reason };
        if (source is not null) args["source"] = source;
        return Intents.Make(IntentKind.None, IntentAction.None, 0.9, null, args, 900);
    }

    [Theory]
    [InlineData("no_match", null)]
    [InlineData("not_said_alone", null)]
    [InlineData("not_valid_in_state", null)]
    [InlineData("not_confident", null)]
    [InlineData("no_control_match", null)]
    [InlineData("slm_not_a_command", "slm")]
    [InlineData("slm_unavailable", "slm")]
    [InlineData("slm_invalid", "slm")]
    public async Task Not_understood_as_a_command_says_heard_type_that(string reason, string? source)
    {
        var (_, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(None(reason, source: source)));

        Assert.Equal(ActionStatus.Dropped, result.Status);
        Assert.Equal(SayKeys.HeardTypeThat, result.Say!.Key);
        Assert.Equal("thanks for the update", result.Say.Args["heard"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("slm_not_confident")]   // a model pick below its threshold: silent by design
    [InlineData("slm_other_app")]
    [InlineData("nothing_heard")]       // "type that" with nothing to type
    public async Task Other_kind_none_stays_silent(string reason)
    {
        var (_, run) = Desktop();
        using var _ = run;

        var result = await run.Executor.Run(None(reason));

        Assert.Null(result.Say);
    }

    [Fact]
    public async Task Scratch_that_with_nothing_to_scratch_says_so()
    {
        // Review issue 6: kind none no_dictation used to be dropped in silence.
        var (_, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(None("no_dictation")));

        Assert.Equal(ActionStatus.Dropped, result.Status);
        Assert.Equal(SayKeys.FailedNoDictation, result.Say!.Key);
        Assert.Empty(result.Say.Args);
    }

    [Fact]
    public async Task No_words_no_hint()
    {
        var (_, run) = Desktop();
        using var _ = run;

        var fillers = await run.Executor.Run(Intents.Make(IntentKind.None, IntentAction.None, 0.9, null,
            new JsonObject { ["text"] = "", ["verbatim"] = "um uh" }, 900)); // Block 7: fillers only
        var blank = await run.Executor.Run(None("no_match", heard: " "));

        Assert.Null(fillers.Say);
        Assert.Null(blank.Say);
    }
}
