using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Assistant.Voice.Tests;

/// <summary>A web server that can do everything a bad internet does.</summary>
internal sealed class SmallServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private bool _hung;

    public SmallServer()
    {
        _listener.Start();
        _ = ListenAsync();
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");

    public Dictionary<string, byte[]> Files { get; } = [];

    public List<string> Asked { get; } = [];

    public long Sent { get; private set; }

    public int? BreakAfter { get; set; }

    public int? HangAfter { get; set; }

    public int? BytesPerSecond { get; set; }

    public int? Says { get; set; }

    public bool IsGone { get; set; }

    public bool KnowsRanges { get; set; } = true;

    public bool TellsSize { get; set; } = true;

    private async Task ListenAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = AnswerAsync(client);
            }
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
            if (IsGone) return;
            await using var stream = client.GetStream();
            var text = new StringBuilder();
            var one = new byte[1];
            while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one, _stop.Token) == 0) return;
                text.Append((char)one[0]);
            }
            var request = text.ToString();
            var path = request.Split(' ')[1];
            var range = request.Split("\r\n").FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) ?? "";
            lock (Asked) Asked.Add($"{path} {range}".Trim());
            if (Says is { } code || !Files.TryGetValue(path, out var bytes))
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {Says ?? 404} No\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token);
                return;
            }
            var from = KnowsRanges && range.Length > 0 ? int.Parse(range.Split('=')[1].TrimEnd('-')) : 0;
            var head = (from > 0 ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{bytes.Length - 1}/{bytes.Length}\r\n" : "HTTP/1.1 200 OK\r\n")
                + (TellsSize ? $"Content-Length: {bytes.Length - from}\r\n" : "") + "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
            var end = BreakAfter is { } most ? Math.Min(bytes.Length, from + most) : bytes.Length;
            for (var at = from; at < end;)
            {
                if (HangAfter is { } hang && !_hung && at - from >= hang)
                {
                    _hung = true;
                    await Task.Delay(Timeout.Infinite, _stop.Token);
                }
                var piece = Math.Min(BytesPerSecond is { } speed ? speed / 50 : 65536, end - at);
                await stream.WriteAsync(bytes.AsMemory(at, piece), _stop.Token);
                at += piece;
                Sent += piece;
                if (BytesPerSecond is not null) await Task.Delay(20, _stop.Token);
            }
            await stream.FlushAsync(_stop.Token);
            if (end < bytes.Length)
            {
                // What was sent arrives, and then the connection is gone.
                client.Client.Shutdown(SocketShutdown.Send);
                await Task.Delay(50, _stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
