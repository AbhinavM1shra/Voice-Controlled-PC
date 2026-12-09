using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// An SLM served over the OpenAI chat-completions API on this machine (Foundry Local and
/// OpenVINO Model Server both speak it). Never blocks startup: availability is checked in the
/// background, and again every availability_retry_s while it is down. Answers are capped at a
/// few tokens (one for a menu number) and come with token probabilities where the server gives
/// them. "localhost" is replaced by 127.0.0.1: .NET tries IPv6 first, and against a server that
/// listens on IPv4 only that costs about 2 s on every new connection.
/// </summary>
public abstract partial class OpenAiCompatibleAssist : ILanguageAssist, IDescribeAssist, IDisposable
{
    private readonly HttpClient _http;
    private readonly SlmConfig _config;
    private readonly object _gate = new();
    private Task? _checking;
    private DateTime _lastCheck = DateTime.MinValue;
    private volatile bool _available;

    protected OpenAiCompatibleAssist(SlmConfig config, HttpMessageHandler? handler = null)
    {
        _config = config;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(Math.Max(5, config.TimeoutMs / 1000.0 * 2));
        BeginCheck();
    }

    /// <summary>e.g. http://127.0.0.1:5273/v1 (null until found).</summary>
    public string? BaseUrl { get; private set; }

    /// <summary>The runtime's own id for slm.model.</summary>
    public string ModelId { get; private set; } = "";

    public string Model => ModelId;

    /// <summary>True while the server returns token probabilities (the confidence of a pick); false after it refused once.</summary>
    public bool LogprobsSupported { get; private set; } = true;

    public string LastError { get; private set; } = "";

    public bool IsAvailable
    {
        get
        {
            if (!_available && DateTime.UtcNow - _lastCheck > TimeSpan.FromSeconds(_config.AvailabilityRetryS)) BeginCheck();
            return _available;
        }
    }

    protected abstract string Name { get; }

    /// <summary>The base URL including the API version path, or null if there is none yet.</summary>
    protected abstract Task<string?> FindBaseUrlAsync(CancellationToken ct);

    /// <summary>Starts a background availability check unless one is running.</summary>
    public void BeginCheck()
    {
        lock (_gate)
        {
            if (_checking is { IsCompleted: false }) return;
            _lastCheck = DateTime.UtcNow;
            _checking = Task.Run(CheckAsync);
        }
    }

    /// <summary>Waits for the running check (for :slm status and the bench), at most <paramref name="wait"/>.</summary>
    public async Task<bool> WaitForCheckAsync(TimeSpan wait)
    {
        var running = _checking;
        if (running is not null) await Task.WhenAny(running, Task.Delay(wait)).ConfigureAwait(false);
        return _available;
    }

