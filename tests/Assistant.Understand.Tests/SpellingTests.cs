using Assistant.Understand.Commands;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: the quick way to compare a spoken name with every name on a page gives what the slow one gives.</summary>
public class SpellingTests
{
    [Fact]
    public void The_quick_distance_is_the_same_as_letter_by_letter()
    {
        var random = new Random(29);
        for (var round = 0; round < 4000; round++)
        {
            var (a, b) = (Made(random.Next(0, round % 10 == 0 ? 90 : 20)), Made(random.Next(0, 60)));
            Assert.Equal(Spelling.ByLetters(a, b), new Spelling(a).Distance(b));
        }

        // Now and then with a letter that is no plain one.
        string Made(int length) => string.Concat(Enumerable.Range(0, length).Select(_ => "abcde 12é"[random.Next(random.Next(20) == 0 ? 9 : 8)]));
    }

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("", "abc", 3)]
    [InlineData("save", "", 4)]
    [InlineData("sand", "send", 1)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123", "012345678901234567890123456789012345678901234567890123456789012", 1)]
    public void Letters_to_change(string a, string b, int letters) => Assert.Equal(letters, new Spelling(a).Distance(b));
}
