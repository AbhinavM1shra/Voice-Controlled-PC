using NUnit.Framework;
using VoicePc.Activation.Input;

namespace VoicePc.Tests;

[TestFixture]
public class KeyShortcutTests
{
    private const int LCtrl = 0xA2, LAlt = 0xA4, V = 0x56;

    private static KeyEvent Down(int vk, nuint extra = 0) => new(vk, false, false, extra, TimeSpan.Zero);

    private static KeyEvent Up(int vk) => new(vk, true, false, 0, TimeSpan.Zero);

    [Test]
    public void FiresOnceAndSwallowsItsLastKey()
    {
        var s = KeyShortcut.Parse("ctrl+alt+v");
        Assert.That(s.Name, Is.EqualTo("Ctrl+Alt+V"));
        Assert.That(s.OnKey(Down(LCtrl)), Is.EqualTo((false, false)));
        Assert.That(s.OnKey(Down(LAlt)), Is.EqualTo((false, false)));
        Assert.That(s.OnKey(Down(V)), Is.EqualTo((true, true)));
        Assert.That(s.OnKey(Down(V)), Is.EqualTo((true, false))); // auto-repeat
        Assert.That(s.OnKey(Up(V)), Is.EqualTo((true, false)));
        s.OnKey(Up(LAlt));
        Assert.That(s.OnKey(Down(V)), Is.EqualTo((false, false))); // Ctrl+V stays the app's
    }

    [Test]
    public void AltGrAndOtherModifiersAreNotIt()
    {
        var s = KeyShortcut.Parse("ctrl+alt+v");
        s.OnKey(Down(LCtrl));
        s.OnKey(Down(KeyNames.RightAlt));
        Assert.That(s.OnKey(Down(V)).Fired, Is.False);
        s.OnKey(Up(KeyNames.RightAlt));
        s.OnKey(Down(LAlt));
        s.OnKey(Down(KeyNames.LeftShift));
        Assert.That(s.OnKey(Down(V)).Fired, Is.False);
    }

    [Test]
    public void OurOwnInputIsIgnored()
    {
        var s = KeyShortcut.Parse("ctrl+v");
        s.OnKey(Down(LCtrl));
        Assert.That(s.OnKey(Down(V, InputMarker.Value)), Is.EqualTo((false, false)));
    }

    [TestCase("v")]
    [TestCase("shift+v")]
    [TestCase("ctrl+")]
    [TestCase("ctrl+nokey")]
    public void NotAShortcut(string text) => Assert.Throws<ArgumentException>(() => KeyShortcut.Parse(text));
}
