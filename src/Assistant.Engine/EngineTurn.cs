namespace Assistant.Voice;

/// <summary>The programs that run a <see cref="VoiceEngine"/> with the microphone.</summary>
public enum EngineProgram
{
    App,
    Console,
}

/// <summary>
/// Keeps the app and the voice console from running together: both want the talk key and the model server's port. Each
/// leaves a name with Windows while it runs, and looks for the other's. Windows takes the name away when the program is
/// gone, however it ended. Two consoles can still run together, as before.
/// </summary>
public sealed class EngineTurn : IDisposable
{
    private readonly EngineProgram _me;
    private readonly string _name;
    private EventWaitHandle? _mark;

    public EngineTurn(EngineProgram me) : this(me, "Assistant.Voice") { }

    /// <param name="name">Tests: another name, so that they don't meet a program that runs.</param>
    internal EngineTurn(EngineProgram me, string name) => (_me, _name) = (me, name);

    /// <summary>The other kind of program ran at the last <see cref="Take"/>.</summary>
    public bool OtherRuns { get; private set; }

    /// <summary>
    /// True: it is this program's turn, until <see cref="Dispose"/>. False: the other one runs, or for the app an earlier copy
    /// that is still stopping. Asking again is fine.
    /// </summary>
    public bool Take()
    {
        if (_mark is not null) return true;
        // Two programs that start in the same moment must not both look before either has left its name.
        using var oneAtATime = new Mutex(false, Named("gate"));
        try
        {
            oneAtATime.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // Another program ended while it had it: it is ours now.
        }
        try
        {
            OtherRuns = Runs(_me == EngineProgram.App ? EngineProgram.Console : EngineProgram.App);
            if (OtherRuns) return false;
            var mark = new EventWaitHandle(false, EventResetMode.ManualReset, Named(_me.ToString()), out var first);
            if (!first && _me == EngineProgram.App)
            {
                mark.Dispose();
                return false;
            }
            _mark = mark;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // The name is there, left by a copy that runs as administrator.
            return false;
        }
        finally
        {
            oneAtATime.ReleaseMutex();
        }
    }

    public void Dispose()
    {
        _mark?.Dispose();
        _mark = null;
    }

    private bool Runs(EngineProgram program)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Named(program.ToString()), out var mark)) return false;
            mark.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // it runs as administrator
        }
    }

    // For this Windows sign-in: another person's programs have a talk key of their own.
    private string Named(string what) => $@"Local\{_name}.{what}";
}