    private async Task CheckAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            BaseUrl ??= Ipv4(await FindBaseUrlAsync(cts.Token).ConfigureAwait(false));
            if (BaseUrl is null) { MarkDown("endpoint not found"); return; }
            var models = await _http.GetFromJsonAsync<JsonObject>($"{BaseUrl}/models", cts.Token).ConfigureAwait(false);
            var ids = (models?["data"] as JsonArray ?? [])
                .Select(m => m?["id"]?.GetValue<string>()).OfType<string>().ToList();
            // OVMS answers /models at once but lists the model only once it is loaded (a few
            // seconds on the GPU); until then a question gets 404. An empty list is not "up".
            if (ids.Count == 0) { MarkDown("the server lists no model yet (still loading)"); return; }
            ModelId = PickModel(ids, _config.Model) ?? _config.Model;
            _available = true;
            LastError = "";
        }
        catch (Exception e)
        {
            MarkDown(e.Message);
        }
    }

    /// <summary>http://localhost:8000/v1 -> http://127.0.0.1:8000/v1 (see the class summary).</summary>
    public static string? Ipv4(string? url) =>
        url is null ? null : Regex.Replace(url, @"^(https?://)localhost(?=[:/]|$)", "${1}127.0.0.1", RegexOptions.IgnoreCase);

    /// <summary>The served model whose id contains the alias ("phi-4-mini" -> "Phi-4-mini-instruct-generic-gpu").</summary>
    public static string? PickModel(IReadOnlyList<string> ids, string alias)
    {
        static string Squash(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
        var want = Squash(alias);
        return ids.FirstOrDefault(i => string.Equals(i, alias, StringComparison.OrdinalIgnoreCase))
            ?? ids.FirstOrDefault(i => Squash(i).Contains(want));
    }

    private void MarkDown(string why)
    {
        _available = false;
        LastError = why;
    }

    public async Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
    {
        if (!_available || BaseUrl is null) return null;
        var watch = Stopwatch.StartNew();
        try
        {
            var json = await ChatAsync(request, ct).ConfigureAwait(false);
            var choice = json?["choices"]?[0];
            var text = choice?["message"]?["content"]?.GetValue<string>();
            if (text is null) return null;
            return new SlmReply(text, Probability(choice!["logprobs"])) { Model = ModelId, LatencyMs = watch.ElapsedMilliseconds };
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message); // service died: grammar only until the next check succeeds
            return null;
        }
    }

    /// <summary>exp(sum of the answer tokens' log probabilities), or null when the server sent none.</summary>
    private static double? Probability(JsonNode? logprobs)
    {
        if (logprobs?["content"] is not JsonArray tokens || tokens.Count == 0) return null;
        var sum = 0.0;
        foreach (var t in tokens)
        {
            if (t?["logprob"] is not JsonValue lp || !lp.TryGetValue<double>(out var v)) return null;
            sum += v;
        }
        return Math.Exp(sum);
    }

    private async Task<JsonObject?> ChatAsync(SlmRequest request, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = ModelId,
            ["temperature"] = 0,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt }),
        };
        if (request.MaxTokens > 1) body["stop"] = new JsonArray("\n");
        if (LogprobsSupported) body["logprobs"] = true;

        using var response = await _http.PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
        if (LogprobsSupported && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            LogprobsSupported = false; // this server reports no token probabilities: every pick counts as sure
            LastError = "logprobs refused; picks have no confidence";
            return await ChatAsync(request, ct).ConfigureAwait(false);
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
    }

    public string Describe() =>
        $"{Name}, model {(ModelId.Length > 0 ? ModelId : _config.Model)}, " +
        $"{(_available ? "available" : "not available")}, endpoint {BaseUrl ?? "(not found)"}, " +
        $"{(LogprobsSupported ? "token probabilities on (or not yet tried)" : "no token probabilities")}" +
        (LastError.Length > 0 ? $", last error: {LastError}" : "");

    public void Dispose()
    {
        _http.Dispose();
        GC.SuppressFinalize(this);
    }

    [GeneratedRegex(@"https?://[A-Za-z0-9.\-]+:\d+")]
    protected static partial Regex UrlPattern();
}

/// <summary>
/// Foundry Local. Its port changes per run, so endpoint "auto" asks <c>foundry service status</c>
/// for it; a fixed URL in slm.endpoint skips that.
/// </summary>
public sealed class FoundryLocalAssist(SlmConfig config, HttpMessageHandler? handler = null)
    : OpenAiCompatibleAssist(config, handler)
{
    private readonly SlmConfig _config = config;

    protected override string Name => "Foundry Local";

    protected override async Task<string?> FindBaseUrlAsync(CancellationToken ct)
    {
        if (!string.Equals(_config.Endpoint, "auto", StringComparison.OrdinalIgnoreCase)) return _config.Endpoint.TrimEnd('/');
        try
        {
            using var process = Process.Start(new ProcessStartInfo("foundry", "service status")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null) return null;
            var output = await process.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var match = UrlPattern().Match(output);
            return match.Success ? match.Value + "/v1" : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null; // foundry CLI not installed
        }
    }
}

/// <summary>
/// OpenVINO Model Server (OpenAI API under /v1, e.g. ovms.exe --rest_port 8000). Same code
/// path as Foundry Local, only the base URL differs. Tested with OVMS 2026.5 and Phi-4-mini int4.
/// </summary>
public sealed class OpenVinoAssist(SlmConfig config, HttpMessageHandler? handler = null)
    : OpenAiCompatibleAssist(config, handler)
{
    private readonly SlmConfig _config = config;

    protected override string Name => "OpenVINO Model Server";

    protected override Task<string?> FindBaseUrlAsync(CancellationToken ct) =>
        Task.FromResult(string.IsNullOrWhiteSpace(_config.OpenVinoEndpoint) ? null : _config.OpenVinoEndpoint.TrimEnd('/'));
}

/// <summary>Picks the runtime from slm.runtime. Returns at once; the runtime connects in the background.</summary>
public static class LanguageAssist
{
    public static ILanguageAssist Create(SlmConfig config) =>
        !config.Enabled ? NullAssist.Instance : config.Runtime switch
        {
            "foundry_local" => new FoundryLocalAssist(config),
            "openvino" => new OpenVinoAssist(config),
            _ => NullAssist.Instance,
        };
}
