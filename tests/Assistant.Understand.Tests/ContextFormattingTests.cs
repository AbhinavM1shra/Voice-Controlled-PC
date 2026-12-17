using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 15 Dec 2026: an email dictated into Word came out with "room 2 zero four", "9,876,543,210" for a
/// phone number, "$2.5 lakh" read as "$25 lakh", "SR 6 50", "Slim seven", "Doctor Sandeep" and
/// "amit.test at example.com". Each rule is decided from the words around it (formatting.yaml), and
/// each has prose that must stay as it is.
/// </summary>
public class ContextFormattingTests
{
    private static string Typed(string said) =>
        string.Join(" ", new Run(FakeApp.Word).SayAll(said + " | 0.95").Select(r => IntentArgs.Read<DictationArgs>(r.Intent!.Args).Text));

    private static string ListItem(string said) =>
        IntentArgs.Read<DictationArgs>(new Run(FakeApp.Word, ListState.Numbered).Say(said + " | 0.95").Intent!.Args).Text;

    [Fact]
    public void The_whole_email_as_the_recogniser_wrote_it()
    {
        const string heard = "The Review meeting is on 14th December at 3:30 PM in room 2 zero four, Block B. Please bring 12 copies of the report "
            + "and the budget of $2.5 lakh. Priya and Doctor Sandeep Choudhury will join us from Bagaluru. We will demo the ThinkPad X1 Carbon, "
            + "the Think System SR 6 50 and the Yuga Slim seven on Windows 11. The price is ₹129,990. "
            + "My number is 9,876,543,210 and my email is amit.test at example.com.";
        Assert.Equal("The Review meeting is on 14th December at 3:30 PM in room 204, Block B. Please bring 12 copies of the report "
            + "and the budget of ₹2.5 lakh. Priya and Dr. Sandeep Choudhury will join us from Bagaluru. We will demo the ThinkPad X1 Carbon, "
            + "the Think System SR650 and the Yuga Slim 7 on Windows 11. The price is ₹129,990. "
            + "My number is 9876543210 and my email is amit.test@example.com.", Typed(heard));
    }

    [Theory]
    // A. Digits read one at a time.
    [InlineData("in room 2 zero four", "In room 204.")]
    [InlineData("in room two zero four", "In room 204.")]
    [InlineData("in room two oh four", "In room 204.")]
    [InlineData("in room two four", "In room 24.")]
    [InlineData("flat double one five", "Flat 115.")]
    [InlineData("the PIN is four two four two", "The PIN is 4242.")]
    [InlineData("I have 2 or 3 ideas", "I have 2 or 3 ideas.")]
    [InlineData("two oh my god", "Two oh my god.")]
    [InlineData("Wake me at seven oh five am.", "Wake me at 7:05 AM.")]
    // B. Identifiers are never grouped.
    [InlineData("order 1,234,567 was shipped", "Order 1234567 was shipped.")]
    [InlineData("see page 3", "See page 3.")]
    // C. Phone numbers.
    [InlineData("My number is 9,876,543,210 and my email", "My number is 9876543210 and my email.")]
    [InlineData("My number is 9876543210", "My number is 9876543210.")]
    [InlineData("call me on 98765 43210", "Call me on 9876543210.")]
    [InlineData("my mobile is plus 91 98765 43210", "My mobile is +919876543210.")]
    [InlineData("my number is nine eight seven six five four three two one zero", "My number is 9876543210.")]
    // 17 Dec 2026 merge: the recogniser's figures stay as written (round 2 brief; 15 Dec live run: "5%" was typed
    // "five%", "Yoga Slim 7" "Yoga Slim seven"). This one and "I have 2 or 3 ideas" above expected words before the merge.
    [InlineData("call me at 5", "Call me at 5.")]
    [InlineData("The population is 9,876,543,210 people", "The population is 9,876,543,210 people.")]
    [InlineData("the number of people is 1,200,000", "The number of people is 1,200,000.")]
    // D. Model names.
    [InlineData("the Think System SR six fifty", "The Think System SR650.")]
    [InlineData("the Yoga Slim seven on Windows eleven", "The Yoga Slim 7 on Windows 11.")]
    [InlineData("the RTX 4090 is fast", "The RTX 4090 is fast.")]
    [InlineData("we use GPT 5 daily", "We use GPT 5 daily.")]
    // E. Lakh and crore are rupees.
    [InlineData("the budget of $2.5 lakh.", "The budget of ₹2.5 lakh.")]
    [InlineData("the budget of two point five lakh rupees", "The budget of ₹2.5 lakh.")]
    [InlineData("a budget of 5 crore dollars", "A budget of $5 crore.")]
    [InlineData("it costs 1,200 dollars", "It costs $1,200.")]
    // F. Titles.
    [InlineData("Ask Mister Sharma and Professor Rao", "Ask Mr. Sharma and Prof. Rao.")]
    [InlineData("the doctor said no", "The doctor said no.")]
    // G. Email addresses.
    [InlineData("my email is amit dot test at example dot com", "My email is amit.test@example.com.")]
    [InlineData("my email is amit at example.com", "My email is amit@example.com.")]
    [InlineData("write to first underscore last at example dot co dot in", "Write to first_last@example.co.in.")]
    [InlineData("we met at example.com yesterday", "We met at example.com yesterday.")]
    [InlineData("meet at home", "Meet at home.")]
    public void Written(string said, string typed) => Assert.Equal(typed, Typed(said));

    [Theory]
    // H. A list item the recogniser cut into short fragments is one phrase.
    [InlineData("Product. Demo.", "Product demo")]
    [InlineData("Questions.", "Questions")]
    [InlineData("Review the budget. Then send it to finance.", "Review the budget. Then send it to finance.")]
    [InlineData("Demo. AI tools.", "Demo AI tools")]
    public void List_items(string said, string typed) => Assert.Equal(typed, ListItem(said));
}
