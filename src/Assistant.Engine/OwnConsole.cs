using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Voice;

/// <summary>
/// The window this voice console runs in, which no command or dictation may act on (practice-run
/// gap 2, 10 Dec 2026). It used to be "whatever was in front when the session was built", read
/// after the models had loaded for a few seconds: by then the user had clicked into Claude, so
/// close_window was refused there while dictation went into the VS Code terminal running the app.
/// Now it is found from the process tree, captured as the first thing Program does:
/// <list type="bullet">
/// <item>a classic console (conhost): its own visible window (GetConsoleWindow);</item>
/// <item>a terminal that hosts a pseudo-console (VS Code, Windows Terminal, Claude): GetConsoleWindow
/// is hidden, so the nearest ancestor process that owns a visible top-level window is the host,
/// and every window of that process is ours (the whole VS Code window, editor included).</item>
/// </list>
/// The walk stops at that first window owner, so Explorer (which started the host) is never ours.
/// A program without a console has no such window and gives no snapshot: for one opened from the Start menu or a folder the
/// first window owner would be Explorer, and then no command would work in any folder window (23 Dec 2026).
/// <para>
/// 28 Dec 2026: except that PowerShell opened from the Start menu is a child of Explorer, and only shown by Windows
/// Terminal, which is no parent of it. The walk then ended at Explorer: every command in a folder window was refused as if
/// it were this console, and the terminal itself was not guarded. Windows Terminal owns the hidden console window, so it is
/// asked first, and Explorer is never taken for the host. And "nothing may act on it" was too much: see
/// <see cref="VoiceSession.WhyNotOnConsole"/>.
/// </para>
/// </summary>
public sealed class OwnConsole
{
    private OwnConsole(nint consoleWindow, int hostProcessId, string description, bool onlyAConsole)
    {
        ConsoleWindow = consoleWindow;
        HostProcessId = hostProcessId;
        Description = description;
        IsOnlyAConsole = onlyAConsole;
    }

    /// <summary>A visible classic console window, else 0.</summary>
    public nint ConsoleWindow { get; }

    /// <summary>The process whose windows host this console (VS Code, Windows Terminal), else 0.</summary>
    public int HostProcessId { get; }

    /// <summary>For the start-up line: "the console window" or "Code (process 1234)".</summary>
    public string Description { get; }

    /// <summary>
    /// 28 Dec 2026: nothing but a console, so what is said while it is in front is meant for the window behind it. False for
    /// VS Code, where it may be meant for the editor beside the terminal.
    /// </summary>
    public bool IsOnlyAConsole { get; }

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase) { "WindowsTerminal", "WindowsTerminalPreview", "conhost", "OpenConsole", "cmd", "powershell", "pwsh" };

    /// <summary>This process and its parents, nearest first, read at start-up.</summary>
    /// <param name="Terminal">The window that owns the hidden console window (Windows Terminal's), or 0.</param>
    public sealed record Snapshot(nint ConsoleWindow, bool ConsoleVisible, IReadOnlyList<int> Ancestors, nint Terminal = 0);

    /// <summary>Reads GetConsoleWindow and the parent chain. Call first thing in Program.</summary>
    public static Snapshot Capture()
    {
        var console = GetConsoleWindow();
        var visible = console != 0 && IsWindowVisible(console);
        var chain = new List<int>();
        var pid = Environment.ProcessId;
        for (var i = 0; i < 16 && pid > 0 && !chain.Contains(pid); i++)
        {
            chain.Add(pid);
            pid = ParentOf(pid);
        }
        var owner = console == 0 || visible ? 0 : GetAncestor(console, RootOwner);
        return new Snapshot(console, visible, chain, owner == console ? 0 : owner);
    }

    /// <summary>Decides which window is ours from <paramref name="start"/> and the top-level windows now. Null: there is no console, so none is.</summary>
    public static OwnConsole Resolve(Snapshot? start, IReadOnlyList<TopWindow> windows, Func<int, string>? processName = null)
    {
        if (start is null) return new OwnConsole(0, 0, "nothing: this program has no console", true);
        if (start.ConsoleVisible) return new OwnConsole(start.ConsoleWindow, 0, "the console window", true);
        if (start.Terminal != 0 && windows.FirstOrDefault(w => w.Handle == start.Terminal) is { } terminal) return Hosted(terminal.ProcessId);
        var owners = windows.Select(w => w.ProcessId).ToHashSet();
        foreach (var pid in start.Ancestors.Skip(1)) // this process has no window of its own
        {
            if (!owners.Contains(pid)) continue;
            if (string.Equals(NameOf(pid), "explorer", StringComparison.OrdinalIgnoreCase)) break;
            return Hosted(pid);
        }
        return new OwnConsole(0, 0, "not found: nothing is guarded", false);

        string NameOf(int pid) => windows.FirstOrDefault(w => w.ProcessId == pid)?.ProcessName ?? processName?.Invoke(pid) ?? "";

        OwnConsole Hosted(int pid)
        {
            var name = NameOf(pid);
            return new OwnConsole(0, pid, $"{(name.Length > 0 ? name : "process")} (process {pid})", Terminals.Contains(name));
        }
    }

    /// <summary>True when <paramref name="window"/> (owned by <paramref name="processId"/>) is this console's.</summary>
    public bool Owns(nint window, int processId) =>
        window != 0 && ((ConsoleWindow != 0 && window == ConsoleWindow) || (HostProcessId != 0 && processId == HostProcessId));

    /// <summary>
    /// The cursor is in a terminal, so typed words and keys would end up in this app ("Terminal 1, powershell" is what VS Code
    /// calls its own). Also true when there is no telling: no field, or one without a name.
    /// </summary>
    public static bool CursorInTerminal(FocusedField? field) =>
        field is not { Kind: not FieldKind.Terminal, Name.Length: > 0 } || field.Name.StartsWith("Terminal", StringComparison.OrdinalIgnoreCase);

    private static int ParentOf(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0) return 0;
        try
        {
            var info = new ProcessBasicInformation();
            return NtQueryInformationProcess(handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0
                ? (int)info.InheritedFromUniqueProcessId
                : 0;
        }
        catch (Exception e) when (e is Win32Exception or EntryPointNotFoundException or DllNotFoundException)
        {
            Debug.WriteLine(e.Message);
            return 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint ExitStatus;
        public nint PebBaseAddress;
        public nint AffinityMask;
        public nint BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    /// <summary>GetAncestor's GA_ROOTOWNER: up the chain of parents and owners.</summary>
    private const uint RootOwner = 3;

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int infoClass, ref ProcessBasicInformation info, int length, out int returned);
}
