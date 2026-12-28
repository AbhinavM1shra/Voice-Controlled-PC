using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// An SLM served over the OpenAI chat-completions API on this machine (OpenVINO Model
/// Server). Never blocks startup: availability is checked in the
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
    private readonly HttpClient _slowHttp;

    private readonly SemaphoreSlim _one = new(1, 1);

    protected OpenAiCompatibleAssist(SlmConfig config, HttpMessageHandler? handler = null)
    {
        _config = config;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        // Each caller sets its own limit; this only stops a request no caller is waiting for any more.
        _http.Timeout = TimeSpan.FromSeconds(Math.Max(Math.Max(5, config.TimeoutMs / 1000.0 * 2), config.ColdToolTimeoutMs / 1000.0 + 5));
        // "Think more" (21 Dec 2026): an answer that thinks first may take minutes; its caller's token is its only limit.
        _slowHttp = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _slowHttp.Timeout = Timeout.InfiniteTimeSpan;
        BeginCheck();
    }

    /// <summary>e.g. http://127.0.0.1:5273/v1 (null until found).</summary>
    public string? BaseUrl { get; private set; }

    /// <summary>Requests answered, their prompts' tokens, and how many of those the server's cache already held.</summary>
    public SlmUsage Usage { get; } = new();

    /// <summary>The runtime's own id for slm.model.</summary>
    public string ModelId { get; private set; } = "";

    public string Model => ModelId;

    /// <summary>The runtime's id for slm.tool_model when the server serves it, else null: 6b uses the menu.</summary>
    public string? ToolModelId { get; private set; }

    public bool SupportsTools => _available && ToolModelId is not null;

    /// <summary>
    /// Two models (17 Dec 2026): the runtime's id for slm.vision.model when the server serves it and it
    /// reads images (slm.vision.models); with vision.model empty, the tool model when it reads images.
    /// Null: no request carries a picture.
    /// </summary>
    public string? VisionModelId { get; private set; }

    /// <summary>Vision, Week 2: a served model reads images (slm.vision.model), so requests may carry the window.</summary>
    public bool SupportsVision => SupportsTools && VisionModelId is not null;

    /// <summary>The served vision model, for the log (null when none).</summary>
    public string? VisionModel => SupportsVision ? VisionModelId : null;

    /// <summary>The served model one tool request goes to: the vision model when it carries a picture, else the tool model.</summary>
    public string? ModelFor(SlmToolRequest request) =>
        request.Image is { HasPicture: true } && SupportsVision ? VisionModelId : ToolModelId;

    /// <summary>The user message: text, or text and the image (OpenAI content parts) when one is sent and the model reads it.</summary>
    private JsonNode UserContent(SlmToolRequest request) =>
        request.Image is { HasPicture: true } image && SupportsVision
            ? new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = request.UserPrompt },
                new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = image.DataUrl } })
            : JsonValue.Create(request.UserPrompt)!;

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
            ToolModelId = _config.ToolModels.Select(alias => PickModel(ids, alias)).FirstOrDefault(id => id is not null);
            // Two models (17 Dec 2026): pictures go to slm.vision.model when it is served and reads images.
            VisionModelId = _config.Vision.Model.Length > 0
                ? PickModel(ids, _config.Vision.Model) is { } seeing && _config.Vision.Reads(seeing) ? seeing : null
                : _config.Vision.Reads(ToolModelId) ? ToolModelId : null;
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

    private void MarkDown(string why)
    {
        _available = false;
        LastError = why;
    }

    public async Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
    {
        if (!_available || BaseUrl is null) return null;
        var beside = request.Ask == SlmAsk.Remark; // one word, sent while the plan is being written: not queued behind it
        if (!beside && !await EnterAsync(request.Ask == SlmAsk.Prewarm, ct).ConfigureAwait(false)) return null;
        var watch = Stopwatch.StartNew();
        try
        {
            var (json, withLogprobs) = await ChatAsync(request, ct).ConfigureAwait(false);
            Usage.Count(PromptTokens(json), CachedTokens(json));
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
            if (!beside) _one.Release();
        }
    }

    /// <summary>
    /// Chat (21 Dec 2026): an answer or a written text from the planning model. No tools, thinking off, the
    /// temperature asked for, no stop at a new line. It does not take the one request slot: it runs beside
    /// the plan (OVMS batches the two), so the next command is not held up by a long text.
    /// </summary>
    public async Task<SlmReply?> ChatAsync(Chat.SlmChatRequest request, CancellationToken ct)
    {
        var model = ToolModelId ?? (ModelId.Length > 0 ? ModelId : null);
        if (!_available || BaseUrl is null || model is null) return null;
        var watch = Stopwatch.StartNew();
        var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt });
        foreach (var (user, assistant) in request.Turns)
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = user });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = assistant });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt });
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = messages,
        };
        if (request.Think is { } think) return await ThinkAnswerAsync(body, request, think, model, watch, ct).ConfigureAwait(false);
        ThinkingOff(body);
        try
        {
            using var response = await _http.PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            Usage.Count(PromptTokens(json), CachedTokens(json));
            var choice = json?["choices"]?[0];
            if (choice?["message"]?["content"] is not JsonValue v || !v.TryGetValue<string>(out var text)) return null;
            IsWarm = true;
            return new SlmReply(text, null)
            {
                Model = model,
                LatencyMs = watch.ElapsedMilliseconds,
                ConfidenceUnknown = true,
                Cut = choice["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var finish) && finish == "length",
                CompletionTokens = json?["usage"]?["completion_tokens"] is JsonValue ct2 && ct2.TryGetValue<int>(out var written) ? written : null,
            };
        }
        catch (HttpRequestException e)
        {
            LastError = $"chat: {e.Message}";
            return null;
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

    private static int? PromptTokens(JsonObject? json) =>
        json?["usage"]?["prompt_tokens"] is JsonValue v && v.TryGetValue<int>(out var tokens) ? tokens : null;

    /// <summary>usage.prompt_tokens_details.cached_tokens: the part of the prompt the server had read before.</summary>
    internal static int? CachedTokens(JsonObject? json) =>
        json?["usage"]?["prompt_tokens_details"]?["cached_tokens"] is JsonValue v && v.TryGetValue<int>(out var tokens) ? tokens : null;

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
        var beside = request.Beside && request.ReadLines is not null;
        if (!beside && !await EnterAsync(request.Prewarm, ct).ConfigureAwait(false)) return null;
        var watch = Stopwatch.StartNew();
        if (request.ReadLines is not null)
        {
            try
            {
                return await LinesAsync(request, watch, ct).ConfigureAwait(false);
            }
            finally
            {
                if (!beside) _one.Release();
            }
        }
        var body = new JsonObject
        {
            ["model"] = ModelFor(request),
            ["temperature"] = 0,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = UserContent(request) }),
            ["tools"] = request.Tools.DeepClone(),
            // Phase 4: a named tool, which the server enforces.
            ["tool_choice"] = request.ToolChoice is { Length: > 0 } named ? new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = named } } : "auto",
        };
        ThinkingOff(body);
        if (request.Sample) Sampling(body, _config.Sampling);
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
            Usage.Count(PromptTokens(json), CachedTokens(json));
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
                Model = ModelFor(request)!,
                LatencyMs = watch.ElapsedMilliseconds,
                PromptTokens = PromptTokens(json),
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


    /// <summary>The short planner's request (slm.planner: v2): example turns, no tools, the answer read as step lines.</summary>
    private async Task<SlmToolReply?> LinesAsync(SlmToolRequest request, Stopwatch watch, CancellationToken ct)
    {
        var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt });
        foreach (var (user, assistant) in request.Turns)
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = user });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = assistant });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt });
        var body = new JsonObject
        {
            ["model"] = ModelFor(request),
            ["temperature"] = 0,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = messages,
        };
        ThinkingOff(body);
        if (request.Sample) Sampling(body, _config.Sampling);
        if (request.Think is { } think) return await ThinkLinesAsync(body, request, think, watch, ct).ConfigureAwait(false);
        try
        {
            string content;
            bool cut;
            int? promptTokens;
            long? firstLineMs = null;
            if (request.ReadFirstLine is not null && request.OnCall is not null || request.StopWhen is not null)
            {
                // slm.stream_lines (21 Dec 2026): the first line can start while the rest is written.
                (content, cut, promptTokens, firstLineMs) = await StreamLinesAsync(body, request, watch, ct).ConfigureAwait(false);
            }
            else
            {
                using var response = await _http.PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
                Usage.Count(PromptTokens(json), CachedTokens(json));
                if (json?["choices"]?[0]?["message"] is not { } message) return null;
                content = message["content"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
                // Out of room: the line it was writing is never acted on.
                cut = json["choices"]![0]!["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var why) && why == "length";
                promptTokens = json["usage"]?["prompt_tokens"] is JsonValue pt && pt.TryGetValue<int>(out var p) ? p : null;
            }
            IsWarm = true;
            content = (cut ? V2.ShortPlanner.WholeLines(content) : content).Trim();
            var reply = new SlmToolReply(request.ReadLines!(content), content)
            {
                Model = body["model"]!.GetValue<string>(),
                LatencyMs = watch.ElapsedMilliseconds,
                FirstCallMs = firstLineMs ?? watch.ElapsedMilliseconds,
                Cut = cut,
                PromptTokens = promptTokens,
            };
            Dump(body, reply);
            return reply;
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message);
            return null;
        }
    }

    /// <summary>
    /// "Think more" (21 Dec 2026): an answer with thinking on, in up to <paramref name="think"/> tokens more than the
    /// answer's own. If the thinking is cut there, a second request without thinking gets its notes so far and answers.
    /// Only the answer comes back.
    /// </summary>
    private async Task<SlmReply?> ThinkAnswerAsync(JsonObject body, Chat.SlmChatRequest request, int think, string model, Stopwatch watch, CancellationToken ct)
    {
        body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = true };
        body["max_tokens"] = request.MaxTokens + think;
        try
        {
            var (json, message) = await PostChatAsync(body, ct, _slowHttp).ConfigureAwait(false);
            if (message is null) return null;
            var cut = Finished(json, "length");
            var (thoughts, answer, closed) = SplitThinking(message, cut);
            var tokens = Tokens(json, "completion_tokens");
            if (answer.Length == 0 || !closed)
            {
                var again = body.DeepClone().AsObject();
                ThinkingOff(again);
                again["max_tokens"] = request.MaxTokens;
                var last = again["messages"]!.AsArray()[^1]!.AsObject();
                last["content"] = $"{last["content"]!.GetValue<string>()}\n\nYour notes so far: {thoughts.Trim()}\nNow give only your answer.";
                (json, message) = await PostChatAsync(again, ct, _slowHttp).ConfigureAwait(false);
                if (message is null) return null;
                answer = message["content"] is JsonValue v && v.TryGetValue<string>(out var text) ? text.Trim() : "";
                cut = Finished(json, "length");
                tokens += Tokens(json, "completion_tokens");
            }
            IsWarm = true;
            return new SlmReply(answer, null)
            {
                Model = model,
                LatencyMs = watch.ElapsedMilliseconds,
                ConfidenceUnknown = true,
                Cut = cut,
                CompletionTokens = tokens,
                Thought = true,
            };
        }
        catch (HttpRequestException e)
        {
            LastError = $"chat: {e.Message}";
            return null;
        }
    }

    private static bool Finished(JsonObject? json, string reason) =>
        json?["choices"]?[0]?["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var why) && why == reason;

    /// <summary>
    /// slm.think (21 Dec 2026): the short planner's request with thinking on, not streamed. Capped (think &gt; 0):
    /// the first request may write at most that many tokens; if the thinking (or the steps after it) is cut there,
    /// a second request without thinking gets its notes so far after the user part and writes the steps.
    /// </summary>
    private async Task<SlmToolReply?> ThinkLinesAsync(JsonObject body, SlmToolRequest request, int think, Stopwatch watch, CancellationToken ct)
    {
        body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = true };
        body["max_tokens"] = think > 0 ? think : request.MaxTokens + 4096;
        try
        {
            var (json, message) = await PostChatAsync(body, ct, _slowHttp).ConfigureAwait(false);
            if (message is null) return null;
            var cut = json!["choices"]![0]!["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var why) && why == "length";
            var (thoughts, answer, closed) = SplitThinking(message, cut);
            var tokens = Tokens(json, "completion_tokens");
            var promptTokens = Tokens(json, "prompt_tokens");
            var thinkCut = false;
            if (cut || !closed && answer.Length == 0)
            {
                // Out of room while thinking or writing the steps: the notes so far go with a request that does not think.
                thinkCut = true;
                var again = body.DeepClone().AsObject();
                ThinkingOff(again);
                again["max_tokens"] = request.MaxTokens;
                var messages = again["messages"]!.AsArray();
                var last = messages[^1]!.AsObject();
                last["content"] = $"{last["content"]!.GetValue<string>()}\n\nYour notes so far: {thoughts.Trim()}\nNow write only the steps.";
                (json, message) = await PostChatAsync(again, ct, _slowHttp).ConfigureAwait(false);
                if (message is null) return null;
                answer = message["content"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
                cut = json!["choices"]![0]!["finish_reason"] is JsonValue f2 && f2.TryGetValue<string>(out var why2) && why2 == "length";
                tokens = tokens + Tokens(json, "completion_tokens");
            }
            IsWarm = true;
            answer = (cut ? V2.ShortPlanner.WholeLines(answer) : answer).Trim();
            var reply = new SlmToolReply(request.ReadLines!(answer), answer)
            {
                Model = body["model"]!.GetValue<string>(),
                LatencyMs = watch.ElapsedMilliseconds,
                FirstCallMs = watch.ElapsedMilliseconds,
                Cut = cut,
                PromptTokens = promptTokens,
                CompletionTokens = tokens,
                Thought = true,
                ThinkCut = thinkCut,
            };
            Dump(body, reply);
            return reply;
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message);
            return null;
        }
    }

    private async Task<(JsonObject? Json, JsonObject? Message)> PostChatAsync(JsonObject body, CancellationToken ct, HttpClient? http = null)
    {
        using var response = await (http ?? _http).PostAsJsonAsync($"{BaseUrl}/chat/completions", body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
        Usage.Count(PromptTokens(json), CachedTokens(json));
        return (json, json?["choices"]?[0]?["message"] as JsonObject);
    }

    private static int? Tokens(JsonObject? json, string name) =>
        json?["usage"]?[name] is JsonValue t && t.TryGetValue<int>(out var n) ? n : null;

    /// <summary>
    /// A thinking answer's notes and steps: the server's reasoning_content when it splits them, else the text before and
    /// after "&lt;/think&gt;" (the template opens the thinking itself, so the answer may hold only the closing tag).
    /// Closed: the thinking ended. With no tag at all, text cut off (<paramref name="cut"/>) is thinking that never ended.
    /// </summary>
    public static (string Thoughts, string Answer, bool Closed) SplitThinking(JsonObject message, bool cut)
    {
        var content = message["content"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
        if (message["reasoning_content"] is JsonValue r && r.TryGetValue<string>(out var reasoning) && reasoning.Length > 0)
            return (reasoning, content.Trim(), content.Trim().Length > 0);
        var end = content.IndexOf("</think>", StringComparison.Ordinal);
        if (end < 0)
            return content.Contains("<think>", StringComparison.Ordinal) || cut ? (content.Replace("<think>", "", StringComparison.Ordinal), "", false) : ("", content.Trim(), true);
        return (content[..end].Replace("<think>", "", StringComparison.Ordinal), content[(end + "</think>".Length)..].Trim(), true);
    }

    /// <summary>
    /// slm.stream_lines (21 Dec 2026, from Qwen-Agent, which reads tool calls out of a reply still streaming): the
    /// short planner's answer streamed. When its first whole line is written, <see cref="SlmToolRequest.ReadFirstLine"/>
    /// reads it, and a call it gives goes to <see cref="SlmToolRequest.OnCall"/> while the model writes the rest.
    /// Returns the whole text as the unstreamed request does; FirstLineMs is when the first line was whole.
    /// </summary>
    private async Task<(string Content, bool Cut, int? PromptTokens, long? FirstLineMs)> StreamLinesAsync(JsonObject body, SlmToolRequest request,
        Stopwatch watch, CancellationToken ct)
    {
        body["stream"] = true;
        body["stream_options"] = new JsonObject { ["include_usage"] = true };
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/chat/completions") { Content = JsonContent.Create(body) };
        using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var lines = new StreamReader(stream);
        var content = new System.Text.StringBuilder();
        var cut = false;
        int? promptTokens = null;
        long? firstLineMs = null;
        while (await lines.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            JsonObject? chunk;
            try
            {
                chunk = JsonNode.Parse(data) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }
            if (chunk?["usage"]?["prompt_tokens"] is JsonValue pt && pt.TryGetValue<int>(out var p))
            {
                promptTokens = p;
                Usage.Count(p, CachedTokens(chunk));
            }
            // The last chunk (usage) has "choices": [].
            var choice = chunk?["choices"] is JsonArray { Count: > 0 } choices ? choices[0] : null;
            if (choice?["delta"]?["content"] is JsonValue c && c.TryGetValue<string>(out var text)) content.Append(text);
            if (choice?["finish_reason"] is JsonValue f && f.TryGetValue<string>(out var why) && why == "length") cut = true;
            if (firstLineMs is null && FirstWholeLine(content.ToString()) is { } first)
            {
                firstLineMs = watch.ElapsedMilliseconds;
                // A line the caller cannot use alone waits for the whole answer, as before.
                if (request.ReadFirstLine?.Invoke(first) is { } call) request.OnCall?.Invoke(call);
            }
            // slm.goal_lane: nothing more is needed; leaving the stream ends the request on the server.
            if (request.StopWhen is { } enough && enough(content.ToString())) return (V2.ShortPlanner.WholeLines(content.ToString()), false, promptTokens, firstLineMs);
        }
        return (content.ToString(), cut, promptTokens, firstLineMs);
    }

    /// <summary>The first line of a streaming answer that is not empty and has its end written; null until there is one.</summary>
    public static string? FirstWholeLine(string text)
    {
        var start = 0;
        while (text.IndexOf('\n', start) is >= 0 and var end)
        {
            var line = text[start..end].Trim();
            if (line.Length > 0) return line;
            start = end + 1;
        }
        return null;
    }

    /// <summary>
    /// For measuring only: with the environment variable ASSISTANT_SLM_DUMP set to a folder, each planner request
    /// and its answer are written there. Off when unset; the files hold what was said and what is on screen.
    /// </summary>
    private static void Dump(JsonObject body, SlmToolReply reply)
    {
        if (Environment.GetEnvironmentVariable("ASSISTANT_SLM_DUMP") is not { Length: > 0 } folder) return;
        try
        {
            Directory.CreateDirectory(folder);
            var file = new JsonObject
            {
                ["request"] = body.DeepClone(),
                ["answer"] = reply.Content,
                ["calls"] = new JsonArray([.. reply.Calls.Select(c => (JsonNode?)$"{c.Name}({c.RawArguments})")]),
                ["prompt_tokens"] = reply.PromptTokens,
                ["first_call_ms"] = reply.FirstCallMs,
                ["total_ms"] = reply.LatencyMs,
            };
            File.WriteAllText(Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HHmmss-fff}.json")), file.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException)
        {
            // Measuring only.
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
            await using var reading = new OpenRead(lines, ct);
            var lastProgress = watch.ElapsedMilliseconds;
            while (!reader.Finished)
            {
                var read = reading.NextLine();
                if (request.FirstCallMs > 0 && reader.Completed.Count == 0)
                {
                    // Before the first call: a server that sends nothing usable in time has failed, so
                    // the utterance (and every one queued behind it) is not held for the whole limit.
                    var left = request.FirstCallMs - watch.ElapsedMilliseconds;
                    if (left <= 0 || await Task.WhenAny(read, Task.Delay((int)left, ct)).ConfigureAwait(false) != read)
                    {
                        if (reader.Content.Trim().Length > 0)
                        {
                            cut = true; // the model is answering in words, not calls: what it said so far
                            break;
                        }
                        throw new TimeoutException($"no tool call within {request.FirstCallMs} ms");
                    }
                }
                // The budget counts from the last complete call (before the first: FirstCallMs, else the caller's timeout).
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
            Usage.Count(reader.PromptTokens, reader.CachedTokens);
            var answer = new SlmToolReply([.. reader.Completed], reader.Content)
            {
                Model = body["model"]!.GetValue<string>(),
                LatencyMs = watch.ElapsedMilliseconds,
                PromptTokens = reader.PromptTokens,
                Cut = cut,
                FirstCallMs = firstCall,
                Error = reader.Error,
            };
            Dump(body, answer);
            return answer;
        }
        catch (HttpRequestException e)
        {
            MarkDown(e.Message);
            return null;
        }
    }

    /// <summary>
    /// The lines of a streamed reply that may be left before its end. Leaving while a line was still being read put the
    /// connection back in the pool with the end of that reply to come, and the next request on it read that as its own
    /// answer: "invalid status line: '0'", and the model was marked down (25 Dec 2026, about 1 aim in 50). The read is
    /// ended first, which closes the connection; a reply read to its end keeps it.
    /// </summary>
    private sealed class OpenRead(StreamReader lines, CancellationToken ct) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private Task<string?>? _read;

        public Task<string?> NextLine() => _read = lines.ReadLineAsync(_stop.Token).AsTask();

        public async ValueTask DisposeAsync()
        {
            if (_read is { IsCompleted: false })
            {
                _stop.Cancel();
                // How it ended does not matter: nobody reads this reply any more.
                await ((Task)_read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            _stop.Dispose();
        }
    }
    /// <summary>
    /// Thinking off, on every request (tool calls, menu picks, the start-up test question): Qwen3 and
    /// Qwen3.5 think by default, and a short answer then comes back empty (17 Dec 2026, Qwen3.5-4B:
    /// "What is 2 + 3?" answered "" until this went on the menu path too). A template that has no
    /// thinking (Phi-4-mini) ignores it.
    /// </summary>
    /// <summary>
    /// Phase 1 (17 Dec 2026), slm.sampling: the planner's temperature, and top_p, top_k and
    /// presence_penalty when set (OVMS takes all four on chat completions). Unset: as before.
    /// </summary>
    internal static void Sampling(JsonObject body, SamplingConfig sampling)
    {
        body["temperature"] = sampling.Temperature;
        if (sampling.TopP is { } topP) body["top_p"] = topP;
        if (sampling.TopK is { } topK) body["top_k"] = topK;
        if (sampling.PresencePenalty is { } presence) body["presence_penalty"] = presence;
        if (sampling.Seed is { } seed) body["seed"] = seed;
    }

    internal static void ThinkingOff(JsonObject body) =>
        body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };

    /// <summary>The server's JSON, and whether it was asked for (and accepted) logprobs.</summary>
    private async Task<(JsonObject? Json, bool WithLogprobs)> ChatAsync(SlmRequest request, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = ModelId,
            ["temperature"] = 0,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = new JsonArray(
                [new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                .. request.Turns.SelectMany(t => new JsonNode[] { new JsonObject { ["role"] = "user", ["content"] = t.User }, new JsonObject { ["role"] = "assistant", ["content"] = t.Assistant } }),
                new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt }]),
        };
        ThinkingOff(body);
        if (request.MaxTokens > 1) body["stop"] = new JsonArray("\n");
        // The menu asked of the tool model (Qwen3 served alone): thinking off, as in CallToolsAsync.
        // With it on, Qwen3's first tokens open a think block and a one-token answer is junk
        // ("What is 2 + 3?" got "ência" instead of "5", 2026-12-14). Phi-4-mini has no such switch.
        if (ToolModelId is not null && ModelId == ToolModelId)
            body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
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
        (ToolModelId is { } tool ? $", planning with {tool}" + (VisionModelId is { } seeing && seeing != tool ? $", seeing with {seeing}" : "")
            : $", but {_config.ToolModel} is not served: the menu is used") +
        (LastError.Length > 0 ? $", last error: {LastError}" : "");

    public void Dispose()
    {
        _slowHttp.Dispose();
        _http.Dispose();
        GC.SuppressFinalize(this);
    }

}

/// <summary>
/// OpenVINO Model Server (OpenAI API under /v1, e.g. ovms.exe --rest_port 8000).
/// Tested with OVMS 2026.5 and Phi-4-mini int4.
/// </summary>
public sealed class OpenVinoAssist(SlmConfig config, HttpMessageHandler? handler = null)
    : OpenAiCompatibleAssist(config, handler)
{
    private readonly SlmConfig _config = config;

    protected override string Name => "OpenVINO Model Server";

    protected override Task<string?> FindBaseUrlAsync(CancellationToken ct) =>
        Task.FromResult(string.IsNullOrWhiteSpace(_config.OpenVinoEndpoint) ? null : _config.OpenVinoEndpoint.TrimEnd('/'));
}

/// <summary>The model client, or none when slm.enabled is off. Returns at once; the runtime connects in the background.</summary>
public static class LanguageAssist
{
    public static ILanguageAssist Create(SlmConfig config) =>
        config.Enabled ? new OpenVinoAssist(config) : NullAssist.Instance;
}
