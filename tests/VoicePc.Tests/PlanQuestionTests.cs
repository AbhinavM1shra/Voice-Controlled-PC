using NUnit.Framework;
using VoicePc.Feedback;

namespace VoicePc.Tests;

[TestFixture]
public class PlanQuestionTests
{
    [Test]
    public void AWholeReadBackBecomesOneChipPerStep()
    {
        var plan = PlanQuestion.Parse("Open notepad, type “hello”, then press Ctrl+S? Say yes or no.");
        Assert.That(plan.Steps, Is.EqualTo(new[] { "Open notepad", "Type “hello”", "Press Ctrl+S" }));
        Assert.That(plan.MoreSteps, Is.Zero);
        Assert.That(plan.Count, Is.EqualTo(3));
    }

    [Test]
    public void CommasInsideQuotesStayInTheirStep()
    {
        var plan = PlanQuestion.Parse("Type “hello, there”, then press Enter? Say yes or no.");
        Assert.That(plan.Steps, Is.EqualTo(new[] { "Type “hello, there”", "Press Enter" }));
    }

    [Test]
    public void FirstStepThenACountGivesOneNamedStep()
    {
        var plan = PlanQuestion.Parse("Open Notepad, then 2 more steps? Say yes or no.");
        Assert.That(plan.Steps, Is.EqualTo(new[] { "Open Notepad" }));
        Assert.That(plan.MoreSteps, Is.EqualTo(2));
        Assert.That(PlanQuestion.Parse("Click Send, then 1 more step? Say yes or no.").Count, Is.EqualTo(2));
    }

    [Test]
    public void AnythingElseIsOneStep()
    {
        Assert.That(PlanQuestion.Parse("Close the window? Say yes or no.").Steps, Is.EqualTo(new[] { "Close the window" }));
        Assert.That(PlanQuestion.Parse("Are you sure").Steps, Is.EqualTo(new[] { "Are you sure" }));
        Assert.That(PlanQuestion.Parse("  ").Count, Is.EqualTo(1));
    }
}
