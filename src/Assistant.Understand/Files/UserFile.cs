using System.Text;

namespace Assistant.Understand.Files;

/// <summary>
/// One of the user's own small files (24 Dec 2026). Writing never makes the caller wait: it happens on another thread, whole
/// in a new file first, which then takes the place of the old one. When several changes come at once, only the last is written.
/// </summary>
public sealed class UserFile(string path)
{
    private readonly Lock _gate = new();
    private (string? Text, bool Waits) _next;
    private bool _setAside;
    private string? _problem;

    public string Path { get; } = path;

    /// <summary>In %LOCALAPPDATA%: the folder of the console, and of an app that is built from the repository.</summary>
    public const string RepositoryFolderName = "VoiceAccess";

    /// <summary>
    /// Where all of them are unless the program was told another folder: %LOCALAPPDATA%\VoiceAccess. An installed copy of the app sets its own
    /// folder at its start (AppFolders.Use), so that it never writes to that one.
    /// </summary>
    public static string DefaultFolder { get; set; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RepositoryFolderName);

    /// <summary>Done when everything asked of <see cref="Write"/> so far is on the disk, or could not be written.</summary>
    public Task Written { get; private set; } = Task.CompletedTask;

    /// <summary>Why the last change is not on the disk; null: it is.</summary>
    public string? Problem => Volatile.Read(ref _problem);

    /// <summary><see cref="Problem"/> is another one. Raised on any thread.</summary>
    public event Action? ProblemChanged;

    /// <summary>What is in it; null when there is none.</summary>
    /// <exception cref="IOException">It can't be read. The same goes for UnauthorizedAccessException.</exception>
    public string? Read() => File.Exists(Path) ? Patiently(() => File.ReadAllText(Path)) : null;

    /// <summary>What is in it makes no sense: the next change keeps it next to the new one, as .bad.</summary>
    public void SetAside()
    {
        lock (_gate) _setAside = true;
    }

    /// <param name="text">All of the file; null deletes it.</param>
    public void Write(string? text)
    {
        lock (_gate)
        {
            var waits = _next.Waits;
            _next = (text, true);
            if (!waits) Written = Written.ContinueWith(_ => WriteNow(), TaskScheduler.Default);
        }
    }

    private void WriteNow()
    {
        string? text;
        bool setAside;
        lock (_gate)
        {
            (text, setAside) = (_next.Text, _setAside);
            _next = default;
            _setAside = false;
        }
        string? problem = null;
        try
        {
            if (setAside && File.Exists(Path)) File.Move(Path, Path + ".bad", overwrite: true);
            if (text is null)
            {
                Patiently(() =>
                {
                    File.Delete(Path);
                    return true;
                });
            }
            else
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                Patiently(() =>
                {
                    File.WriteAllText(Path + ".tmp", text, new UTF8Encoding(false));
                    File.Move(Path + ".tmp", Path, overwrite: true);
                    return true;
                });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = Why(e); // it is still in memory
        }
        if (Interlocked.Exchange(ref _problem, problem) != problem) ProblemChanged?.Invoke();
    }

    /// <summary>
    /// Another program, such as one that looks for viruses or makes a backup, can have a file open for a moment. It tries for
    /// about two seconds, so never on a thread that somebody waits for.
    /// </summary>
    public static T Patiently<T>(Func<T> work)
    {
        const int Tries = 10;
        for (var tries = 1; ; tries++)
        {
            try
            {
                return work();
            }
            catch (Exception e) when (tries < Tries && (e is UnauthorizedAccessException or (IOException and not (FileNotFoundException or DirectoryNotFoundException))))
            {
                Thread.Sleep(40 * tries);
            }
        }
    }

    /// <summary>Why a file could not be read or written, for the user: Windows' own words have the whole path in them, and are long.</summary>
    public static string Why(Exception error) => error switch
    {
        UnauthorizedAccessException => "Windows doesn’t allow it there, or another program has it open.",
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => "That file or folder is no longer there.",
        PathTooLongException => "The name of the folder is too long.",
        InvalidDataException => error.Message, // our own words
        IOException { HResult: var code } when (code & 0xFFFF) is 0x20 or 0x21 => "It is open in another program.",
        IOException { HResult: var code } when (code & 0xFFFF) is 0x70 or 0x27 => "The disk is full.",
        _ => "Try another place.",
    };
}
