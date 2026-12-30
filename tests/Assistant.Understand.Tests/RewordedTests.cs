using Assistant.Understand.Text;
using Xunit;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: orders as they are said in India, by people in a hurry and by angry ones, in the words the commands are written in.</summary>
public class RewordedTests
{
    [Theory]
    [InlineData("scroll little down", "scroll a little down")]
    [InlineData("off the bluetooth", "turn off bluetooth")]
    [InlineData("on the wifi", "turn on wifi")]
    [InlineData("chrome open", "open chrome")]
    [InlineData("this tab close", "close this tab")]
    [InlineData("volume increase", "turn the volume up")]
    [InlineData("again minimise this", "minimise this")]
    [InlineData("just fucking close this tab", "just close this tab")] // polite words are taken off elsewhere
    [InlineData("do one thing open chrome", "open chrome")]
    [InlineData("take a printout", "print this")]
    [InlineData("go upper level", "go up level")]
    [InlineData("scroll down slowly", "scroll down a little")]
    [InlineData("go forward again", "go forward")]
    [InlineData("turn the brightness all the way down", "set the brightness to minimum")]
    [InlineData("turn up the volume all the way up", "set the volume to full")]
    [InlineData("sign in to my account", "sign in")]
    [InlineData("what apps are open right now", "show all windows")]
    [InlineData("forward it ten seconds", "forward ten seconds")]
    [InlineData("make the volume low", "turn the volume down")]
    public void An_order_in_plainer_words(string said, string order) => Assert.Equal(order, Reworded.Order(said));

    [Theory]
    [InlineData("close this tab")]
    [InlineData("scroll down")]
    [InlineData("the last page of the book is torn")]
    [InlineData("type off the bluetooth")] // what is to be written stays as it is
    [InlineData("search for scroll little down")]
    [InlineData("send asha a message saying do one thing open chrome")]
    public void Other_words_stay_as_they_are(string said) => Assert.Null(Reworded.Order(said));
}
