using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Assistant.RealRun;

/// <summary>The test window as the run sees it: what was clicked, what stands in its boxes, and where everything is.</summary>
internal sealed class TheWindow : IDisposable
{
    public const string Process = "Assistant.TestWindow";

    private readonly Process _process;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _texts = new() { ["Message"] = "", ["Subject"] = "" };
    private readonly Dictionary<string, (int X, int Y, int Width, int Height)> _places = [];
    private readonly List<(long At, string Name)> _clicks = [];
    private readonly List<(long At, string Text)> _typed = [];
    private IReadOnlyList<(int Start, string Word, (int X, int Y, int Width, int Height) At)> _words = [];
    private int _asked, _answered;

    public TheWindow(string program)
    {
        _process = new Process { StartInfo = new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8 } };
        _process.OutputDataReceived += (_, e) => { if (e.Data is { } line) On(line.Split('\t')); };
        _process.Start();
        _process.BeginOutputReadLine();
    }

    public nint Handle { get; private set; }

    /// <summary>It is the window in front, as it says itself.</summary>
    public bool IsInFront { get; private set; }

    public string Text { get { lock (_gate) return _texts["Message"]; } }

    public string Subject { get { lock (_gate) return _texts["Subject"]; } }

    public (int Start, int Length) Caret { get; private set; }

    public IReadOnlyList<(int Start, string Word, (int X, int Y, int Width, int Height) At)> Words { get { lock (_gate) return _words; } }

    public (int X, int Y, int Width, int Height) Place(string name) { lock (_gate) return _places[name]; }

    /// <summary>What was clicked since then.</summary>
    public IReadOnlyList<string> ClicksSince(long at) { lock (_gate) return [.. _clicks.Where(c => c.At >= at).Select(c => c.Name)]; }

    /// <summary>Each text that stood in the big box since then, and when.</summary>
    public IReadOnlyList<(long At, string Text)> TypedSince(long at) { lock (_gate) return [.. _typed.Where(t => t.At >= at)]; }

    /// <summary>Tells it to do something, and waits until it has.</summary>
    public void Do(params string[] orders)
    {
        var id = ++_asked;
        lock (_process) foreach (var order in orders.Append($"say {id}")) _process.StandardInput.WriteLine(order);
        for (var w = Stopwatch.StartNew(); Volatile.Read(ref _answered) < id; Thread.Sleep(5)) if (w.Elapsed.TotalSeconds > 5) throw new TimeoutException($"The test window does not answer ({string.Join(", ", orders)}).");
    }

    private void On(string[] line)
    {
        if (line.Length < 4) return;
        var (at, what, name, more) = (long.Parse(line[0], CultureInfo.InvariantCulture), line[1], line[2], line[3]);
        lock (_gate)
        {
            switch (what)
            {
                case "ready": Handle = nint.Parse(name, CultureInfo.InvariantCulture); break;
                case "front": IsInFront = more == "yes"; break;
                case "click": _clicks.Add((at, name)); break;
                case "caret" when name == "Message": Caret = (int.Parse(more, CultureInfo.InvariantCulture), int.Parse(line[4], CultureInfo.InvariantCulture)); break;
                case "place": _places[name] = Rect(more); break;
                case "said": Volatile.Write(ref _answered, int.Parse(name, CultureInfo.InvariantCulture)); break;
                case "words":
                    _words = [.. line.Skip(3).Where(w => w.Length > 0).Select(w => (int.Parse(w[..w.IndexOf(':')], CultureInfo.InvariantCulture), w[(w.IndexOf(':') + 1)..w.LastIndexOf(':')], Rect(w[(w.LastIndexOf(':') + 1)..])))];
                    break;
                case "text":
                    _texts[name] = more.Replace("\\t", "\t").Replace("\\n", "\n").Replace("\\\\", "\\");
                    if (name == "Message") _typed.Add((at, _texts[name]));
                    break;
            }
        }
    }

    private static (int, int, int, int) Rect(string text) => text.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray() is [var x, var y, var width, var height] ? (x, y, width, height) : default;

    public void Dispose()
    {
        try
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(3000)) _process.Kill();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
        _process.Dispose();
    }
}
