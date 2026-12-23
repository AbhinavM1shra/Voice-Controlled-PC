using Assistant.Speech.VoicePc;
using VoicePc;
using VoicePc.Audio;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>Stage 4, step 2: the microphone the user chose, and the test of it. No real one is opened here.</summary>
public class MicrophoneTests
{
    private static readonly Microphone Headset = new("{headset}", "Headset"), BuiltIn = new("{built-in}", "Microphone Array");

    private readonly Plugs _plugs = new();
    private readonly List<Source> _opened = [];

    [Fact]
    public void The_chosen_one_is_used_while_it_is_there_and_the_default_while_it_is_not()
    {
        using var microphone = new ChosenMicrophone("{HEADSET}", _plugs, id => Open(id));
        var states = new List<string>();
        var heard = 0;
        microphone.StatusChanged += s => states.Add($"{s.DeviceName} {s.State}");
        microphone.PacketCaptured += _ => heard++;
        _plugs.In(BuiltIn);
        Assert.Empty(_opened); // not before the start

        microphone.Start(); // it isn't connected at the start
        Assert.Equal((null, true), (_opened[^1].Id, _opened[^1].Runs));
        _plugs.In(BuiltIn, Headset);
        Assert.Equal(("{HEADSET}", true), (_opened[^1].Id, _opened[^1].Runs));
        Assert.False(_opened[0].Runs);
        _plugs.In(Headset); // another one goes: that is no reason to change
        Assert.Equal(2, _opened.Count);
        _plugs.In(BuiltIn); // pulled out while it runs
        Assert.Equal([null, "{HEADSET}", null], _opened.Select(o => o.Id));
        _plugs.In(BuiltIn, Headset);
        Assert.Equal((4, 1), (_opened.Count, _opened.Count(o => o.Runs)));

        // Nothing comes from those that were left, not even that they stopped.
        foreach (var source in _opened) source.Say();
        Assert.Equal(1, heard);
        Assert.Equal(["default Capturing", "{HEADSET} Capturing", "default Capturing", "{HEADSET} Capturing"], states);

        microphone.Stop();
        _plugs.In(BuiltIn);
        Assert.Equal((4, 0), (_opened.Count, _opened.Count(o => o.Runs)));
    }

    [Theory]
    [InlineData("-60 -58 -30 -25 -28 -41", MicrophoneTest.HearsYou)]
    [InlineData("-57 -57 -36 -34 -36 -50", MicrophoneTest.HearsYou)] // the quietest recording there is
    [InlineData("-21 -22 -9 -8 -20 -9", MicrophoneTest.HearsYou)] // over a loud fan
    [InlineData("-60 -25 -60 -25 -60 -61", MicrophoneTest.VeryQuiet)] // a key, or the table
    [InlineData("-70 -50 -48 -50 -47 -70", MicrophoneTest.VeryQuiet)]
    [InlineData("-21 -21 -22 -21 -20 -21 -21", MicrophoneTest.VeryQuiet)] // the fan, and nobody speaks
    [InlineData("-75 -62 -47 -35 -28 -24 -21 -21 -22", MicrophoneTest.VeryQuiet)] // the same just after it was opened
    [InlineData("-120 -120 -120 -120", MicrophoneTest.NoSound)]
    [InlineData("-Infinity NaN -100", MicrophoneTest.NoSound)]
    [InlineData("", MicrophoneTest.NoSound)]
    public void The_test_says_how_loud_it_was(string levels, MicrophoneTest expected)
    {
        var test = new LevelTest();
        foreach (var level in levels.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            test.Take(new InputLevel(MonoClock.Now, float.Parse(level, System.Globalization.CultureInfo.InvariantCulture), -120, GateOpen: false, Speech: false));
        Assert.Equal(expected, test.Result);
    }

    private Source Open(string? id)
    {
        _opened.Add(new Source(id));
        return _opened[^1];
    }

    private sealed class Plugs : IMicrophones
    {
        public IReadOnlyList<Microphone> Now { get; private set; } = [];

        public Task Ready => Task.CompletedTask;

        public event Action? Changed;

        public void In(params Microphone[] now)
        {
            Now = now;
            Changed?.Invoke();
        }

        public void Dispose()
        {
        }
    }

    private sealed class Source(string? id) : IAudioSource
    {
        public string? Id => id;

        public bool Runs { get; private set; }

        public event Action<CapturePacket>? PacketCaptured;

        public event Action<CaptureStatus>? StatusChanged;

        public event Action? Completed
        {
            add { }
            remove { }
        }

        public bool SupportsBackpressure => false;

        public void Say() => PacketCaptured?.Invoke(new CapturePacket { Samples = [0], SampleRate = 16000, Timestamp = MonoClock.Now, Discontinuity = false });

        public void Start()
        {
            Runs = true;
            StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Capturing, id ?? "default", null, null));
        }

        public void Stop()
        {
            Runs = false;
            StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Stopped, id ?? "default", null, null));
        }

        public void Dispose() => Stop();
    }
}
