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

    // One request at a time (field run 10 Dec 2026, third run): a prewarm and a real request in
    // flight together were the last thing OVMS logged before it stopped answering. A prewarm
    // never waits (it is skipped while anything runs); a real request waits its turn.
    private readonly SemaphoreSlim _one = new(1, 1);

    protected OpenAiCompatibleAssist(SlmConfig config, HttpMessageHandler? handler = null)
    {
        _config = config;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        // Each caller sets its own limit; this only stops a request no caller is waiting for any more.
        _http.Timeout = TimeSpan.FromSeconds(Math.Max(Math.Max(5, config.TimeoutMs / 1000.0 * 2), config.ColdToolTimeoutMs / 1000.0 + 5));
        BeginCheck();
    }

    /// <summary>e.g. http://127.0.0.1:5273/v1 (null until found).</summary>
    public string? BaseUrl { get; private set; }

    /// <summary>The runtime's own id for slm.model.</summary>
    public string ModelId { get; private set; } = "";

    public string Model => ModelId;

    /// <summary>The runtime's id for slm.tool_model when the server serves it (slm.mode tool_calls), else null: 6b uses the menu.</summary>
    public string? ToolModelId { get; private set; }

    public bool SupportsTools => _available && ToolModelId is not null;

    /// <summary>
    /// True while requests ask for token probabilities (the confidence of a pick). A refusal (400 or
    /// 422) retries that one request without them; only <see cref="LogprobsRefusalsToGiveUp"/>
    /// refusals in a row turn them off for the session.
    /// </summary>
    public bool LogprobsSupported { get; private set; } = true;

    /// <summary>Refusals in a row before logprobs stay off (one bad request must not cost the session its confidence).</summary>
    public const int LogprobsRefusalsToGiveUp = 3;

    /// <summary>Logprobs refusals since the last request the server accepted with them.</summary>
    public int LogprobsRefusalsInARow { get; private set; }

    public string LastError { get; private set; } = "";

    /// <summary>False until the server has answered one request: the first one compiles the model on the GPU and is slow.</summary>
    public bool IsWarm { get; private set; }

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
            ToolModelId = SlmModes.UsesTools(_config.Mode) && _config.ToolModel.Length > 0 ? PickModel(ids, _config.ToolModel) : null;
            // Only the tool model served (OVMS runs one model at a time here): the menu asks it too.
            ModelId = PickModel(ids, _config.Model) ?? ToolModelId ?? _config.Model;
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

    /// <summary>
    /// Turns the model's thinking off in a chat request. OVMS: <c>chat_template_kwargs.enable_thinking
    /// false</c> on tool calls (Qwen3's template). Ollama ignores that and thinks by default, and a menu
    /// pick (one token) then comes back empty, so there <c>reasoning_effort: "none"</c> goes on every
    /// request (Ollama 0.40, qwen3.5:4b, 10 Dec 2026: a two-call answer in 4.3 s instead of 10.5 s).
    /// </summary>
    public static void ThinkingOff(JsonObject body, string runtime, bool tools)
    {
        if (runtime == SlmRuntimes.Ollama) body["reasoning_effort"] = "none";
        else if (tools) body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
    }

    private void MarkDown(string why)
    {
        _available = false;
        LastError = why;
    }

    public async Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
    {
        if (!_available || BaseUrl is null) return null;
        if (!await EnterAsync(request.Ask == SlmAsk.Prewarm, ct).ConfigureAwait(false)) return null;
        var watch = Stopwatch.StartNew();
        try
        {
            var (json, withLogprobs) = await ChatAsync(request, ct).ConfigureAwait(false);
            var choice = json?["choices"]?[0];
            var text = choice?["message"]?["content"]?.GetValue<string>();
            if (text is null) return null;
            IsWarm = true;
            // Asked without logprobs (refused, or off): this pick's confidence is unknown, not sure.
            return new SlmReply(text, withLogprobs ? Probability(choice!["logprobs"]) : null)
            {
                Model = ModelId,
                LatencyMs = watch.ElapsedMilliseconds,
                ConfidenceUnknown = !withLogprobs,
            };
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message); // service died: grammar only until the next check succeeds
            return null;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>
    /// Takes the one request slot: a prewarm only if it is free now (false: skip it), a real
    /// request when its turn comes. The caller releases it.
    /// </summary>
    private async Task<bool> EnterAsync(bool prewarm, CancellationToken ct)
    {
        if (prewarm) return _one.Wait(0, CancellationToken.None);
        await _one.WaitAsync(ct).ConfigureAwait(false);
        return true;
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

    /// <summary>
    /// Issue 7: one request with <c>tools</c> to slm.tool_model (OpenAI chat completions; OVMS
    /// parses Qwen3's calls with its hermes3 tool parser). Thinking off, temperature 0, no logprobs
    /// (OVMS gives none with tools on the NPU, and a call is several tokens). A refusal (400 or 422)
    /// gives null, and 6b falls back to the menu for that utterance.
    /// </summary>
    public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
    {
        if (!_available || BaseUrl is null || ToolModelId is null) return null;
        if (!await EnterAsync(request.Prewarm, ct).ConfigureAwait(false)) return null;
        var watch = Stopwatch.StartNew();
        var body = new JsonObject
        {
            ["model"] = ToolModelId,
            ["temperature"] = 0,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt }),
            ["tools"] = request.Tools.DeepClone(),
            // Phase 4 (slm.route_settings): a named tool, which the server enforces.
            ["tool_choice"] = request.ToolChoice is { Length: > 0 } named ? new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = named } } : "auto",
        };
        ThinkingOff(body, _config.Runtime, tools: true);
        if (request.Stream)
        {
            try
            {
                return await StreamToolsAsync(body, request, watch, ct).ConfigureAwait(false);
            }
            finally
            {
                _one.Release();
            }
        }
        try
        {
            using var response = await _http.PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                LastError = $"tools refused ({(int)response.StatusCode}); 6b used the menu";
                return null;
            }
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var message = json?["choices"]?[0]?["message"];
            if (message is null) return null;
            IsWarm = true;
            var calls = (message["tool_calls"] as JsonArray ?? [])
                .Select(c => c?["function"] is JsonObject fn && fn["name"] is JsonValue n && n.TryGetValue<string>(out var name) ? SlmTools.Call(name, fn["arguments"]) : null)
                .OfType<SlmToolCall>()
                .ToList();
            var content = message["content"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
            return new SlmToolReply(calls, content)
            {
                Model = ToolModelId,
                LatencyMs = watch.ElapsedMilliseconds,
                PromptTokens = json?["usage"]?["prompt_tokens"] is JsonValue pt && pt.TryGetValue<int>(out var p) ? p : null,
            };
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message);
            return null;
        }
        finally
        {
            _one.Release();
        }
    }


    /// <summary>
    /// Phase 3: the tool request streamed. Each call goes to the request's OnCall as soon as it is
    /// complete; when a step's budget runs out with no next call, the calls so far are the answer.
    /// </summary>
    private async Task<SlmToolReply?> StreamToolsAsync(JsonObject body, SlmToolRequest request, Stopwatch watch, CancellationToken ct)
    {
        body["stream"] = true;
        body["stream_options"] = new JsonObject { ["include_usage"] = true };
        var reader = new Context.ToolCallStream();
        long? firstCall = null;
        var cut = false;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/chat/completions") { Content = JsonContent.Create(body) };
            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                LastError = $"tools refused ({(int)response.StatusCode}); 6b used the menu";
                return null;
            }
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var lines = new StreamReader(stream);
            var lastProgress = watch.ElapsedMilliseconds;
            while (!reader.Finished)
            {
                var read = lines.ReadLineAsync(ct).AsTask();
                // The budget counts from the last complete call (before the first: the caller's timeout).
                if (request.StepBudgetMs > 0 && reader.Completed.Count > 0)
                {
                    var left = request.StepBudgetMs - (watch.ElapsedMilliseconds - lastProgress);
                    if (left <= 0 || await Task.WhenAny(read, Task.Delay((int)left, ct)).ConfigureAwait(false) != read)
                    {
                        cut = !reader.Ended;
                        break;
                    }
                }
                var line = await read.ConfigureAwait(false);
                if (line is null)
                {
                    foreach (var call in reader.Finish()) request.OnCall?.Invoke(call);
                    break;
                }
                foreach (var call in reader.Feed(line))
                {
                    firstCall ??= watch.ElapsedMilliseconds;
                    lastProgress = watch.ElapsedMilliseconds;
                    request.OnCall?.Invoke(call);
                }
            }
            IsWarm = true;
            return new SlmToolReply([.. reader.Completed], reader.Content)
            {
                Model = ToolModelId!,
                LatencyMs = watch.ElapsedMilliseconds,
                PromptTokens = reader.PromptTokens,
                Cut = cut,
                FirstCallMs = firstCall,
            };
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message);
            return null;
        }
    }
    /// <summary>The server's JSON, and whether it was asked for (and accepted) logprobs.</summary>
    private async Task<(JsonObject? Json, bool WithLogprobs)> ChatAsync(SlmRequest request, CancellationToken ct)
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
        ThinkingOff(body, _config.Runtime, tools: false);
        if (request.MaxTokens > 1) body["stop"] = new JsonArray("\n");
        if (LogprobsSupported)
        {
            body["logprobs"] = true;
            using var first = await _http.PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
            if (first.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity))
            {
                first.EnsureSuccessStatusCode();
                LogprobsRefusalsInARow = 0;
                return (await first.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false), true);
            }
            // Refused: retry this request only without logprobs; the next request asks again.
            if (++LogprobsRefusalsInARow >= LogprobsRefusalsToGiveUp) LogprobsSupported = false;
            LastError = LogprobsSupported
                ? $"logprobs refused ({(int)first.StatusCode}); that pick had unknown confidence"
                : $"logprobs refused {LogprobsRefusalsInARow} times in a row; off for this session, picks have unknown confidence";
            body.Remove("logprobs");
        }

        using var response = await _http.PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false), false);
    }

    public string Describe() =>
        $"{Name}, model {(ModelId.Length > 0 ? ModelId : _config.Model)}, " +
        $"{(_available ? "available" : "not available")}, endpoint {BaseUrl ?? "(not found)"}, " +
        $"{(LogprobsSupported ? "token probabilities on (or not yet tried)" : "no token probabilities (picks have unknown confidence)")}" +
        (LogprobsSupported && LogprobsRefusalsInARow > 0 ? $", {LogprobsRefusalsInARow} logprobs refusal(s) in a row" : "") +
        (!SlmModes.UsesTools(_config.Mode) ? ", mode menu"
            : ToolModelId is { } tool ? $", mode {_config.Mode} with {tool}"
            : $", mode {_config.Mode} but {_config.ToolModel} is not served: the menu is used") +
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

