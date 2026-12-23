namespace Assistant.Voice.Tests;

/// <summary>Talk and act (21 Dec 2026): the console's side of answers.</summary>
public class ChatConsoleTests
{
    [Fact]
    public void Speak_is_off_unless_asked_for()
    {
        Assert.False(VoiceOptions.Parse([]).Speak);
        Assert.True(VoiceOptions.Parse(["--speak"]).Speak);
    }

    [Theory]
    [InlineData("Paris.", 4.33)]
    [InlineData("I'm doing well, thanks for asking! How can I help you today?", 8.0)]
    public void An_answer_stays_long_enough_to_read(string answer, double seconds) =>
        Assert.Equal(seconds, VoiceSession.AnswerHold(answer).TotalSeconds, 2);

    [Fact]
    public void A_long_answer_stays_at_most_twenty_seconds() =>
        Assert.Equal(20, VoiceSession.AnswerHold(string.Join(' ', Enumerable.Repeat("word", 200))).TotalSeconds);
}
