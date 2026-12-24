using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Assistant.Understand;
using Assistant.Understand.Config;

namespace Assistant.Voice;

/// <summary>Where each kind of model is on this PC; null: it is not there.</summary>
/// <param name="Speech">The folder with the speech recogniser and the voice detector.</param>
/// <param name="Camera">The folder with the camera's models.</param>
/// <param name="CameraCache">Where OpenVINO keeps what it has made of them.</param>
/// <param name="Language">The folder with "OpenVINO/Qwen3-4B-int8-ov" and the like.</param>
/// <param name="LanguageCache">Where the model server keeps what it has made of them; null: next to them, as its script has it.</param>
public sealed record ModelPlaces(string? Speech, string? Camera, string CameraCache, string? Language, string? LanguageCache = null)
{
    /// <param name="cache">The folder for the caches.</param>
    /// <param name="isShared">Models with a cache next to them, as the console makes it, keep that one: it takes a while to make. False: nothing is ever written next to the models.</param>
    public static ModelPlaces Of(PartsOnDisk disk, string cache, bool isShared) => new(disk.SpeechFolder ?? disk.Models, disk.CameraFolder,
        isShared && disk.CameraFolder is { } camera && Path.Combine(camera, "cache") is var next && Directory.Exists(next) ? next : Path.Combine(cache, "vision"),
        disk.LanguageModel is { } model ? Path.GetDirectoryName(Path.GetDirectoryName(model)) : null, isShared ? null : Path.Combine(cache, "requests"));
}

/// <summary>The model server's port. When another program has it (24 Dec 2026), the app takes the next free one, and not that program's answers.</summary>
internal static class ModelPort
{
    private const int Tries = 20;

    /// <summary>The settings with an address that this PC has free, or where a model server answers already.</summary>
    /// <param name="isTaken">Something listens on a port of this PC.</param>
    /// <param name="isModelServer">A model server answers at this address.</param>
    public static async Task<UnderstandData> FreeAsync(UnderstandData data, Action<string> print, Func<int, bool>? isTaken = null, Func<string, Task<bool>>? isModelServer = null)
    {
        var slm = data.Config.Slm;
        (isTaken, isModelServer) = (isTaken ?? IsTaken, isModelServer ?? IsModelServerAsync);
        if (SlmServer.LocalPort(slm.OpenVinoEndpoint) is not { } port || !isTaken(port) || await isModelServer(slm.OpenVinoEndpoint).ConfigureAwait(false)) return data;
        for (var other = port + 1; other <= port + Tries && other <= 65535; other++)
        {
            if (isTaken(other)) continue;
            var address = new UriBuilder(slm.OpenVinoEndpoint) { Port = other }.Uri.ToString();
            print($"  Block 6b: another program has port {port.ToString(System.Globalization.CultureInfo.InvariantCulture)}, so the model server gets {other.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            return data with { Config = data.Config with { Slm = slm with { OpenVinoEndpoint = address } } };
        }
        return data;
    }

    private static bool IsTaken(int port)
    {
        try
        {
            // Windows keeps some ports back for itself, so nobody listens there and they can't be had, either.
            using var here = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            here.Start();
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    private static async Task<bool> IsModelServerAsync(string address)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            // The list of models, as every server for this kind of requests has it.
            using var answer = await http.GetAsync(new Uri(address.TrimEnd('/') + "/models")).ConfigureAwait(false);
            return answer.IsSuccessStatusCode && (await answer.Content.ReadAsStringAsync().ConfigureAwait(false)).Contains("\"data\"", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
            return false;
        }
    }
}
