using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Krish's second hand test (27 Dec 2026): in Notepad, with the language model just loaded, a word of five letters came out as its last letter five times.
/// </summary>
public sealed class SlowBoxTests : IDisposable
{
    private readonly FakePlatform _fake = new();
    private readonly TestExecutor _run;

    public SlowBoxTests()
    {
        _fake.Input.ByLetters = true;
        _run = new TestExecutor(HandlerSet.Create(_fake.Platform), screen: new StaticScreen(_fake.Screen));
    }

    public void Dispose() => _run.Dispose();

    private FakeEditor Box => _fake.Body.Editor!;

    private int _last;

    private async Task<ActionResult> Dictate(string text)
    {
        var typed = Intents.Dictation(text);
        _last = typed.IntentId;
        var result = await _run.Executor.Run(typed);
        ContractSchema.AssertValid(result);
        return result;
    }

    private Task<ActionResult> Scratch() =>
        _run.Executor.Run(Intents.Command(IntentAction.Delete, args: new JsonObject { ["scope"] = DeleteHandler.ScopeLastDictation, ["intent_id"] = _last, ["recovery"] = "scratch_that" }));

    private static string Why(ActionResult result) => result.Say!.Args["why"]!.GetValue<string>();

    [Fact]
    public async Task A_slow_app_gets_each_letter_when_it_has_taken_the_one_before()
    {
        Box.Type("Dear Ana, ");
        Box.LagMs = _ => 90;
        var result = await Dictate("see you");
        Assert.Equal((ActionStatus.Done, true, "Dear Ana, see you"), (result.Status, result.Verified, Box.Text));
        Assert.Single(_fake.Input.Typed);
        Assert.Contains("slow box", string.Join(' ', _run.LogLines));
    }

    [Fact]
    public async Task Wrong_letters_are_taken_away_and_typed_once_more()
    {
        Box.Type("Dear Ana, . Yours, Krish");
        Box.Click("Dear Ana, ".Length);
        // Quick at the beginning, and then it is busy.
        Box.LagMs = came => came is > 3 and <= 9 ? 60 : 0;
        var result = await Dictate("see you");
        Assert.Equal((ActionStatus.Done, true, "Dear Ana, see you. Yours, Krish"), (result.Status, result.Verified, Box.Text));
        Assert.Equal(2, _fake.Input.Typed.Count);
        Assert.Equal(["Backspace"], _fake.Input.Pressed); // once, for exactly what was selected
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("Dear Ana, . Yours, Krish", Box.Text);
    }

    /// <summary>Half a second for a letter would be ten for a sentence: after the first one the rest goes in in one go.</summary>
    [Fact]
    public async Task In_a_very_slow_box_the_rest_is_pasted()
    {
        var clipboard = new TextInsertionTests.FakeClipboard();
        _fake.Insertion = new TextInsertion(clipboard) { RestoreAfter = TimeSpan.FromMilliseconds(30) };
        using var run = new TestExecutor(HandlerSet.Create(_fake.Platform with { Timings = FakePlatform.Fast with { ArriveWait = TimeSpan.FromSeconds(2) } }), screen: new StaticScreen(_fake.Screen));
        _fake.Input.OnPress = keys => { if (keys is [Key.Ctrl, Key.V]) Box.Type(clipboard.Text); };
        Box.LagMs = _ => 260;
        var result = await run.Executor.Run(Intents.Dictation("see you soon"));
        Assert.Equal((ActionStatus.Done, "see you soon"), (result.Status, Box.Text));
        Assert.Equal(["Ctrl+V"], _fake.Input.Pressed);
        await _fake.Insertion.SettledAsync();
        Assert.Equal("the user's own", clipboard.Text);
    }

    /// <summary>The second time it is pasted, where that is possible: a paste can't mix up letters. The clipboard is the user's own again afterwards.</summary>
    [Fact]
    public async Task The_second_time_it_is_pasted()
    {
        var clipboard = new TextInsertionTests.FakeClipboard();
        _fake.Insertion = new TextInsertion(clipboard) { RestoreAfter = TimeSpan.FromMilliseconds(30) };
        using var run = new TestExecutor(HandlerSet.Create(_fake.Platform), screen: new StaticScreen(_fake.Screen));
        _fake.Input.OnPress = keys => { if (keys is [Key.Ctrl, Key.V]) Box.Type(clipboard.Text); };
        Box.LagMs = came => came > 3 ? 60 : 0;
        var result = await run.Executor.Run(Intents.Dictation("see you"));
        Assert.Equal((ActionStatus.Done, "see you"), (result.Status, Box.Text));
        Assert.Equal(["Backspace", "Ctrl+V"], _fake.Input.Pressed);
        await _fake.Insertion.SettledAsync();
        Assert.Equal("the user's own", clipboard.Text);
    }

