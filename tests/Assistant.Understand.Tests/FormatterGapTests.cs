using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Formatter cases fixed on 13 Dec 2026 (formatting.yaml), through the whole of Part 2.</summary>
public class FormatterGapTests
{
    private static string Typed(string said) =>
        IntentArgs.Read<DictationArgs>(Assert.Single(new Run(FakeApp.Word).SayAll(said + " | 0.95")).Intent!.Args).Text;

    [Theory]
    [InlineData("We sold 2,000 units in Q4.", "We sold 2,000 units in Q4.")]
    [InlineData("in March twenty twenty six", "In March 2026.")]
    [InlineData("you may one day see", "You may one day see.")]
    [InlineData("on May 5", "On May 5.")]
    [InlineData("Meet at 3 p.m. tomorrow.", "Meet at 3 PM tomorrow.")]
    [InlineData("meet at 3:30 p.m.", "Meet at 3:30 PM.")]
    [InlineData("it cost two pounds", "It cost £2.")]
    [InlineData("he paid two pounds fifty pence", "He paid £2.50.")]
    [InlineData("the bag weighs two pounds", "The bag weighs 2 pounds.")]
    [InlineData("a hundred percent sure", "100% sure.")]
    [InlineData("a million dollars", "$1 million.")]
    [InlineData("a hundred kilometres per hour", "100 km/h.")]
    [InlineData("a hundred people", "A hundred people.")]
    public void Written(string said, string typed) => Assert.Equal(typed, Typed(said));
}
