using NUnit.Framework;
using VoicePc.Activation.Input;

namespace VoicePc.Tests;

[TestFixture]
public class PushToTalkKeyTests
{
    private const int Talk = KeyNames.RightShift; // the default talk key
    private const int LShift = KeyNames.LeftShift;
    private const int LCtrl = 0xA2;
    private const int LetterA = 0x41;
    private const int LetterI = 0x49;
    private const int VkPacket = 0xE7; // what a low-level hook sees for a KEYEVENTF_UNICODE character

    private PushToTalkKey key = null!;
    private List<string> log = null!;

    [SetUp]
    public void SetUp()
    {
        key = new PushToTalkKey();
        log = [];
        Attach(key, log);
    }

    private static void Attach(PushToTalkKey k, List<string> into)
    {
        k.Pressed += (t, shift) => into.Add($"down {t.TotalMilliseconds:F0}{(shift ? " shift" : "")}");
        k.Released += t => into.Add($"up {t.TotalMilliseconds:F0}");
        k.Interrupted += t => into.Add($"interrupted {t.TotalMilliseconds:F0}");
        k.DoubleTapped += t => into.Add($"double {t.TotalMilliseconds:F0}");
    }

    private static KeyEvent Down(int vk, double ms, bool injected = false, nuint extra = 0) =>
        new(vk, false, injected, extra, TimeSpan.FromMilliseconds(ms));

    private static KeyEvent Up(int vk, double ms, bool injected = false, nuint extra = 0) =>
        new(vk, true, injected, extra, TimeSpan.FromMilliseconds(ms));

    [Test]
    public void TheDefaultTalkKeyIsRightShift()
    {
        Assert.That(new PushToTalkOptions().VirtualKey, Is.EqualTo(0xA1));
        Assert.That(KeyNames.Describe(key.Options.VirtualKey), Is.EqualTo("RightShift"));
    }

    private void Confirming()
    {
        key = new PushToTalkKey(new PushToTalkOptions { ConfirmDiscardAfter = TimeSpan.FromSeconds(15) });
        log = [];
        Attach(key, log);
        key.DiscardAsked += t => log.Add($"asked {t.TotalMilliseconds:F0}");
        key.OnKey(Down(Talk, 0));
    }

    [Test]
    public void AKeyDuringALongPressAsksAndASecondOneDiscards()
    {
        Confirming();
        key.OnKey(Down(LetterA, 20000));
        key.OnKey(Down(LetterA, 20500)); // its auto-repeat is not a second press
        key.OnKey(Up(LetterA, 20600));
        Assert.That(log, Is.EqualTo(new[] { "down 0", "asked 20000" }));

        key.OnKey(Down(LetterA, 21000));
        key.OnKey(Up(Talk, 22000));
        Assert.That(log, Is.EqualTo(new[] { "down 0", "asked 20000", "interrupted 21000" }));
    }

    [Test]
    public void OneStrayKeyInALongPressLosesNothing()
    {
        Confirming();
        key.OnKey(Down(LetterA, 20000));
        key.OnKey(Up(LetterA, 20100));
        key.OnKey(Down(LetterI, 24000)); // too late to confirm: it asks again
        key.OnKey(Up(Talk, 25000));
        Assert.That(log, Is.EqualTo(new[] { "down 0", "asked 20000", "asked 24000", "up 25000" }));
    }

    [Test]
    public void AShortPressIsDiscardedAtOnceAsBefore()
    {
        Confirming();
        key.OnKey(Down(LetterA, 3000));
        Assert.That(log, Is.EqualTo(new[] { "down 0", "interrupted 3000" }));
    }

    [Test]
    public void PressAndReleaseWithAutoRepeatIgnored()
    {
        Assert.That(key.OnKey(Down(Talk, 0)), Is.True);   // swallowed
        Assert.That(key.OnKey(Down(Talk, 500)), Is.True); // auto-repeat
        Assert.That(key.OnKey(Down(Talk, 530)), Is.True);
        Assert.That(key.OnKey(Up(Talk, 900)), Is.True);

        Assert.That(log, Is.EqualTo(new[] { "down 0", "up 900" }));
        Assert.That(key.IsHeld, Is.False);
    }

    [Test]
    public void OtherKeysPassThrough()
    {
        Assert.That(key.OnKey(Down(LetterA, 0)), Is.False);
        Assert.That(key.OnKey(Up(LetterA, 50)), Is.False);
        Assert.That(log, Is.Empty);
    }