    /// <summary>Such as a box that changes what is typed into it.</summary>
    [Fact]
    public async Task Wrong_twice_it_says_so_and_scratch_that_takes_it_away()
    {
        Box.Type("Dear Ana, ");
        _fake.Input.AfterLetter = n =>
        {
            if (n != 5) return;
            Box.Press(Key.Backspace);
            Box.Type("e");
        };
        var result = await Dictate("see you");
        Assert.Equal((ActionStatus.Failed, "it came out with other letters twice", "Dear Ana, see eou"), (result.Status, Why(result), Box.Text));
        Assert.Equal(2, _fake.Input.Typed.Count); // and not a third time
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("Dear Ana, ", Box.Text);
    }

    /// <summary>Somebody types by hand at the same time: nobody knows any more whose letters those are, so none is touched.</summary>
    [Fact]
    public async Task What_may_be_the_users_own_stays()
    {
        Box.Type("Dear Ana, ");
        Box.LagMs = came => came is > 3 and <= 7 ? 60 : 0;
        _fake.Input.AfterLetter = n => { if (n == 3) Box.Type("k"); };
        var result = await Dictate("see you");
        Assert.Equal((ActionStatus.Failed, ActionErrors.NotChanged), (result.Status, result.Error));
        Assert.Contains("can’t tell which ones are mine", Why(result));
        var stands = Box.Text;
        Assert.Contains("k", stands);
        Assert.DoesNotContain("Backspace", _fake.Input.Pressed);
        // And neither does "scratch that".
        Assert.Equal((ActionStatus.Blocked, SayKeys.FailedNotBeforeCursor), (await Scratch() is var kept ? kept.Status : default, kept.Say!.Key));
        Assert.Equal(stands, Box.Text);
    }

    /// <summary>15:20:57 and 15:21:01: the check had failed, and then there was "nothing to delete".</summary>
    [Fact]
    public async Task Scratch_that_works_after_a_failed_check()
    {
        Box.Type("Dear Ana, ");
        _fake.Input.ByLetters = false;
        // It selects nothing, so it can't be put right; and then it can again.
        Box.CanSelect = false;
        _fake.Input.OnType = _ => Box.Press(Key.Backspace);
        var result = await Dictate("see you");
        Assert.Equal((ActionStatus.Failed, "Dear Ana, see yo"), (result.Status, Box.Text));
        Box.CanSelect = true;
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("Dear Ana, ", Box.Text);
    }

    /// <summary>17:04:44 and 17:05:13, in the search box of a web page: with the first letter the page put another box in its place.</summary>
    [Fact]
    public async Task Another_box_that_has_taken_the_place_of_the_first_counts()
    {
        var other = _fake.AddControl("Search for products", "Edit");
        other.Editor = new FakeEditor();
        _fake.Input.AfterLetter = n =>
        {
            if (n != 1) return;
            other.Editor.Type(Box.Text); // the page takes the letter along
            _fake.Tree.Focused = other;
        };
        var result = await Dictate("running shoes");
        Assert.Equal((ActionStatus.Done, true, "running shoes"), (result.Status, result.Verified, other.Editor.Text));
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("", other.Editor.Text);
    }

    /// <summary>The same words were there before, so "it holds them" says nothing.</summary>
    [Fact]
    public async Task Words_that_were_there_already_do_not_count_as_typed()
    {
        Box.Type("see you ");
        _fake.Body.TextValue = "see you ";
        _fake.Input.Into = () => null; // no key arrives
        _fake.Body.ValueSticks = false;
        var result = await Dictate("see you");
        Assert.Equal((ActionStatus.Failed, "the field does not show the text"), (result.Status, Why(result)));
    }

    [Theory]
    [InlineData("Dear Ana, ", "", "Dear Ana, uuuuuuu", "", "see you", "uuuuuuu")]
    [InlineData("Dear Ana, ", "!", "Dear Ana, uuuuuuu", "", "see you", null)] // something after it has changed, too
    [InlineData("Dear Ana, ", "", "Dear Ana, seek you", "", "see you", null)] // longer
    [InlineData("Dear Ana, ", "", "Dear Ana, see ykk", "", "see you", null)] // a letter that was not typed
    [InlineData("tttt", "", "tttttttt", "", "tent", "tttt")]
    [InlineData("Dear Ana, ", "", "Dear Bob, uuu", "", "see you", null)]
    public void What_is_its_own(string before, string after, string now, string afterNow, string typed, string? own) =>
        Assert.Equal(own, OwnText.Between(new CaretPlace(before, "", after), new CaretPlace(now, "", afterNow), typed));

    [Fact]
    public void In_a_long_text_only_what_is_clear_is_its_own()
    {
        var before = string.Concat(Enumerable.Range(0, 100).Select(i => $"{i} "))[..CaretPlace.Reach];
        string After(string text) => (before + text)[^CaretPlace.Reach..];
        Assert.Equal("uuuuuuu", OwnText.Between(new(before, "", ""), new(After("uuuuuuu"), "", ""), "see you"));
        Assert.True(OwnText.Stands(new(before, "", ""), new(After("see you"), "", ""), "see you"));
        Assert.False(OwnText.Stands(new(before, "", ""), new(After("uuuuuuu"), "", ""), "see you"));
        // All the same letter: nobody knows where the new ones begin.
        Assert.Null(OwnText.Between(new(new string('u', CaretPlace.Reach), "", ""), new(new string('u', CaretPlace.Reach), "", ""), "see you"));
    }
}
