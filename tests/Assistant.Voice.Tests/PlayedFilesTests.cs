using System.Collections.Concurrent;
using Assistant.Speech.VoicePc;
using VoicePc.Audio;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>The night of 24 Dec 2026: recordings in place of the microphone, so that the real app can be tested without a person.</summary>
public sealed class PlayedFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("played-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void One_plays_after_the_other_with_silence_around_and_it_never_ends()
    {
        Save("b.wav", 0.2f);
        Save("a.wav", 0.1f);
        Save(@"more\c.wav", 0.3f);
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "not a recording");
        var list = Fast(PlayedFiles.Open(_folder)!);
        Assert.Equal(["a.wav", "b.wav", "c.wav"], list.Files.Select(Path.GetFileName));

        var said = Listen(list, () => list.IsDone, out var states, out var after);
        // Silence, a, silence, b, silence, c, and silence for as long as it runs.
        Assert.Equal([0, 0.1f, 0, 0.2f, 0, 0.3f, 0], said);
        Assert.Equal(["a.wav", "b.wav", "c.wav"], states.Select(s => s.DeviceName));
        Assert.All(states, s => Assert.Equal(MicrophoneState.Capturing, s.State)); // it is never "not connected"
        Assert.True(after > 5, "it stopped sending after the last file");
        Assert.Equal(3, list.Played);
    }

    [Fact]
    public void After_a_new_start_the_one_that_was_cut_off_plays_again()
    {
        Save("a.wav", 0.1f);
        Save("b.wav", 0.2f, seconds: 300);
        Save("c.wav", 0.3f);
        var list = Fast(PlayedFiles.Open(_folder)!);
        Assert.Equal([0, 0.1f, 0, 0.2f], Listen(list, () => list.Played == 1, out _, out _, until: 0.2f));
        Assert.Equal(1, list.Played);
        Assert.Equal([0, 0.2f, 0, 0.3f, 0], Listen(list, () => list.IsDone, out _, out _));
    }

    [Fact]
    public void It_can_begin_again_and_a_broken_file_is_passed_over()
    {
        Save("a.wav", 0.1f);
        File.WriteAllText(Path.Combine(_folder, "b.wav"), "this is no sound");
        var list = Fast(PlayedFiles.Open(_folder, round: true)!);
        var said = Listen(list, () => list.Played >= 5, out var states, out _);
        Assert.Equal([0, 0.1f, 0, 0.1f, 0, 0.1f, 0], said.Take(7));
        Assert.False(list.IsDone);
        Assert.Contains(states, s => s.DeviceName == "b.wav" && s.Detail!.StartsWith("can't be played", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_recording_there_is_nothing_to_play()
    {
        Assert.Null(PlayedFiles.Open(_folder));
        Assert.Null(PlayedFiles.Open(Path.Combine(_folder, "missing.wav")));
    }

    /// <summary>A test says one thing, looks what has happened, and then says the next.</summary>
    [Fact]
    public void Files_that_come_later_are_heard_when_they_are_there()
    {
        var list = PlayedFiles.Following(_folder);
        Save("old.txt", 0.1f);
        Assert.True(list.IsDone);
        using var microphone = list.AsMicrophone();
        var heard = new ConcurrentQueue<string>();
        list.Plays += (file, ended) => { if (ended) heard.Enqueue(Path.GetFileName(file)); };
        microphone.Start();
        foreach (var (name, count) in new[] { ("1.wav", 1), ("2.wav", 2) })
        {
            Save(name, 0.2f, 0.1);
            Assert.True(SpinWait.SpinUntil(() => heard.Count == count, TimeSpan.FromSeconds(20)));
        }
        microphone.Stop();
        Assert.Equal(["1.wav", "2.wav"], heard);
        Assert.Equal(2, list.Played);
    }

    private static PlayedFiles Fast(PlayedFiles list) => new(list.Files, list.Round) { Speed = 100, Between = TimeSpan.FromMilliseconds(500) };

    // What came, with the same loudness only once.
    private static List<float> Listen(PlayedFiles list, Func<bool> done, out List<CaptureStatus> states, out int after, float? until = null)
    {
        var (levels, seen, extra) = (new ConcurrentQueue<float>(), new ConcurrentQueue<CaptureStatus>(), 0);
        var last = TimeSpan.MinValue;
        using var microphone = list.AsMicrophone();
        microphone.StatusChanged += seen.Enqueue;
        microphone.PacketCaptured += p =>
        {
            Assert.True(p.Timestamp > last);
            last = p.Timestamp;
            var level = MathF.Round(p.Samples[p.Samples.Length / 2], 2);
            if (done()) Interlocked.Increment(ref extra);
            if (levels.IsEmpty || levels.Last() != level) levels.Enqueue(level);
        };
        microphone.Start();
        Assert.True(SpinWait.SpinUntil(() => done() && Volatile.Read(ref extra) > 10 && (until is null || levels.Contains(until.Value)), TimeSpan.FromSeconds(20)));
        microphone.Stop();
        (states, after) = ([.. seen], extra);
        return [.. levels];
    }

    private void Save(string name, float level, double seconds = 1)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var samples = (int)(16000 * seconds);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples * 2);
        for (var i = 0; i < samples; i++) w.Write((short)(level * 32767));
    }
}
