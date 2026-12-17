using System.Threading.Channels;
using Assistant.Contracts;
using VoicePc;
using VoicePc.Activation;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Recognition;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>One utterance of a WAV file as Block 4 gives it to Part 2, with the decode without hotwords.</summary>
/// <param name="File">The WAV file it was in.</param>
/// <param name="Speech">speech.final.</param>
/// <param name="Unboosted">The same audio without hotwords, or null.</param>
public sealed record WavUtterance(string File, SpeechResult Speech, UnboostedText? Unboosted, SegmentAudio Audio);

/// <summary>
/// Feedback round 3, step 4 (17 Dec 2026): WAV files through Blocks 2-4 as a live dictation goes through them
/// (his VAD, endpointer and RecognitionHost, with Block 4's checks), faster than real time and without a
/// microphone. The files are one stream with <see cref="Between"/> of near silence between them, longer than the
/// pause that ends a dictation, so no utterance holds two files. Hands-free, dictation mode, no voice gate.
/// </summary>
public static class WavBatch
{
    /// <summary>Near silence before, between and after the files: dictation ends after 0.8 s.</summary>
    public static readonly TimeSpan Between = TimeSpan.FromMilliseconds(1500);

    /// <param name="options">The models and Block 4's checks; its input, talk key and gate are not used.</param>
    /// <param name="hotwords">The phrases every utterance is biased towards.</param>
    public static async Task<IReadOnlyList<WavUtterance>> DecodeAsync(VoicePcOptions options, IReadOnlyList<string> files, IReadOnlyList<string> hotwords)
    {
        var (audio, starts) = Stream(files);
        var modelsDir = ModelsFolder.Resolve(options.ModelsDir);
        using var final = VoicePcSpeechSource.Recognizer(options, modelsDir, []);
        var second = final as SecondDecode;
        if (second is not null) second.Enabled = true;

        var limits = new ListeningOptions { UseAudioClock = true };
        var events = Channel.CreateUnbounded<SpeechEvent>();
        await using var recognition = new RecognitionHost(events.Reader, final, live: null, new StaticHotwordSource(hotwords), new RecognitionOptions { UseAudioClock = true });
        recognition.Start();
        var start = MonoClock.Now;
        // On its own thread, while the finals are read below: SecondDecode keeps only the last few decodes.
        var listening = Task.Run(() =>
        {
            try
            {
                var activation = new ActivationController();
                activation.SetMode(RecognitionMode.Dictation);
                activation.SetHandsFree(true);
                var vad = new SileroVad(new SileroVadOptions { ModelPath = VoicePcSpeechSource.VadPath(modelsDir) });
                using var pipeline = new ListeningPipeline(vad, activation, e => events.Writer.TryWrite(e), limits);
                foreach (var packet in WavFileSource.Packetize(audio, AudioSegment.SampleRate, start, TimeSpan.FromMilliseconds(20))) pipeline.Process(packet);
                pipeline.Flush();
            }
            finally
            {
                events.Writer.TryComplete();
            }
        });

        var clock = new AppClock(start);
        var heard = new List<WavUtterance>();
        await foreach (var e in recognition.Events.ReadAllAsync().ConfigureAwait(false))
        {
            if (e is RecognitionError error) throw new InvalidOperationException($"Utterance {error.UtteranceId}: {error.Message}");
            if (e is not TranscriptFinal f) continue;
            var taken = second?.Take(f.Transcript.Text);
            if (SpeechMapping.FromFinal(f, clock) is not SpeechResult speech) continue;
            heard.Add(new WavUtterance(FileAt(files, starts, f.Segment.SpeechStart - start), speech,
                taken is { } t ? UnboostedText.Of(f, t.Plain, t.Cost) : null, SpeechMapping.AudioOf(f.Segment, limits.Endpointer)));
        }
        await listening.ConfigureAwait(false);
        return heard;
    }

    /// <summary>The files as one stream, and where each starts (samples).</summary>
    public static (float[] Audio, IReadOnlyList<int> Starts) Stream(IReadOnlyList<string> files)
    {
        var random = new Random(1);
        var audio = new List<float>();
        var starts = new List<int>();
        void Quiet()
        {
            // About -70 dBFS, as a quiet room: digital silence is not what a microphone gives.
            for (var i = 0; i < Between.TotalSeconds * AudioSegment.SampleRate; i++) audio.Add((float)((random.NextDouble() - 0.5) * 0.001));
        }
        Quiet();
        foreach (var file in files)
        {
            var (samples, rate, _) = WavFileSource.ReadMono(file);
            if (rate != AudioSegment.SampleRate) throw new InvalidDataException($"{file} is {rate} Hz: 16000 Hz is needed.");
            starts.Add(audio.Count);
            audio.AddRange(samples);
            Quiet();
        }
        return ([.. audio], starts);
    }

    private static string FileAt(IReadOnlyList<string> files, IReadOnlyList<int> starts, TimeSpan speechStart)
    {
        // Speech can be found a frame or two early: never in the file before, which ended 1.5 s ago.
        var at = (speechStart + Between / 2).TotalSeconds * AudioSegment.SampleRate;
        var k = 0;
        while (k + 1 < starts.Count && starts[k + 1] <= at) k++;
        return files[k];
    }
}
