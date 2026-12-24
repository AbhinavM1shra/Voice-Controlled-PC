using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Fixes 1, step 4 (24 Dec 2026): a gesture that is switched off says so, once.</summary>
public sealed partial class LaneChoicesTests
{
    [Fact]
    public void A_gesture_that_is_off_says_so_once_and_still_does_nothing()
    {
        var lane = Start(new GestureChoices { Head = false }.ForTheLane, LogFile);
        var off = new List<string>();
        lane.News += news => { if (news.Kind == LaneNewsKind.GestureIsOff) off.Add(news.Gesture); };
        var on = GestureNames.AtFirst.Split(' ');
        foreach (var name in All.Keys)
        {
            Show(lane, All[name].Face, All[name].Hand);
            if (!on.Contains(name)) Assert.DoesNotContain(_done, i => All[name].Does(i));
            _done.Clear();
        }
        // The head tilts and the mouth moves all day without meaning anything, and an L is too close to one finger.
        string[] silent = ["tilt", "mouth_left", "mouth_right", "thumb_and_finger"];
        Assert.Equal(All.Keys.Except(on).Except(silent), off);

        foreach (var name in All.Keys) Show(lane, All[name].Face, All[name].Hand);
        Assert.Equal(All.Count - on.Length - silent.Length, off.Count);
        Assert.Equal(off.Select(g => $"{g} was shown, and is off"), Changes().Select(c => c.Why).Where(w => w.EndsWith("is off", StringComparison.Ordinal)));
    }

    /// <summary>What is off only gets a sentence: the gesture that comes right after it is as quick as ever.</summary>
    [Fact]
    public void It_does_not_make_another_gesture_wait()
    {
        long Took(string[] on, string first)
        {
            var lane = Start(Only(on));
            Show(lane, NoFace, All[first].Hand);
            _done.Clear();
            var start = _clock.NowMs;
            while (!_done.Any(All["thumbs_up"].Does) && _clock.NowMs < start + 5000)
            {
                Feed(lane, Look(0), All["thumbs_up"].Hand(_clock.NowMs - start));
                _clock.NowMs += 33;
            }
            return _clock.NowMs - start;
        }
        foreach (var sign in (string[])["two_fingers", "four_fingers", "rock_sign", "call_me", "little_finger"])
            Assert.Equal(Took(["thumbs_up", sign], sign), Took(["thumbs_up"], sign));
    }

    [Fact]
    public void With_all_of_the_hands_off_nothing_is_said_about_them()
    {
        var lane = Start(new GestureChoices { Head = false }.ForTheLane);
        lane.Use(new GestureChoices { Head = false, Hands = false }.ForTheLane);
        var off = new List<string>();
        lane.News += news => { if (news.Kind == LaneNewsKind.GestureIsOff) off.Add(news.Gesture); };
        Show(lane, NoFace, All["two_fingers"].Hand);
        Show(lane, NoFace, All["rock_sign"].Hand);
        Assert.Equal([], off);
        // While gestures are off by voice, too.
        lane.Use(new GestureChoices { Head = false }.ForTheLane);
        lane.Command(VisionCommand.GesturesOff, "test");
        Show(lane, NoFace, All["two_fingers"].Hand);
        Show(lane, All["double_blink"].Face, NoHand);
        Assert.Equal([], off);
        lane.Command(VisionCommand.GesturesOn, "test");
        Show(lane, NoFace, All["two_fingers"].Hand);
        Assert.Equal(["two_fingers"], off);
    }
}
