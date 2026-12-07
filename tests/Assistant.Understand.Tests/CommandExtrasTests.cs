using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Extra words around a command: leading fillers and polite words, and a trailing
/// "on / in [the] &lt;focused app&gt;". Also "close app".
/// </summary>
public class CommandExtrasTests
{
    private static string Reason(Intent intent) => intent.Args["reason"]!.GetValue<string>();

    [Theory]
    [InlineData("umm, click send | 0.95")]
    [InlineData("please click send | 0.95")]
    [InlineData("um please click send | 0.95")]
    [InlineData("click send on outlook | 0.95")]
    [InlineData("click send in the outlook | 0.95")]
    [InlineData("please click send on outlook | 0.95")]
    public void Extra_words_still_click_send_in_a_text_field(string line)
    {
        var (decision, intent) = new Run().Say(line);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.True(decision.Checks.SaidAlone);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Fact]
    public void Normalized_text_and_heard_words_are_unchanged()
    {
        var (decision, _) = new Run().Say("umm, click send | 0.95");
        Assert.Equal("umm click send", decision.NormalizedText);
    }

    [Fact]
    public void Works_in_command_mode_and_in_other_apps()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        Assert.Equal(IntentAction.Invoke, run.Say("please click send | 0.95").Intent!.Action);

        var word = new Run(FakeApp.Word).Say("click bold in word | 0.95").Intent!;
        Assert.Equal(IntentKind.Command, word.Kind);
        Assert.Equal("Bold", word.Target!.Name);
    }

    [Theory]
    [InlineData("click send on whatsapp | 0.95", "Click send on whatsapp.")]    // another app: not ignored
    [InlineData("please send the report | 0.95", "Please send the report.")]  // no command left
    [InlineData("please | 0.95", "Please.")]
    [InlineData("type please click send | 0.95", "Please click send.")]       // escape wins
    public void These_stay_dictation(string line, string typed)
    {
        var (decision, intent) = new Run().Say(line);
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(typed, intent!.Args["text"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("click send please | 0.95")]
    [InlineData("please click send please | 0.95")]
    [InlineData("click send on outlook please | 0.95")]
    public void Polite_word_at_the_end_is_skipped_too(string line)
    {
        var intent = new Run().Say(line).Intent!;
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Theory]
    [InlineData("click here | 0.95", "Click here.")]
    [InlineData("click submit | 0.95", "Click submit.")]
    public void In_a_text_field_a_click_that_fits_no_control_is_typed(string line, string typed)
    {
        var (decision, intent) = new Run().Say(line);
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.True(decision.Checks.SaidAlone);   // the phrase was whole; the screen had no such control
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Equal(typed, intent.Args["text"]!.GetValue<string>());
    }

    [Fact]
    public void In_command_mode_a_click_that_fits_no_control_is_kind_none()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (decision, intent) = run.Say("click over there | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal("over there", intent.Args["control_query"]!.GetValue<string>());

        var forced = new Run().Say("command click over there | 0.95").Intent!;
        Assert.Equal(IntentKind.None, forced.Kind);
    }

    [Fact]
    public void Two_close_controls_still_ask()
    {
        // Example E's case: "sent" fits both Send and Sent Items, so it is a clarify, not typed.
        var intent = new Run().Say("click sent | 0.94").Intent!;
        Assert.Equal(IntentKind.Clarify, intent.Kind);
    }

    [Fact]
    public void Another_app_is_still_kind_none_in_command_mode()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var intent = run.Say("click send on whatsapp | 0.95").Intent!;
        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal("not_said_alone", Reason(intent));
        Assert.Equal("click send on whatsapp", intent.Args["heard"]!.GetValue<string>());
    }

    [Fact]
    public void Only_fillers_still_type_nothing()
    {
        var (decision, intent) = new Run().Say("umm uh | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Theory]
    [InlineData("close app | 0.95")]
    [InlineData("close the app | 0.95")]
    [InlineData("close this app | 0.95")]
    [InlineData("please close app | 0.95")]
    public void Close_app_closes_the_focused_window(string line)
    {
        var (decision, intent) = new Run().Say(line);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.CloseWindow, intent!.Action);
    }
}