    [Test]
    public void TheTalkKeyItselfDoesNotCountAsShift()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Up(Talk, 900));

        Assert.That(log[0], Is.EqualTo("down 0"));
    }

    [Test]
    public void TheOtherShiftHeldAtPressIsReported()
    {
        key.OnKey(Down(LShift, 0));
        key.OnKey(Down(Talk, 100));
        key.OnKey(Up(LShift, 200));
        key.OnKey(Up(Talk, 900));

        Assert.That(log, Is.EqualTo(new[] { "down 100 shift", "up 900" }));
    }

    [Test]
    public void EitherShiftCountsForANonShiftTalkKey()
    {
        var ctrlKey = new PushToTalkKey(new PushToTalkOptions { VirtualKey = KeyNames.RightCtrl });
        var ctrlLog = new List<string>();
        Attach(ctrlKey, ctrlLog);

        ctrlKey.OnKey(Down(KeyNames.RightShift, 0));
        ctrlKey.OnKey(Down(KeyNames.RightCtrl, 100));
        ctrlKey.OnKey(Up(KeyNames.RightCtrl, 900));

        Assert.That(ctrlLog[0], Is.EqualTo("down 100 shift"));
    }

    [Test]
    public void TypingWhileTheTalkKeyIsHeldInterruptsThePress()
    {
        key.OnKey(Down(Talk, 0));
        Assert.That(key.OnKey(Down(LetterA, 80)), Is.False); // the letter still reaches the app
        key.OnKey(Up(LetterA, 120));
        key.OnKey(Down(LetterI, 150)); // a second letter changes nothing
        Assert.That(key.OnKey(Up(Talk, 200)), Is.True); // the key-up is still swallowed

        Assert.That(log, Is.EqualTo(new[] { "down 0", "interrupted 80" }));
        Assert.That(key.IsHeld, Is.False);
    }

    [Test]
    public void ModifiersDoNotInterruptThePress()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Down(LCtrl, 100));
        key.OnKey(Up(LCtrl, 200));
        key.OnKey(Down(LShift, 300));
        key.OnKey(Up(LShift, 400));
        key.OnKey(Up(Talk, 900));

        Assert.That(log, Is.EqualTo(new[] { "down 0", "up 900" }));
    }

    [Test]
    public void OurOwnInjectedInputNeverTriggersTalk()
    {
        Assert.That(key.OnKey(Down(Talk, 0, injected: true, extra: InputMarker.Value)), Is.False);
        Assert.That(key.OnKey(Up(Talk, 50, injected: true, extra: InputMarker.Value)), Is.False);
        Assert.That(log, Is.Empty);
    }

    [Test]
    public void OurOwnInjectedTypingNeverInterruptsThePress()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Down(LetterA, 100, injected: true, extra: InputMarker.Value));
        key.OnKey(Up(Talk, 900));

        Assert.That(log, Is.EqualTo(new[] { "down 0", "up 900" }));
    }

    [Test]
    public void InjectedTypingWithoutOurMarkerDoesNotInterruptThePress()
    {
        // Another tool's typing, or the assistant's own sent without InputMarker.Value (FlaUI's
        // Keyboard always sends GetMessageExtraInfo()): not the user typing.
        key.OnKey(Down(Talk, 0));
        Assert.That(key.OnKey(Down(VkPacket, 100, injected: true)), Is.False); // a KEYEVENTF_UNICODE character
        key.OnKey(Up(VkPacket, 110, injected: true));
        key.OnKey(Down(LetterA, 140, injected: true));
        key.OnKey(Up(LetterA, 150, injected: true));
        key.OnKey(Up(Talk, 900));

        Assert.That(log, Is.EqualTo(new[] { "down 0", "up 900" }));
    }

    [Test]
    public void PhysicalTypingStillInterruptsAfterInjectedKeys()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Down(VkPacket, 100, injected: true));
        key.OnKey(Up(VkPacket, 110, injected: true));
        key.OnKey(Down(LetterA, 300));
        key.OnKey(Up(Talk, 900));

        Assert.That(log, Is.EqualTo(new[] { "down 0", "interrupted 300" }));
    }

    [Test]
    public void InjectedKeysBetweenTwoTapsStillMakeADoubleTap()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Up(Talk, 120));
        key.OnKey(Down(VkPacket, 200, injected: true)); // the assistant still typing the last sentence
        key.OnKey(Up(VkPacket, 210, injected: true));
        key.OnKey(Down(Talk, 300));
        key.OnKey(Up(Talk, 420));

        Assert.That(log, Does.Contain("double 420"));
    }

    [Test]
    public void InjectedInputFromAssistiveToolsIsAcceptedByDefault()
    {
        key.OnKey(Down(Talk, 0, injected: true));
        key.OnKey(Up(Talk, 600, injected: true));
        Assert.That(log, Is.EqualTo(new[] { "down 0", "up 600" }));

        var strict = new PushToTalkKey(new PushToTalkOptions { AcceptInjected = false });
        int presses = 0;
        strict.Pressed += (_, _) => presses++;
        strict.OnKey(Down(Talk, 0, injected: true));
        Assert.That(presses, Is.EqualTo(0));
    }

    [Test]
    public void DoubleTapTogglesHandsFree()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Up(Talk, 120));
        key.OnKey(Down(Talk, 300));
        key.OnKey(Up(Talk, 420));

        Assert.That(log, Does.Contain("double 420"));
    }

    [Test]
    public void SlowOrLongTapsAreNotADoubleTap()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Up(Talk, 120));
        key.OnKey(Down(Talk, 900)); // second tap too late
        key.OnKey(Up(Talk, 1000));
        key.OnKey(Down(Talk, 1100));
        key.OnKey(Up(Talk, 2000)); // a hold, not a tap

        Assert.That(log.Any(l => l.StartsWith("double", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void CapitalsTypedWithTheTalkKeyAreNotADoubleTap()
    {
        // "I Am" typed quickly with Right Shift out of habit.
        key.OnKey(Down(Talk, 0));
        key.OnKey(Down(LetterI, 50));
        key.OnKey(Up(LetterI, 90));
        key.OnKey(Up(Talk, 120));
        key.OnKey(Down(Talk, 300));
        key.OnKey(Down(LetterA, 330));
        key.OnKey(Up(LetterA, 360));
        key.OnKey(Up(Talk, 400));

        Assert.That(log.Any(l => l.StartsWith("double", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void APressUsedForTypingIsNeverTheFirstTap()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Down(LetterI, 50)); // Right Shift + I
        key.OnKey(Up(LetterI, 90));
        key.OnKey(Up(Talk, 120));
        key.OnKey(Down(Talk, 300)); // then one quick tap
        key.OnKey(Up(Talk, 400));

        Assert.That(log.Any(l => l.StartsWith("double", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void TypingBetweenTwoTapsBreaksTheDoubleTap()
    {
        key.OnKey(Down(Talk, 0));
        key.OnKey(Up(Talk, 100));
        key.OnKey(Down(LetterA, 200));
        key.OnKey(Up(LetterA, 230));
        key.OnKey(Down(Talk, 300));
        key.OnKey(Up(Talk, 400));

        Assert.That(log.Any(l => l.StartsWith("double", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void StuckKeyIsReleasedByTheWatchdog()
    {
        key.OnKey(Down(Talk, 0));

        Assert.That(key.CheckStuck(TimeSpan.FromSeconds(30)), Is.False);
        Assert.That(key.CheckStuck(TimeSpan.FromMinutes(3)), Is.True);
        Assert.That(key.IsHeld, Is.False);
        Assert.That(log[^1], Is.EqualTo("up 180000"));
    }

    [Test]
    public void LostKeyUpIsCaughtWhenAutoRepeatStops()
    {
        // As on 6 Dec: the key auto-repeats while held, then a Windows prompt swallows its key-up.
        var lost = new List<double>();
        key.KeyUpLost += t => lost.Add(t.TotalMilliseconds);
        key.OnKey(Down(Talk, 0));
        for (int ms = 500; ms <= 8000; ms += 33)
        {
            key.OnKey(Down(Talk, ms)); // auto-repeat
        }

        Assert.That(key.CheckStuck(TimeSpan.FromMilliseconds(8500)), Is.False, "repeats only just stopped");
        Assert.That(key.CheckStuck(TimeSpan.FromMilliseconds(9600)), Is.True);
        Assert.That(key.IsHeld, Is.False);
        Assert.That(lost, Is.EqualTo(new[] { 7991.0 })); // at the last repeat, not when the watchdog noticed
        Assert.That(log, Is.EqualTo(new[] { "down 0", "up 7991" }));

        key.OnKey(Up(Talk, 20000)); // the real key-up, if it ever turns up, is ignored
        Assert.That(log, Has.Count.EqualTo(2));
    }

    [Test]
    public void HeldKeyThatNeverRepeatsIsLeftToMaxHold()
    {
        // No auto-repeat at all (Filter Keys with repeat off, some remote sessions): do not guess.
        key.OnKey(Down(Talk, 0));
        Assert.That(key.CheckStuck(TimeSpan.FromSeconds(60)), Is.False);
        Assert.That(key.IsHeld, Is.True);
    }

    [Test]
    public void AnotherKeyTakingOverTheRepeatDoesNotEndThePress()
    {
        // Left Shift pressed during a long press: Windows now repeats Left Shift, not the talk key.
        key.OnKey(Down(Talk, 0));
        for (int ms = 500; ms <= 2000; ms += 33)
        {
            key.OnKey(Down(Talk, ms));
        }
        key.OnKey(Down(LShift, 2100));
        for (int ms = 2600; ms <= 6000; ms += 33)
        {
            key.OnKey(Down(LShift, ms));
        }

        Assert.That(key.CheckStuck(TimeSpan.FromSeconds(6)), Is.False);
        Assert.That(key.IsHeld, Is.True);
    }

    [Test]
    public void SuppressionCanBeTurnedOff()
    {
        var passThrough = new PushToTalkKey(new PushToTalkOptions { Suppress = false });
        Assert.That(passThrough.OnKey(Down(Talk, 0)), Is.False);
    }

    [TestCase("RightShift", 0xA1)]
    [TestCase("rshift", 0xA1)]
    [TestCase("LeftShift", 0xA0)]
    [TestCase("RightCtrl", 0xA3)]
    [TestCase("rctrl", 0xA3)]
    [TestCase("RightAlt", 0xA5)]
    [TestCase("CapsLock", 0x14)]
    [TestCase("F9", 0x78)]
    [TestCase("F24", 0x87)]
    [TestCase("0xA3", 0xA3)]
    public void KeyNamesParse(string name, int expected)
    {
        Assert.That(KeyNames.Parse(name), Is.EqualTo(expected));
    }

    [Test]
    public void UnknownKeyNamesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => KeyNames.Parse("Hyper"));
        Assert.That(KeyNames.TryParse("F25", out _), Is.False);
        Assert.That(KeyNames.Describe(0x78), Is.EqualTo("F9"));
        Assert.That(KeyNames.Describe(KeyNames.RightCtrl), Is.EqualTo("RightCtrl"));
        Assert.That(KeyNames.Describe(KeyNames.RightShift), Is.EqualTo("RightShift"));
        Assert.That(KeyNames.Describe(KeyNames.LeftShift), Is.EqualTo("LeftShift"));
    }

    [Test]
    public void TheShiftEscapeIsTheOtherShiftForAShiftTalkKey()
    {
        Assert.That(KeyNames.WithShift(KeyNames.RightShift), Is.EqualTo("LeftShift+RightShift"));
        Assert.That(KeyNames.WithShift(KeyNames.RightCtrl), Is.EqualTo("Shift+RightCtrl"));
    }

    [Test]
    public void ShiftTalkKeysPauseTheShortcutsTheyWouldSetOff()
    {
        Assert.That(ShiftShortcuts.SetOffBy(KeyNames.RightShift), Is.EqualTo((true, true)));
        Assert.That(ShiftShortcuts.SetOffBy(KeyNames.LeftShift), Is.EqualTo((true, false)));
        Assert.That(ShiftShortcuts.SetOffBy(KeyNames.RightCtrl), Is.EqualTo((false, false)));
    }

    [Test]
    public void ShortcutFlagsArePausedOnlyWhenTheFeatureIsOffAndRestoredExactly()
    {
        // Windows defaults with the feature off: available (0x2), hotkey (0x4), confirm (0x8), sound (0x10).
        const uint defaults = 0x2 | 0x4 | 0x8 | 0x10;
        uint paused = ShiftShortcuts.Paused(defaults);
        Assert.That(paused, Is.EqualTo(0x2u | 0x10u));
        Assert.That(ShiftShortcuts.Restored(paused, defaults), Is.EqualTo(defaults));

        // Feature in use: leave it alone.
        Assert.That(ShiftShortcuts.Paused(defaults | ShiftShortcuts.FeatureOn), Is.EqualTo(defaults | ShiftShortcuts.FeatureOn));

        // Shortcut already off: nothing to put back.
        Assert.That(ShiftShortcuts.Restored(0x2, 0x2), Is.EqualTo(0x2u));
    }
}
