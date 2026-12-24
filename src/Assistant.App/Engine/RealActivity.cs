using System.Globalization;
using Assistant.Understand.Files;
using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>The engine's list of what was said and done.</summary>
internal sealed class RealActivity : IActivity
{
    /// <summary>A long dictation is cut in the row; Copy and the search have all of it.</summary>
    private const int Shown = 140;

    private readonly UserFiles _files;
    private readonly Lock _gate = new();
    private IReadOnlyList<ActivityLine>? _now;

    public RealActivity(UserFiles files)
    {
        _files = files;
        files.Activity.Changed += () =>
        {
            lock (_gate) _now = null;
            Changed?.Invoke();
        };
    }

    // Only made when somebody looks: with every sentence there is another one.
    public IReadOnlyList<ActivityLine> Now
    {
        get
        {
            lock (_gate) return _now ??= [.. _files.Activity.All.Select(Line)];
        }
    }

    public string? Problem => _files.Activity.Problem;

    public event Action? Changed;

    public void Keep(bool on, int days) => _files.Activity.Keep(on, days);

    public void DeleteAll() => Task.Run(_files.ForgetActivity);

    public long Bytes => _files.ActivityBytes;

    public Task<string?> SaveAsync(string path) => Task.Run(() =>
    {
        try
        {
            _files.Activity.SaveTo(path);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return UserFile.Why(e);
        }
    });

    public bool IsPretend => false;

    internal static ActivityLine Line(ActivityEntry e)
    {
        var time = e.At.LocalDateTime.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();
        var help = e switch
        {
            { Unsure: true } => $"It heard “{e.Heard}” and wasn’t sure, {time}",
            { Text: { } text } => $"You dictated “{Short(text)}”, {time}",
            { Did: ActivityWords.Nothing } => $"It heard “{e.Heard}”, {time}",
            { Answer: { } answer } => $"You said “{e.Heard}”, then “{answer}”, {time}",
            _ => $"You said “{e.Heard}”, {time}",
        };
        return new ActivityLine(e.Id, e.At.LocalDateTime, e.Did, help, e.Text is not null, e.Text ?? "");
    }

    private static string Short(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= Shown ? line : line[..Shown].TrimEnd() + "…";
    }
}
