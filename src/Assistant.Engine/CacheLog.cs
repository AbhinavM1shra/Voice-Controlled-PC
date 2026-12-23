using System.Diagnostics;
using System.Globalization;
using Assistant.Understand.Assist;

namespace Assistant.Voice;

/// <summary>
/// One look at the language model's prompt cache. The cache columns are null while the server does not say (still
/// loading, not running, or started without its metrics). MB are 1024 x 1024 bytes, as in Task Manager.
/// </summary>
public sealed record CacheSample(DateTime At, double Minutes, double? CacheMb, double? CacheUsedPercent,
    SlmUsageTotals Asked, double? ServerMb, double AppMb)
{
    public const string Header = "time,minutes,cache_mb,cache_used_percent,requests,prompt_tokens,reused_tokens,largest_prompt_tokens,server_ram_mb,app_ram_mb";
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

    public string ToCsv() => string.Join(',', At.ToString(TimeFormat, CultureInfo.InvariantCulture), Number(Minutes), Number(CacheMb), Number(CacheUsedPercent),
        Whole(Asked.Requests), Whole(Asked.PromptTokens), Whole(Asked.ReusedTokens), Whole(Asked.LargestPrompt), Number(ServerMb), Number(AppMb));

    /// <summary>A line <see cref="ToCsv"/> wrote; null for the header or a line cut short.</summary>
    public static CacheSample? Parse(string line)
    {
        var p = line.Split(',');
        if (p.Length != 10 || !DateTime.TryParseExact(p[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return null;
        if (Read(p[1]) is not { } minutes || Read(p[4]) is not { } requests || Read(p[5]) is not { } prompt || Read(p[6]) is not { } reused
            || Read(p[7]) is not { } largest || Read(p[9]) is not { } app) return null;
        return new(at, minutes, Read(p[2]), Read(p[3]), new((long)requests, (long)prompt, (long)reused, (int)largest), Read(p[8]), app);
    }

    internal static string Number(double? value) => value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";

    private static string Whole(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static double? Read(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}

/// <summary>
/// The size of the language model's prompt cache over a session (22 Dec 2026), to compare short and long runs:
/// logs/cache/&lt;session&gt;.csv gets a line every half minute and one at the close, and logs/cache/sessions.csv
/// has one line per session. The lines are written as they come, so a session that was killed keeps its own; its
/// line in sessions.csv is added at the next start. Numbers only: no words, no window titles.
/// </summary>
public sealed class CacheLog : IAsyncDisposable
{
    public const string SessionsFile = "sessions.csv";
    public const string SessionsHeader = "session,started,minutes,requests,prompt_tokens,reused_tokens,reused_percent,largest_prompt_tokens,"
        + "cache_first_mb,cache_peak_mb,cache_end_mb,server_ram_first_mb,server_ram_peak_mb,server_ram_end_mb,app_ram_first_mb,app_ram_peak_mb,app_ram_end_mb";
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly string _folder;
    private readonly string _path;
    private readonly Func<Task<CacheSample>> _look;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<string> _waiting = [CacheSample.Header];
    private Task _loop = Task.CompletedTask;

    public CacheLog(string folder, string session, Func<Task<CacheSample>> look)
    {
        _folder = folder;
        _path = Path.Combine(folder, session + ".csv");
        _look = look;
    }

    public string Folder => _folder;

    /// <summary>Adds the lines of sessions that ended without one, then looks now and every <paramref name="every"/>.</summary>
    public void Start(TimeSpan every)
    {
        _loop = Task.Run(async () =>
        {
            WriteSessions(_folder);
            try
            {
                while (true)
                {
                    await SampleAsync().ConfigureAwait(false);
                    await Task.Delay(every, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Looks once and writes the line. A file that cannot be written now (open in Excel) gets it the next time.</summary>
    public async Task<CacheSample> SampleAsync()
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            var sample = await _look().ConfigureAwait(false);
            _waiting.Add(sample.ToCsv());
            try
            {
                Directory.CreateDirectory(_folder);
                File.AppendAllLines(_path, _waiting);
                _waiting.Clear();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return sample;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The close: a last line, then the session's line in sessions.csv.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        await SampleAsync().ConfigureAwait(false);
        WriteSessions(_folder);
        _stop.Dispose();
        _one.Dispose();
    }

    /// <summary>Writes sessions.csv again from every session's own file. False when it could not be (open in Excel).</summary>
    public static bool WriteSessions(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return true;
            var lines = Directory.GetFiles(folder, "*.csv")
                .Where(f => !Path.GetFileName(f).Equals(SessionsFile, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => SessionLine(Path.GetFileNameWithoutExtension(f), File.ReadLines(f).Select(CacheSample.Parse).OfType<CacheSample>().ToList()))
                .OfType<string>()
                .ToList();
            if (lines.Count > 0) File.WriteAllLines(Path.Combine(folder, SessionsFile), [SessionsHeader, .. lines]);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>One session in one line, or null when it has no samples. "First" cache is the first one that held anything.</summary>
    public static string? SessionLine(string session, IReadOnlyList<CacheSample> samples)
    {
        if (samples.Count == 0) return null;
        var end = samples[^1];
        // The server is stopped or silent at the very end of some sessions: its last known numbers count.
        var cache = samples.Select(s => s.CacheMb).OfType<double>().ToList();
        var server = samples.Select(s => s.ServerMb).OfType<double>().ToList();
        var held = cache.Where(mb => mb > 0).ToList();
        return string.Join(',', session, samples[0].At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), CacheSample.Number(end.Minutes),
            end.Asked.Requests, end.Asked.PromptTokens, end.Asked.ReusedTokens, CacheSample.Number(ReusedPercent(end.Asked)), end.Asked.LargestPrompt,
            CacheSample.Number(held.Count > 0 ? held[0] : cache.Count > 0 ? 0 : null), Number(cache, c => c.Max()), Number(cache, c => c[^1]),
            Number(server, s => s[0]), Number(server, s => s.Max()), Number(server, s => s[^1]),
            CacheSample.Number(samples[0].AppMb), CacheSample.Number(samples.Max(s => s.AppMb)), CacheSample.Number(end.AppMb));
    }

    /// <summary>For the console's "cache" command.</summary>
    public static string Describe(CacheSample sample)
    {
        var c = CultureInfo.InvariantCulture;
        var size = sample.CacheMb is { } mb
            ? string.Create(c, $"{mb:0} MB")
            : "size unknown (the model server is not answering, or was started without --metrics_enable)";
        var asked = sample.Asked.Requests == 0
            ? "nothing asked yet"
            : string.Create(c, $"{sample.Asked.Requests} requests, {sample.Asked.PromptTokens} tokens, {ReusedPercent(sample.Asked) ?? 0:0}% of them reused; largest request {sample.Asked.LargestPrompt} tokens");
        var server = sample.ServerMb is { } s ? string.Create(c, $"; model server RAM {s:0} MB") : "";
        return string.Create(c, $"Model cache: {size}; {asked}{server}; app RAM {sample.AppMb:0} MB");
    }

    private static double? ReusedPercent(SlmUsageTotals asked) => asked.PromptTokens > 0 ? 100.0 * asked.ReusedTokens / asked.PromptTokens : null;

    private static string Number(List<double> values, Func<List<double>, double> pick) => values.Count == 0 ? "" : CacheSample.Number(pick(values));
}

/// <summary>Reads the numbers for <see cref="CacheLog"/>: the server's metrics page, and Windows for the memory.</summary>
public sealed class CacheReader(int port, SlmUsage usage) : IDisposable
{
    private const double Mb = 1024 * 1024;
    // Windows tries for 2 s when nobody listens at the port yet, and a close waits for that. A server on this PC that listens
    // is there at once.
    private readonly HttpClient _http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromMilliseconds(300) }) { Timeout = TimeSpan.FromSeconds(2) };
    private readonly Stopwatch _running = Stopwatch.StartNew();

    public async Task<CacheSample> LookAsync()
    {
        string? page = null;
        try
        {
            page = await _http.GetStringAsync(new Uri($"http://127.0.0.1:{port}/metrics")).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { } // loading, stopped, or no metrics
        return new(DateTime.Now, _running.Elapsed.TotalMinutes, Metric(page, "ovms_kv_cache_size_bytes") / Mb, Metric(page, "ovms_kv_cache_utilization_percent"),
            usage.Totals, ServerMb(), AppMb());
    }

    /// <summary>A metric's value in the server's text page ("name{labels} value"), added up over its lines; null when it is not there.</summary>
    public static double? Metric(string? page, string name)
    {
        double? sum = null;
        foreach (var line in (page ?? "").Split('\n', StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith(name, StringComparison.Ordinal) || line.Length == name.Length || line[name.Length] is not ('{' or ' ')) continue;
            if (double.TryParse(line[(line.LastIndexOf(' ') + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) sum = (sum ?? 0) + value;
        }
        return sum;
    }

    /// <summary>The model server's private memory, the GPU's share of the RAM included; the largest ovms.exe when there are more.</summary>
    private static double? ServerMb()
    {
        double? largest = null;
        foreach (var process in Process.GetProcessesByName("ovms"))
        {
            using (process)
            {
                try
                {
                    largest = Math.Max(largest ?? 0, process.PrivateMemorySize64 / Mb);
                }
                catch (InvalidOperationException) { } // it has just ended
            }
        }
        return largest;
    }

    private static double AppMb()
    {
        using var self = Process.GetCurrentProcess();
        return self.PrivateMemorySize64 / Mb;
    }

    public void Dispose() => _http.Dispose();
}
