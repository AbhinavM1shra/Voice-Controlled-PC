using NAudio.Wave;
using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Tests;

/// <summary>28 Dec 2026: the stand-in for the microphone with which the running app is tested from sound to action.</summary>
[TestFixture]
public class FileMicrophoneTests
{
    private readonly List<string> files = [];

    [TearDown]
    public void DeleteFiles() => files.ForEach(File.Delete);

    [Test]
    public async Task Hears_each_file_in_turn_under_the_noise_of_a_quiet_room()
    {
        string first = Wav(TestAudio.Sine(440, 0.3, 16000, 0.4)), second = Wav(TestAudio.Sine(440, 0.2, 16000, 0.1));
        var packets = new List<CapturePacket>();
        using var microphone = new FileMicrophone();
        microphone.PacketCaptured += packets.Add;
        microphone.Start();
        await Task.Delay(200);
        var heard = microphone.HearAsync(first);
        await microphone.HearAsync(second);
        Assert.That(heard.IsCompletedSuccessfully, "the first file is over before the second begins");
        await Task.Delay(200);
        microphone.Stop();

        Assert.That(packets.Select(p => p.SampleRate).Distinct(), Is.EqualTo(new[] { 16000 }));
        var steps = packets.Zip(packets.Skip(1), (a, b) => (b.Timestamp - a.Timestamp).TotalMilliseconds).ToList();
        Assert.That(steps, Is.All.EqualTo(20).Within(0.01), "without a gap, as from a device");
        var levels = packets.Select(p => 20 * Math.Log10(TestAudio.Rms(p.Samples))).ToList();
        Assert.That(levels.Min(), Is.EqualTo(FileMicrophone.RoomDbfs).Within(2), "never digitally silent");
        Assert.That(levels.Count(l => l > -14), Is.EqualTo(15).Within(1), "0.3 s of the louder file");
        Assert.That(levels.Count(l => l is > -26 and <= -14), Is.EqualTo(10).Within(2), "0.2 s of the quieter one");
        Assert.That(levels.FindLastIndex(l => l > -14), Is.LessThan(levels.FindLastIndex(l => l > -26)));
    }

    [Test]
    public async Task Two_commands_with_the_talk_key_held_for_each_are_two_utterances()
    {
        string said = Wav([.. TestAudio.Silence(0.15), .. TestAudio.Sine(440, 0.4, 16000, 0.3), .. TestAudio.Silence(0.1)]);
        var activation = new ActivationController();
        var microphone = new FileMicrophone();
        var events = new List<SpeechEvent>();
        var host = new ListeningHost(microphone, new EnergyVad(), activation);
        var reading = Task.Run(async () =>
        {
            await foreach (var e in host.Events.ReadAllAsync())
            {
                events.Add(e);
            }
        });
        host.Start();
        for (int i = 0; i < 2; i++)
        {
            await Task.Delay(300);
            var heard = microphone.HearAsync(said);
            activation.TalkKeyDown(MonoClock.Now, shift: false);
            await heard;
            activation.TalkKeyUp(MonoClock.Now);
        }
        await Task.Delay(700);
        await host.DisposeAsync();
        await reading;
        var segments = events.OfType<UtteranceEnded>().Select(e => e.Segment).ToList();
        Assert.That(segments.Select(s => (s.Trigger, s.EndReason)), Is.EqualTo(new[]
        {
            (ActivationTrigger.PushToTalk, SegmentEndReason.Released), (ActivationTrigger.PushToTalk, SegmentEndReason.Released),
        }));
    }

    [Test]
    public void A_file_it_cannot_play_is_refused_at_once()
    {
        using var microphone = new FileMicrophone();
        Assert.ThrowsAsync<NotSupportedException>(() => microphone.HearAsync(Wav(TestAudio.Sine(440, 0.1, 44100), 44100)));
        Assert.ThrowsAsync<FileNotFoundException>(() => microphone.HearAsync(Path.Combine(Path.GetTempPath(), "voicepc-no-such-file.wav")));
    }

    [Test]
    public void What_it_has_not_heard_when_it_stops_is_cancelled()
    {
        var microphone = new FileMicrophone();
        microphone.Start();
        var heard = microphone.HearAsync(Wav(TestAudio.Sine(440, 5, 16000)));
        microphone.Stop();
        Assert.ThrowsAsync<TaskCanceledException>(() => heard);
    }

    private string Wav(float[] samples, int rate = 16000)
    {
        string path = Path.Combine(Path.GetTempPath(), $"voicepc-{Guid.NewGuid():N}.wav");
        files.Add(path);
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 1));
        foreach (float x in samples)
        {
            writer.WriteSample(x);
        }
        return path;
    }
}
