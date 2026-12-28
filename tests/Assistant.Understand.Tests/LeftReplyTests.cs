using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;

namespace Assistant.Understand.Tests;

/// <summary>
/// A streamed reply left before its end (25 Dec 2026): an aim stops at its first complete call. The rest of that reply
/// then came on a connection already back in the pool, and the next request read it as its own answer ("invalid status
/// line: '0'"). Over a real local socket, since the connection pool is what went wrong.
/// </summary>
public class LeftReplyTests
{
    private static string Call(int index, string name, string arguments) =>
        $$$"""data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":{{{index}}},"function":{"name":"{{{name}}}","arguments":{{{JsonValue.Create(arguments)!.ToJsonString()}}}}}]},"finish_reason":null}]}""" + "\n\n";

    private const string End = """data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""" + "\n\ndata: [DONE]\n\n";

    /// <summary>A small HTTP server with chunked replies: two calls, a pause the test holds, then the end.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public Server(bool pause)
        {
            _listener.Start();
            _ = AcceptAsync(pause);
        }

        public string Endpoint => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1";

        /// <summary>The connection each question came on.</summary>
        public List<int> Questions { get; } = [];

        /// <summary>Set when the client closed a connection whose reply was not at its end.</summary>
        public TaskCompletionSource Left { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => _listener.Stop();

        private async Task AcceptAsync(bool pause)
        {
            for (var n = 1; ; n++)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    return;
                }
                _ = ServeAsync(client, n, pause);
            }
        }

        private async Task ServeAsync(TcpClient client, int connection, bool pause)
        {
            using var _ = client;
            client.NoDelay = true;
            var stream = client.GetStream();
            try
            {
                while (await RequestAsync(stream) is { } head)
                {
                    if (head.StartsWith("GET", StringComparison.Ordinal))
                    {
                        const string models = """{"data":[{"id":"OpenVINO/Qwen3-4B-int4-ov"}]}""";
                        await SendAsync(stream, $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {models.Length}\r\n\r\n{models}");
                        continue;
                    }
                    lock (Questions) Questions.Add(connection);
                    await SendAsync(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\n\r\n");
                    // The first call is complete when the second begins.
                    await SendAsync(stream, Chunk(Call(0, "click_point", """{"x":1,"y":2}""")) + Chunk(Call(1, "click_point", """{"x":1""")));
                    if (pause)
                    {
                        // The client says nothing more on this connection, so a read that ends means it closed it.
                        await stream.ReadAsync(new byte[1]).AsTask().ContinueWith(_ => Left.TrySetResult(), TaskScheduler.Default);
                        return;
                    }
                    await SendAsync(stream, Chunk(End) + "0\r\n\r\n");
                }
            }
            catch (IOException)
            {
                // The client is gone.
            }
        }

        private static string Chunk(string text) => $"{Encoding.UTF8.GetByteCount(text):x}\r\n{text}\r\n";

        private static Task SendAsync(NetworkStream stream, string text) => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

        /// <summary>One request's head, its body read too; null when the client closed.</summary>
        private static async Task<string?> RequestAsync(NetworkStream stream)
        {
            var head = await UntilAsync(stream, "\r\n\r\n");
            if (head is null) return null;
            if (Regex.Match(head, @"content-length: (\d+)", RegexOptions.IgnoreCase) is { Success: true } length) await stream.ReadExactlyAsync(new byte[int.Parse(length.Groups[1].Value)]);
            else if (head.Contains("chunked", StringComparison.OrdinalIgnoreCase)) await UntilAsync(stream, "0\r\n\r\n");
            return head;
        }

        private static async Task<string?> UntilAsync(NetworkStream stream, string end)
        {
            var text = new StringBuilder();
            var one = new byte[1];
            while (text.Length < end.Length || text.ToString(text.Length - end.Length, end.Length) != end)
            {
                if (await stream.ReadAsync(one) == 0) return null;
                text.Append((char)one[0]);
            }
            return text.ToString();
        }
    }

    private static async Task<OpenVinoAssist> ConnectedAsync(Server server)
    {
        var assist = new OpenVinoAssist(new SlmConfig { Enabled = true, Model = "phi-4-mini", ToolModel = "qwen3-4b", OpenVinoEndpoint = server.Endpoint });
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        return assist;
    }

    /// <summary>As the aim asks: done at the first complete call. With no budget the reply is read to its end.</summary>
    private static SlmToolRequest Ask(int budget) => new("system", "user", [new JsonObject { ["type"] = "function" }], 100, "click it") { Stream = true, StepBudgetMs = budget };

    [Fact]
    public async Task A_reply_left_early_closes_its_connection_at_once()
    {
        using var server = new Server(pause: true);
        using var assist = await ConnectedAsync(server);

        var reply = await assist.CallToolsAsync(Ask(budget: 1), CancellationToken.None);

        Assert.Equal("click_point", reply!.Calls[0].Name);
        // .NET gives up on the rest of a reply after 2 s by itself; until then the connection could be used again.
        await server.Left.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task The_next_request_after_a_reply_left_early_has_a_connection_of_its_own()
    {
        using var server = new Server(pause: true);
        using var assist = await ConnectedAsync(server);

        for (var i = 0; i < 5; i++) Assert.Single((await assist.CallToolsAsync(Ask(budget: 1), CancellationToken.None))!.Calls);

        // Each asked once, and none on a connection that had carried another.
        Assert.Equal(5, server.Questions.Count);
        Assert.Equal(5, server.Questions.Distinct().Count());
        Assert.True(assist.IsAvailable);
    }

    [Fact]
    public async Task A_reply_read_to_its_end_keeps_its_connection()
    {
        using var server = new Server(pause: false);
        using var assist = await ConnectedAsync(server);

        for (var i = 0; i < 3; i++) Assert.Equal(2, (await assist.CallToolsAsync(Ask(budget: 0), CancellationToken.None))!.Calls.Count);

        Assert.Equal(3, server.Questions.Count);
        Assert.Single(server.Questions.Distinct());
    }

    [Fact]
    public async Task A_server_that_is_gone_is_noticed_at_the_first_request()
    {
        var server = new Server(pause: true);
        using var assist = await ConnectedAsync(server);
        await assist.CallToolsAsync(Ask(budget: 1), CancellationToken.None);
        server.Dispose();

        Assert.Null(await assist.CallToolsAsync(Ask(budget: 1), CancellationToken.None));
        Assert.False(assist.SupportsTools);
    }
}
