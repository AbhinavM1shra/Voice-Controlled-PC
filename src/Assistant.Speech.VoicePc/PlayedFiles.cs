using VoicePc;
using VoicePc.Audio;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>
/// Recordings instead of a microphone, for testing the whole app without a person: one after the other at real speed, with
/// the faint noise of a quiet room between them and after the last (no sound at all would be a microphone that is muted). Like a microphone it never ends, so the talk key, "Pause" and the bar work as always.
/// It is made once for the program: after a new start of the engine the file that was cut off plays again, and then the next.
/// </summary>
public sealed class PlayedFiles
{
    private readonly Lock _gate = new();
    private readonly List<string> _files;
    private int _next;

    /// <param name="round">After the last file it begins again with the first.</param>
    public PlayedFiles(IReadOnlyList<string> files, bool round = false)
    {
        if (files.Count == 0) throw new ArgumentException("There is nothing to play.", nameof(files));
        (_files, Round) = ([.. files], round);
    }

    private PlayedFiles(string folder) => (_files, _follows, Between) = ([], folder, TimeSpan.FromSeconds(0.5));

    /// <summary>
    /// What comes into this folder from now on, as soon as it is there: a test says something, looks what happened, and then says the next.
    /// Move a finished file into it; one that is still being written could be cut off.
    /// </summary>
    public static PlayedFiles Following(string folder) => new(Directory.CreateDirectory(folder).FullName);

    private readonly string? _follows;

    /// <summary>One .wav file, or all in a folder and the folders in it, by name; null: there are none.</summary>
    public static PlayedFiles? Open(string path, bool round = false)
    {
        var files = File.Exists(path) ? [path]
            : Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.wav", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        return files.Count == 0 ? null : new PlayedFiles(files, round);
    }

    public IReadOnlyList<string> Files => _files;

    public bool Round { get; }

    /// <summary>The quiet time before each file. It is longer than any pause that ends what was said.</summary>
    public TimeSpan Between { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>1: at real speed. The tests go faster.</summary>
    public double Speed { get; init; } = 1;

    /// <summary>How many have been played to their end.</summary>
    public int Played { get; private set; }

    /// <summary>All have been played, and none begins again.</summary>
    public bool IsDone
    {
        get
        {
            lock (_gate) return Next is null;
        }
    }

    /// <summary>A file begins or has ended. Raised on the thread that plays.</summary>
    public event Action<string, bool>? Plays;

    private string? Next
    {
        get
        {
            if (_follows is not null && _next == _files.Count) _files.AddRange(Directory.EnumerateFiles(_follows, "*.wav").Except(_files, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
            return Round ? _files[_next % _files.Count] : _next < _files.Count ? _files[_next] : null;
        }
    }

    /// <summary>What the engine opens in place of the microphone.</summary>
    public IAudioSource AsMicrophone() => new Source(this);

    private sealed class Source(PlayedFiles list) : IAudioSource
    {
        private static readonly TimeSpan Packet = TimeSpan.FromMilliseconds(20);
        private Thread? _thread;
        private volatile bool _stops;
        private Action<CapturePacket>? _packets;

        public event Action<CapturePacket>? PacketCaptured
        {
            add => _packets += value;
            remove => _packets -= value;
        }

        public event Action<CaptureStatus>? StatusChanged;

        /// <summary>Never raised: a microphone does not end.</summary>
        public event Action? Completed
        {
            add { }
            remove { }
        }

        public bool SupportsBackpressure => false;

        public void Start()
        {
            if (_thread is not null) throw new InvalidOperationException("Already started.");
            _stops = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "Recordings as microphone" };
            _thread.Start();
        }

        public void Stop()
        {
            _stops = true;
            if (_thread is not null && _thread != Thread.CurrentThread) _thread.Join();
            _thread = null;
        }

        public void Dispose() => Stop();

        // About -70 dB. The same each time, so that two runs hear the same.
        private static float[] Room(int samples)
        {
            var (random, sound) = (new Random(1), new float[samples]);
            for (var i = 0; i < samples; i++) sound[i] = (random.NextSingle() - 0.5f) * 0.001f;
            return sound;
        }

        private void Run()
        {
            var rate = AudioSegment.SampleRate;
            var (start, sent) = (MonoClock.Now, TimeSpan.Zero);
            while (!_stops)
            {
                string? file;
                lock (list._gate) file = list.Next;
                float[] samples = [];
                try
                {
                    if (file is not null) (samples, rate, _) = WavFileSource.ReadMono(file);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or FormatException or NotSupportedException or UnauthorizedAccessException)
                {
                    // The log says it, and the next one plays.
                    StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Capturing, Path.GetFileName(file), null, $"can't be played: {e.Message}"));
                }
                if (!Send(Room((int)(rate * list.Between.TotalSeconds)))) return;
                if (file is null) continue;
                StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Capturing, Path.GetFileName(file), null, "a recording instead of the microphone"));
                list.Plays?.Invoke(file, false);
                if (!Send(samples)) return;
                lock (list._gate)
                {
                    list._next++;
                    list.Played++;
                }
                list.Plays?.Invoke(file, true);
            }

            // False: it was stopped meanwhile.
            bool Send(float[] sound)
            {
                foreach (var packet in WavFileSource.Packetize(sound, rate, start + sent, Packet))
                {
                    if (_stops) return false;
                    var due = start + (packet.Timestamp - start) / list.Speed;
                    if (due - MonoClock.Now is { Ticks: > 0 } wait) Thread.Sleep(wait);
                    _packets?.Invoke(packet);
                }
                sent += TimeSpan.FromSeconds(sound.Length / (double)rate);
                return !_stops;
            }
        }
    }
}
