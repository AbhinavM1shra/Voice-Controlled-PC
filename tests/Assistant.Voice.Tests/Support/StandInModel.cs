using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Assistant.Voice.Tests;

/// <summary>
/// Stands in for the language model (27 Dec 2026: since 24 Dec every spoken test had run without one, so nobody saw that longer requests were off). A small
/// web server on this PC that is asked and answers as OpenVINO Model Server does, streamed or not. What it says is the test's own: the steps for a
/// sentence, one on each line.
/// </summary>
internal sealed class StandInModel : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, string> _answer;

    /// <param name="answer">The steps for what was said; "" is no step at all.</param>
    /// <param name="port">0: any that is free.</param>
    public StandInModel(Func<string, string> answer, int port = 0)
    {
        _answer = answer;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _ = ListenAsync();
    }

    /// <summary>As understand.yaml has it in slm.openvino_endpoint.</summary>
    public string Endpoint => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1";

    /// <summary>What it was asked to plan: the last thing that was said in each question.</summary>
    public ConcurrentQueue<string> Asked { get; } = new();

    private async Task ListenAsync()
    {
        try
        {
            while (true) _ = AnswerAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            while (await ReadAsync(stream) is var (path, body))
            {
                var (type, text) = path.EndsWith("/models", StringComparison.Ordinal)
                    ? ("application/json", """{"object":"list","data":[{"id":"OpenVINO/Qwen3-4B-int8-ov"}]}""")
                    : Reply(JsonNode.Parse(body)!.AsObject());
                var bytes = Encoding.UTF8.GetBytes(text);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\n\r\n"), _stop.Token);
                await stream.WriteAsync(bytes, _stop.Token);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Whoever asked has gone.
        }
    }

    private (string Type, string Text) Reply(JsonObject question)
    {
        var last = question["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>();
        // A planner's question has solved ones before it; the others are "are you there" and the warm-up.
        var isPlan = question["messages"]!.AsArray().Count > 3;
        if (isPlan) Asked.Enqueue(last);
        var answer = isPlan ? _answer(last) : "5";
        return question["stream"]?.GetValue<bool>() == true
            ? ("text/event-stream", $"data: {new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = answer } }) }.ToJsonString()}\n\ndata: [DONE]\n\n")
            : ("application/json", new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["finish_reason"] = "stop", ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = answer } }) }.ToJsonString());
    }

    /// <summary>One question with its body; null: there are no more.</summary>
    private async Task<(string Path, string Body)?> ReadAsync(NetworkStream stream)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 4 || head[^1] != '\n' || head[^3] != '\n')
        {
            if (await stream.ReadAsync(one, _stop.Token) == 0) return null;
            head.Add(one[0]);
        }
        var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n");
        var length = lines.Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Select(l => int.Parse(l[15..], System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
        var body = new byte[length];
        if (lines.Any(l => l.Equals("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase))) body = await ChunksAsync(stream);
        else await stream.ReadExactlyAsync(body, _stop.Token);
        return (lines[0].Split(' ')[1], Encoding.UTF8.GetString(body));
    }

    private async Task<byte[]> ChunksAsync(NetworkStream stream)
    {
        var all = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var size = "";
            while (!size.EndsWith("\r\n", StringComparison.Ordinal))
            {
                await stream.ReadExactlyAsync(one, _stop.Token);
                size += (char)one[0];
            }
            var part = new byte[Convert.ToInt32(size.Trim(), 16) + 2]; // and the end of its line
            await stream.ReadExactlyAsync(part, _stop.Token);
            if (part.Length == 2) return [.. all];
            all.AddRange(part[..^2]);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
