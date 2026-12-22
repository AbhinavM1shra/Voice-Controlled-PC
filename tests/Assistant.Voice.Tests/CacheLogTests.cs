using Assistant.Understand.Assist;
using Assistant.Voice;

namespace Assistant.Voice.Tests;

/// <summary>The size of the model's prompt cache over a session, in logs/cache (22 Dec 2026).</summary>
public sealed class CacheLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cache-log-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static CacheSample Sample(double minutes, double? cacheMb, SlmUsageTotals asked = default, double? serverMb = 4800, double appMb = 1400) =>
        new(new DateTime(2026, 12, 22, 14, 0, 0).AddMinutes(minutes), minutes, cacheMb, cacheMb is null ? null : 100, asked, serverMb, appMb);

    [Fact]
    public void The_servers_metrics_page_is_read()
    {
        // As ovms 2026.5 sent it on 22 Dec, shortened.
        const string page = """
            # HELP ovms_kv_cache_size_bytes KV cache size in bytes.
            # TYPE ovms_kv_cache_size_bytes gauge
            ovms_kv_cache_size_bytes{name="tiny",node="LLMExecutor"} 25952256
            ovms_kv_cache_utilization_percent{name="tiny",node="LLMExecutor"} 95.45454406738281
            """;
        Assert.Equal(25952256, CacheReader.Metric(page, "ovms_kv_cache_size_bytes"));
        Assert.Equal(95.45, CacheReader.Metric(page, "ovms_kv_cache_utilization_percent")!.Value, 2);
        Assert.Null(CacheReader.Metric(page, "ovms_kv_cache"));
        Assert.Null(CacheReader.Metric("""{"error":"Invalid request URL"}""", "ovms_kv_cache_size_bytes"));
        Assert.Null(CacheReader.Metric(null, "ovms_kv_cache_size_bytes"));
    }

    [Fact]
    public void A_line_reads_back_as_written()
    {
        var sample = Sample(1.5, 309.2, new(3, 10800, 7100, 3679));
        Assert.Equal(CacheSample.Header.Split(',').Length, sample.ToCsv().Split(',').Length);
        Assert.Equal(sample, CacheSample.Parse(sample.ToCsv()));
        var loading = Sample(0, null, serverMb: null);
        Assert.Equal(loading, CacheSample.Parse(loading.ToCsv()));
        Assert.Null(CacheSample.Parse(CacheSample.Header));
        Assert.Null(CacheSample.Parse("2026-12-22 14:00:00,1.5,30")); // cut short by a kill
    }

    [Fact]
    public async Task Closing_writes_the_last_line_and_the_sessions_line()
    {
        var looks = new Queue<CacheSample>([Sample(0, null, serverMb: null), Sample(5, 300, new(1, 3600, 0, 3600)), Sample(10, 310, new(2, 7300, 3500, 3700), 4900, 1500)]);
        var log = new CacheLog(_folder, "20261222-140000-abcd", () => Task.FromResult(looks.Dequeue()));
        await log.SampleAsync();
        await log.SampleAsync();
        await log.DisposeAsync();

        var lines = File.ReadAllLines(Path.Combine(_folder, "20261222-140000-abcd.csv"));
        Assert.Equal(CacheSample.Header, lines[0]);
        Assert.Equal(4, lines.Length);
        var sessions = File.ReadAllLines(Path.Combine(_folder, CacheLog.SessionsFile));
        Assert.Equal(CacheLog.SessionsHeader, sessions[0]);
        Assert.Equal("20261222-140000-abcd,2026-12-22 14:00:00,10.0,2,7300,3500,47.9,3700,300.0,310.0,310.0,4800.0,4900.0,4900.0,1400.0,1500.0,1500.0", sessions[1]);
        Assert.Equal(sessions[0].Split(',').Length, sessions[1].Split(',').Length);
        Assert.Equal(2, sessions.Length);
    }

    [Fact]
    public async Task A_session_that_was_killed_gets_its_line_at_the_next_start()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllLines(Path.Combine(_folder, "20261221-090000-0001.csv"), [CacheSample.Header, Sample(30, 280).ToCsv(), "2026-12-21 09:3"]);
        var log = new CacheLog(_folder, "20261222-140000-0002", () => Task.FromResult(Sample(0, 0)));
        log.Start(TimeSpan.FromMinutes(10));
        await log.DisposeAsync();

        var sessions = File.ReadAllLines(Path.Combine(_folder, CacheLog.SessionsFile));
        Assert.Equal(3, sessions.Length);
        Assert.StartsWith("20261221-090000-0001,", sessions[1]);
        Assert.StartsWith("20261222-140000-0002,", sessions[2]);
    }

    [Fact]
    public async Task Lines_wait_while_the_file_is_open_elsewhere()
    {
        var minute = 0;
        var log = new CacheLog(_folder, "s", () => Task.FromResult(Sample(minute++, 300)));
        await log.SampleAsync();
        var path = Path.Combine(_folder, "s.csv");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) await log.SampleAsync();
        Assert.Equal(2, File.ReadAllLines(path).Length);
        await log.DisposeAsync();
        Assert.Equal(4, File.ReadAllLines(path).Length);
    }

    [Fact]
    public void The_console_line_says_the_size_or_why_not()
    {
        Assert.Equal("Model cache: 309 MB; 2 requests, 7200 tokens, 50% of them reused; largest request 3700 tokens; model server RAM 4800 MB; app RAM 1400 MB",
            CacheLog.Describe(Sample(3, 309.2, new(2, 7200, 3600, 3700))));
        Assert.Contains("size unknown", CacheLog.Describe(Sample(0, null)));
        Assert.Contains("nothing asked yet", CacheLog.Describe(Sample(0, null)));
    }
}
