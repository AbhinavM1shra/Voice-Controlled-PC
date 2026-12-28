using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Assistant.Voice.Tests;

/// <summary>Part C, step 4: the report has what helps, and nothing that says who the user is or what they said.</summary>
public sealed class ReportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly PcCheck Pc = new(new PcFacts("Windows 11", 26100, "X64", "Intel Core Ultra 7", 32, 200, ["Intel Arc 140V GPU"], "Intel AI Boost", 1, 1));

    private static Dictionary<string, string> Read(string zip)
    {
        using var all = ZipFile.OpenRead(zip);
        return all.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var text = new StreamReader(e.Open());
            return text.ReadToEnd();
        });
    }

    private static Exception Thrown(string message)
    {
        try
        {
            try
            {
                throw new FormatException(message);
            }
            catch (FormatException e)
            {
                throw new InvalidOperationException(message, e);
            }
        }
        catch (InvalidOperationException e)
        {
            return e;
        }
    }

    [Fact]
    public async Task It_has_the_version_the_PC_the_settings_and_the_errors_and_no_names()
    {
        var settings = Path.Combine(_folder, "settings.json");
        File.WriteAllText(settings, $$"""{ "version": 1, "handsFree": true, "steadiness": 70, "talkKey": "F9", "camera": "Asha's camera", "microphone": { "id": "{1}", "name": "Asha's headset" }, "window": { "x": 5 }, "newOne": "Asha", "appearance": "Dark" }""");
        var errors = new ErrorList(_folder);
        errors.Add("in a window", Thrown($"my secret words in C:\\Users\\{Environment.UserName}\\private"));
        errors.Add($"started for {Environment.UserName} on {Environment.MachineName} in {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\\x");
        await errors.Saved; // before the folder goes
        var to = Path.Combine(_folder, "report.zip");
        Assert.Null(await ReportFile.SaveAsync(to, "Voice control 1.0.0", Pc, settings, errors));
        var report = Read(to);
        Assert.Equal(["errors.txt", "read-me.txt", "settings.json", "this-pc.txt"], report.Keys.Order());
        Assert.StartsWith("Voice control 1.0.0", report["this-pc.txt"]);
        Assert.Contains("Longer requests, Qwen3-4B int8: can run", report["this-pc.txt"]);
        var kept = JsonNode.Parse(report["settings.json"])!.AsObject();
        Assert.Equal(["appearance", "handsFree", "steadiness", "talkKey", "version"], kept.Select(k => k.Key).Order());
        Assert.Contains("InvalidOperationException (80131509) because of FormatException", report["errors.txt"]);
        Assert.Contains("ReportTests.Thrown", report["errors.txt"]);
        var all = string.Join('\n', report.Values);
        foreach (var private_ in (string[])["secret", "Asha", "private", Environment.MachineName, $"\\{Environment.UserName}", $"for {Environment.UserName}"]) Assert.DoesNotContain(private_, all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Without_settings_or_errors_it_is_still_a_report()
    {
        var to = Path.Combine(_folder, "report.zip");
        Assert.Null(await ReportFile.SaveAsync(to, "Voice control 1.0.0", Pc, null, new ErrorList(null)));
        Assert.Equal(("{}", "None."), (Read(to)["settings.json"].Trim(), Read(to)["errors.txt"].Trim()));
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{ broken");
        Assert.Equal("{}", ReportFile.Settings(Path.Combine(_folder, "settings.json")).Trim());
        // Where it can't be written nothing is left.
        Assert.NotNull(await ReportFile.SaveAsync(Path.Combine(_folder, "none", "report.zip"), "x", Pc, null, new ErrorList(null)));
        Assert.False(Directory.Exists(Path.Combine(_folder, "none")));
    }

    [Fact]
    public async Task The_last_errors_are_there_after_a_new_start_and_never_too_many()
    {
        var errors = new ErrorList(_folder);
        for (var i = 0; i < 100; i++) errors.Add($"number {i}");
        await errors.Saved;
        var next = new ErrorList(_folder);
        Assert.Equal(40, next.Lines.Count);
        Assert.EndsWith("number 99", next.Lines[^1]);
        next.Add("one more");
        Assert.Equal(40, next.Lines.Count);
        await next.Saved;
    }
}
