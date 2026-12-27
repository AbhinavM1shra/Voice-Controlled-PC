using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Fixes 2, point 2 (27 Dec 2026): raised eyebrows click also while others speak, and what holds them back is said.</summary>
public sealed partial class LaneChoicesTests
{
    private static Func<long, FaceObservation?> Talking(string gesture) => t =>
    {
        var face = t < 1200 ? Look(0) : All[gesture].Face(t)!;
        foreach (var name in (string[])["jawOpen", "mouthFunnel", "mouthLowerDownLeft"]) face.Blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, name)] = (float)(0.1 + 0.1 * Math.Sin(t / 60.0));
        return face;
    };

    [Fact]
    public async Task Eyebrows_click_while_others_speak_and_not_while_the_user_does()
    {
        var lane = Start(Only("raise_eyebrows"), LogFile);
        var held = new List<LaneNews>();
        lane.News += news => { if (news.Kind == LaneNewsKind.GestureHeld) held.Add(news); };
        lane.SpeechStarted(); // somebody in the room, all the time
        Show(lane, t => t < 1200 ? Look(0) : All["raise_eyebrows"].Face(t), NoHand);
        Assert.Contains(_done, i => All["raise_eyebrows"].Does(i));
        Assert.Empty(held);
        _done.Clear();

        Show(lane, Talking("raise_eyebrows"), NoHand);
        Assert.Empty(_done);
        Assert.Equal(("raise_eyebrows", GestureSuppressed.Speaking), (Assert.Single(held).Gesture, held[0].HeldBy));
        // People raise their eyebrows when they talk: it is not said each time.
        Show(lane, Talking("raise_eyebrows"), NoHand);
        Assert.Single(held);

        // The log has how the head was turned, because "turned away" alone did not say by how much.
        lane.SpeechEnded();
        Show(lane, t => All["raise_eyebrows"].Face(t)! with { Pose = new HeadPose(40, 0, 0) { Turned = 40 } }, NoHand);
        Assert.Equal(GestureSuppressed.FaceTurnedAway, held[^1].HeldBy);
        await lane.DisposeAsync();
        var line = File.ReadAllLines(LogFile).Select(l => JsonNode.Parse(l)!).Last(l => l["reason"]?.GetValue<string>() == "face_turned_away");
        Assert.Equal((40, 40), (line["head"]!["turned"]!.GetValue<int>(), line["head"]!["yaw"]!.GetValue<int>()));
    }

    /// <summary>Point 7: a page that is at its end, and a hand that was there when the camera opened.</summary>
    [Fact]
    public void One_finger_does_not_scroll_for_ever()
    {
        var lane = Start(Only("one_finger"));
        lane.LooksAtOnce = true;
        lane.LookAtWindow = (_, _) => new byte[16_000]; // nothing there moves
        var told = new List<string>();
        lane.News += news => told.Add(news.Action);
        // The camera has just opened, and there it is already.
        for (var end = _clock.NowMs + 6000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), All["one_finger"].Hand(2000));
        Assert.Empty(_done);
        for (var end = _clock.NowMs + 2000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), null);
        // And now it is raised for it.
        for (var end = _clock.NowMs + 8000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), All["one_finger"].Hand(2000));
        Assert.InRange(_done.Count, 4, 30); // until 27 Dec 2026 more than 80
        Assert.Contains("scroll_end", told);
        var steps = _done.Count;
        for (var end = _clock.NowMs + 1500; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), null);
        for (var end = _clock.NowMs + 1000; _clock.NowMs < end; _clock.NowMs += 33) Feed(lane, Look(0), All["one_finger"].Hand(2000));
        Assert.True(_done.Count > steps);
    }

    /// <summary>With the talk key held it is the user's own voice, whatever the mouth does.</summary>
    [Fact]
    public void With_the_talk_key_held_nothing_clicks()
    {
        var lane = Start(Only("raise_eyebrows"));
        lane.TalkKeyHeld = () => true;
        Show(lane, t => t < 1200 ? Look(0) : All["raise_eyebrows"].Face(t), NoHand);
        Assert.Empty(_done);
    }
}
