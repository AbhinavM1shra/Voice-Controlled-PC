using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Understand.Files;

namespace Assistant.App.Engine;

/// <summary>
/// How far the user got with set-up, in setup.json in the user's folder. What was chosen there is in the settings and lists right
/// away; here is only the page, and what was wanted but is not on this PC yet.
/// </summary>
internal sealed class SetUpProgress
{
    public const string FileName = "setup.json";

    private const int Version = 1;

    private readonly UserFile? _file;

    /// <param name="folder">Null: only in memory.</param>
    public SetUpProgress(string? folder)
    {
        if (folder is null) return;
        _file = new UserFile(Path.Combine(folder, FileName));
        try
        {
            if (_file.Read() is not { } text) return;
            if (JsonNode.Parse(text) is not JsonObject all) throw new JsonException();
            Page = Text(all, "page");
            IsFinished = Text(all, "finished") is not null;
            Wants = [.. (all["wants"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var name) ? name : null).OfType<string>()];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _file.SetAside(); // set-up begins again; what was chosen before is still chosen
        }
    }

    /// <summary>The page that was open last, by its file name in design/ui-v8; null: set-up has not begun.</summary>
    public string? Page { get; private set; }

    public bool IsFinished { get; private set; }

    /// <summary>The features that were chosen: "longerRequests", "faceAndHands".</summary>
    public IReadOnlyList<string> Wants { get; private set; } = [];

    /// <summary>Raised on the window's thread.</summary>
    public event Action? Changed;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Written => _file?.Written ?? Task.CompletedTask;

    /// <summary>The user is at this page now. A set-up that was finished once stays finished.</summary>
    public void At(string page)
    {
        if (page == Page) return;
        Page = page;
        Save();
    }

    public void Want(IReadOnlyList<string> features)
    {
        Wants = features;
        Save();
    }

    public void Finish()
    {
        if (IsFinished) return;
        IsFinished = true;
        Save();
    }

    private void Save()
    {
        _file?.Write(new JsonObject
        {
            ["version"] = Version, ["page"] = Page, ["finished"] = IsFinished ? DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : null,
            ["wants"] = new JsonArray([.. Wants.Select(w => (JsonNode)w)]),
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Changed?.Invoke();
    }

    private static string? Text(JsonObject all, string name) => all[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
