using System.Text.Json;
using Assistant.Understand.Files;
using Velopack;

namespace Assistant.App.Engine;

/// <summary>What has to be known at the next start, in updates.json in the user's folder. Versions and times, nothing else.</summary>
internal sealed record UpdateNotes
{
    /// <summary>The version that ran last.</summary>
    public string? Last { get; init; }

    /// <summary>The one before it, whose package is kept.</summary>
    public string? Before { get; init; }

    /// <summary>The kept package.</summary>
    public string? BeforePackage { get; init; }

    /// <summary>How often <see cref="Last"/> was begun without being up in the end.</summary>
    public int Starts { get; init; }

    /// <summary>Versions that didn't start. They are never installed again by themselves.</summary>
    public IReadOnlyList<string> Bad { get; init; } = [];

    /// <summary>The user still has to be told.</summary>
    public string? WentBackFrom { get; init; }

    public bool HasNews { get; init; }

    /// <summary>It is here and waits for a start.</summary>
    public string? Ready { get; init; }

    public bool ReadyIsEarly { get; init; }

    public DateTimeOffset? ReadySince { get; init; }

    public bool HasAsked { get; init; }

    /// <summary>How often installing <see cref="Ready"/> was begun.</summary>
    public int Installs { get; init; }

    public DateTimeOffset? Looked { get; init; }

    /// <summary>The last message of the developers that was read.</summary>
    public string? ReadMessage { get; init; }
}

/// <summary>
/// Keeps <see cref="UpdateNotes"/>, and counts the starts: a version that was begun twice and never was up is not begun a third time when the one
/// before can be put back.
/// </summary>
internal sealed class UpdateMemory
{
    public const string FileName = "updates.json";

    /// <summary>After so many starts that went wrong the version before comes back.</summary>
    public const int MostStarts = 2;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly UserFile? _file;
    private readonly Lock _gate = new();
    private UpdateNotes _notes = new();

    /// <param name="folder">Null: only in memory.</param>
    public UpdateMemory(string? folder)
    {
        if (folder is null) return;
        _file = new UserFile(Path.Combine(folder, FileName));
        try
        {
            if (_file.Read() is { } text) _notes = JsonSerializer.Deserialize<UpdateNotes>(text, Json) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _file.SetAside();
        }
    }

    public UpdateNotes Notes
    {
        get
        {
            lock (_gate) return _notes;
        }
    }

    /// <param name="atOnce">It has to be on the disk when this returns: the program can end in the next moment.</param>
    public void Change(Func<UpdateNotes, UpdateNotes> change, bool atOnce = false)
    {
        lock (_gate)
        {
            var next = change(_notes);
            if (next == _notes) return;
            _notes = next;
            _file?.Write(JsonSerializer.Serialize(next, Json));
        }
        if (atOnce) _file?.Written.Wait(TimeSpan.FromSeconds(3));
    }

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Written => _file?.Written ?? Task.CompletedTask;

    /// <summary>
    /// The program has begun. The kept package to go back to; null: go on. Going back is tried once for each version, so that a PC where
    /// that doesn't work either isn't kept busy for ever.
    /// </summary>
    public string? Begin(string version, Func<string, bool> isThere)
    {
        string? back = null;
        Change(notes =>
        {
            if (notes.Last != version)
            {
                var wentBack = notes.WentBackFrom is not null && notes.WentBackFrom == notes.Last;
                notes = notes with
                {
                    Last = version, Starts = 0, HasNews = notes.Last is not null && !wentBack && IsNewer(version, notes.Last), Before = wentBack ? null : notes.Before, BeforePackage = wentBack ? null : notes.BeforePackage,
                    Ready = null, ReadySince = null, HasAsked = false, Installs = 0,
                };
            }
            else if (notes.Starts >= MostStarts && !notes.Bad.Contains(version) && notes is { Before: { } before, BeforePackage: { } package } && before != version && isThere(package))
            {
                back = package;
                return notes with { Bad = [.. notes.Bad, version], WentBackFrom = version };
            }
            return notes with { Starts = notes.Starts + 1 };
        }, atOnce: true);
        return back;
    }

    /// <summary>It is up.</summary>
    public void Started() => Change(notes => notes with { Starts = 0 });

    /// <summary>"0.1.10" is newer than "0.1.9", and "0.2.0" than "0.2.0-beta.1".</summary>
    internal static bool IsNewer(string one, string other) => SemanticVersion.TryParse(one, out var a) && SemanticVersion.TryParse(other, out var b) && a > b;
}
