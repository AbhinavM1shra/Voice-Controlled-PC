using NAudio.Wave;
using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class ListeningHostTests
{
    [Test]
    public async Task ReplaysAWavFileOnItsThreadsWithoutDroppingAudio()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voicepc-{Guid.NewGuid():N}.wav");
        try
        {
            // 20 s of 48 kHz stereo: ten 0.4 s tones ("speech" for the energy VAD), 1.6 s apart.
            var mono = new List<float>();
            for (int i = 0; i < 10; i++)
            {
                mono.AddRange(TestAudio.Silence(1.6, 48000));
                mono.AddRange(TestAudio.Sine(440, 0.4, 48000, 0.3));
            }
            mono.AddRange(TestAudio.Silence(1.0, 48000));
            using (var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 2)))
            {
                foreach (float x in mono)
                {
                    writer.WriteSample(x); // left
                    writer.WriteSample(x); // right
                }
            }

            var activation = new ActivationController();
            activation.SetHandsFree(true, TimeSpan.Zero);
            var events = new List<SpeechEvent>();
            await using (var host = new ListeningHost(new WavFileSource(path), new EnergyVad(), activation,
                new ListeningOptions { UseAudioClock = true }))
            {
                host.Start();
                await foreach (var e in host.Events.ReadAllAsync())
                {
                    events.Add(e);
                }
                await host.Completion;
            }

            Assert.That(events.OfType<AudioDropped>(), Is.Empty);
            var segments = events.OfType<UtteranceEnded>().Select(e => e.Segment).ToList();
            Assert.That(segments, Has.Count.EqualTo(10));
            Assert.That(segments.All(s => s.EndReason == SegmentEndReason.Pause), Is.True);
            Assert.That(events.OfType<CaptureStatusChanged>().Any(c => c.Status.State == MicrophoneState.Capturing), Is.True);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
