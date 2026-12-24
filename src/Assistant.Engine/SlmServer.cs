using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;

namespace Assistant.Voice;

/// <summary>
/// Block 6b's model server, started by the voice console when slm.openvino_endpoint is on this
/// machine and nothing answers there: scripts/ovms-gpu.ps1 (OpenVINO Model Server, Qwen3-4B on
/// the GPU), copied next to the exe at build time. The console owns only what it started: it stops
/// it on exit, and a Windows job object stops it even when the console itself is killed (the
/// terminal closed, Ctrl+C). A server that was already answering is left alone. The server's own
/// output stays in memory (a few lines, to say why a start failed), never on disk.
/// </summary>
public sealed partial class SlmServer : IDisposable
{
    public const string ScriptName = "ovms-gpu.ps1";
    private const int TailLines = 5;

    private readonly Process _process;
    private readonly nint _job;
    private readonly object _gate = new();
    private readonly Queue<string> _tail = new();
    private readonly TaskCompletionSource<string> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _firstError;
    private volatile bool _stopping;

    private SlmServer(Process process, nint job)
    {
        _process = process;
        _job = job;
    }

    /// <summary>The script, next to the exe (Assistant.Voice.csproj copies it there).</summary>
    public static string DefaultScript => Path.Combine(AppContext.BaseDirectory, "scripts", ScriptName);

    /// <summary>Completes, with why, if the server ends by itself (never after <see cref="Dispose"/>).</summary>
    public Task<string> Ended => _ended.Task;

    /// <summary>The port to start a server on: the endpoint's, when it is this machine (127.0.0.1, localhost); else null.</summary>
    public static int? LocalPort(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Scheme is "http" or "https" ? uri.Port : null;

    /// <summary>
    /// Starts the server for <paramref name="config"/> unless 6b has no local OpenVINO server to start.
    /// Returns null with the reason when it does not start one.
    /// </summary>
    /// <param name="models">The folder with "OpenVINO/Qwen3-4B-int8-ov"; null: the script looks for it.</param>
    /// <param name="cache">Where the server keeps what it makes of them; null: next to them.</param>
    public static SlmServer? TryStart(ILanguageAssist assist, SlmConfig config, out string why, string? script = null, string? models = null, string? cache = null)
    {
        script ??= DefaultScript;
        if (assist is not OpenVinoAssist) { why = "6b is off (slm.enabled: false)"; return null; }
        if (LocalPort(config.OpenVinoEndpoint) is not { } port) { why = $"slm.openvino_endpoint {config.OpenVinoEndpoint} is not on this machine"; return null; }
        if (!File.Exists(script)) { why = $"no {script}"; return null; }
        try
        {
            why = "";
            string[] where = [.. models is null ? (string[])[] : ["-Repository", models], .. cache is null ? (string[])[] : ["-CacheDir", cache]];
            return Start(script, ["-Port", port.ToString(CultureInfo.InvariantCulture), .. where]);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            why = $"powershell did not start ({e.Message})";
            return null;
        }
    }

    /// <summary>Runs <paramref name="script"/> with Windows PowerShell, hidden, in a job that ends with this process.</summary>
    public static SlmServer Start(string script, params string[] args)
    {
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            // Its own input, closed at once: sharing the console's would compete with what is typed
            // there, and the console's pending read blocked ovms.exe's start (seen: no REST port after 90 s).
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in (string[])["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. args])
            info.ArgumentList.Add(arg);
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Start();
        process.StandardInput.Close();
        // Before the script has had time to start ovms.exe, which then joins the job too.
        var job = KillOnCloseJob(process);
        var server = new SlmServer(process, job);
        process.OutputDataReceived += (_, e) => server.Keep(e.Data, error: false);
        process.ErrorDataReceived += (_, e) => server.Keep(e.Data, error: true);
        process.Exited += (_, _) => server.OnExited();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (process.HasExited) server.OnExited();
        return server;
    }

    public bool HasExited => _process.HasExited;

    /// <summary>Why it ended: the script's first error line, else its last output line.</summary>
    public string Why()
    {
        lock (_gate)
        {
            return _firstError ?? _tail.LastOrDefault() ?? $"exit code {(_process.HasExited ? _process.ExitCode : 0)}";
        }
    }

    private void Keep(string? line, bool error)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_gate)
        {
            if (error) _firstError ??= line.Trim();
            _tail.Enqueue(line.Trim());
            while (_tail.Count > TailLines) _tail.Dequeue();
        }
    }

    private void OnExited()
    {
        if (_stopping || _ended.Task.IsCompleted) return;
        _process.WaitForExit(); // lets the last output lines arrive
        if (!_stopping) _ended.TrySetResult(Why());
    }

    /// <summary>Stops the server and everything it started.</summary>
    public void Dispose()
    {
        _stopping = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // already gone
        }
        _process.Dispose();
        if (_job != 0) CloseHandle(_job); // kills whatever is left in the job
    }

    // ---- The job: the server ends with the console, however the console ends ------------------

    private static nint KillOnCloseJob(Process process)
    {
        var job = CreateJobObject(0, null);
        if (job == 0) return 0;
        var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };
        if (SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>())
            && AssignProcessToJobObject(job, process.Handle))
            return job;
        CloseHandle(job); // no job: Dispose still stops the server on a normal exit
        return 0;
    }

    private const int ExtendedLimitInformation = 9; // JobObjectExtendedLimitInformation
    private const uint KillOnJobClose = 0x2000;     // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE

    [StructLayout(LayoutKind.Sequential)]
    internal struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObject(nint attributes, string? name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass, ref ExtendedLimits info, int length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
