using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Assistant.Understand.Files;

namespace Assistant.Voice;

/// <summary>
/// The last errors of the app, for a report. Only what kind of error and where in our code: a message can have words in it that the
/// user has said, or the name of a folder.
/// </summary>
public sealed class ErrorList
{
    public const string FileName = "errors.txt";

    private const int Kept = 40, Frames = 8;

    private readonly UserFile? _file;
    private readonly List<string> _lines = [];
    private readonly Lock _gate = new();

    /// <param name="folder">The user's folder; null: they are only in memory.</param>
    public ErrorList(string? folder)
    {
        if (folder is null) return;
        _file = new UserFile(Path.Combine(folder, FileName));
        try
        {
            _lines.AddRange((_file.Read() ?? "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(Kept));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then it begins with none.
        }
    }

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_gate) return [.. _lines];
        }
    }

    public void Add(string where, Exception error) => Add($"{where}: {Of(error)}");

    /// <param name="line">Words of our own, and nothing that was heard or read.</param>
    public void Add(string line)
    {
        lock (_gate)
        {
            _lines.Add(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}"));
            if (_lines.Count > Kept) _lines.RemoveRange(0, _lines.Count - Kept);
            _file?.Write(string.Join('\n', _lines) + "\n");
        }
    }

    public Task Saved => _file?.Written ?? Task.CompletedTask;

    /// <summary>"IOException (0x80070020) in Assistant.Voice.UserFiles.Read, called by …"</summary>
    internal static string Of(Exception error)
    {
        var frames = new StackTrace(error).GetFrames().Select(f => f.GetMethod()).OfType<System.Reflection.MethodBase>()
            .Select(m => $"{m.DeclaringType?.FullName}.{m.Name}").Take(Frames);
        var inner = error.InnerException is { } cause ? $" because of {cause.GetType().Name} ({cause.HResult.ToString("x8", CultureInfo.InvariantCulture)})" : "";
        return $"{error.GetType().Name} ({error.HResult.ToString("x8", CultureInfo.InvariantCulture)}){inner} in {string.Join(" < ", frames)}";
    }
}

/// <summary>
/// "Save a report": a zip that the user can look into before giving it to anybody. It has the version, what this PC can do, the
/// settings and the last errors: no spoken words, and no names of people, devices or folders.
/// </summary>
public static class ReportFile
{
    // These settings are words of our own. Every other text could be a name, so it stays out.
    private static readonly HashSet<string> TextsAllowed = ["appearance", "talkKey", "gestures"];

    /// <returns>Why it could not be saved; null: it is there.</returns>
    public static async Task<string?> SaveAsync(string to, string app, PcCheck pc, string? settingsFile, ErrorList errors)
    {
        (string Name, string Text)[] parts =
        [
            ("read-me.txt", "This is what is in this report. There are no spoken words in it, and no names of people, devices or folders.\n\nthis-pc.txt     what this PC has, and which features it can run\nsettings.json   what is turned on and off\nerrors.txt      the last errors: what kind, and where in the program\n"),
            ("this-pc.txt", $"{app}\n\n{pc.Report()}"),
            ("settings.json", Settings(settingsFile)),
            ("errors.txt", errors.Lines is { Count: > 0 } lines ? string.Join('\n', lines) + "\n" : "None.\n"),
        ];
        // Whole, or not at all: a file that is there already stays until then.
        var fresh = to + ".new";
        try
        {
            await using (var zip = await ZipFile.OpenAsync(fresh, ZipArchiveMode.Create).ConfigureAwait(false))
            {
                foreach (var (name, text) in parts)
                {
                    await using var into = new StreamWriter(await zip.CreateEntry(name).OpenAsync().ConfigureAwait(false));
                    await into.WriteAsync(WithoutNames(text).ReplaceLineEndings("\r\n")).ConfigureAwait(false);
                }
            }
            File.Move(fresh, to, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            try
            {
                File.Delete(fresh);
            }
            catch (Exception d) when (d is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // It was never made.
            }
            return UserFile.Why(e);
        }
    }

    internal static string Settings(string? file)
    {
        try
        {
            if (file is null || !File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject all) return "{}\n";
            var kept = new JsonObject();
            foreach (var (name, value) in all)
                if (value is JsonValue one && (one.TryGetValue<bool>(out _) || one.TryGetValue<double>(out _) || TextsAllowed.Contains(name))) kept[name] = one.DeepClone();
            return kept.ToJsonString(new() { WriteIndented = true }) + "\n";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return "{}\n";
        }
    }

    /// <summary>The last look: the user's and the PC's name are in none of it, and no folder of the user's either.</summary>
    internal static string WithoutNames(string text)
    {
        foreach (var name in (string[])[Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName])
            if (name.Length > 1) text = Regex.Replace(text, $@"(?<![\w]){Regex.Escape(name)}(?![\w])", "…", RegexOptions.IgnoreCase);
        return text;
    }
}