/// <summary>
/// Ollama (OpenAI API under /v1; <c>ollama serve</c>, port 11434). Same code path as OVMS; only the
/// base URL and how thinking is turned off differ (<see cref="OpenAiCompatibleAssist.ThinkingOff"/>).
/// Tried with Ollama 0.40 and qwen3.5:4b on the CPU: tool calls and token probabilities both work.
/// </summary>
public sealed class OllamaAssist(SlmConfig config, HttpMessageHandler? handler = null)
    : OpenAiCompatibleAssist(config, handler)
{
    private readonly SlmConfig _config = config;

    protected override string Name => "Ollama";

    protected override Task<string?> FindBaseUrlAsync(CancellationToken ct) =>
        Task.FromResult(string.IsNullOrWhiteSpace(_config.OllamaEndpoint) ? null : _config.OllamaEndpoint.TrimEnd('/'));
}

/// <summary>Picks the runtime from slm.runtime. Returns at once; the runtime connects in the background.</summary>
public static class LanguageAssist
{
    public static ILanguageAssist Create(SlmConfig config) =>
        !config.Enabled ? NullAssist.Instance : config.Runtime switch
        {
            "foundry_local" => new FoundryLocalAssist(config),
            SlmRuntimes.OpenVino => new OpenVinoAssist(config),
            SlmRuntimes.Ollama => new OllamaAssist(config),
            _ => NullAssist.Instance,
        };
}
