using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Assistant.App.Tray;

/// <summary>One line of the icon's menu.</summary>
internal sealed record TrayItem(string Words, Action Do, bool IsOn = true);

/// <summary>
/// The icon near the clock, with Windows' own functions. Windows draws its tip, message and menu, so they work by keyboard
/// and with a screen reader like every other program's. Use it on the window's thread.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly HwndSource _window;
    private readonly DispatcherTimer _again;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Func<IReadOnlyList<TrayItem>> _menu;
    private readonly Action _open;
    private TrayState _state = TrayState.Paused;
    private string _tip = AppInfo.Name;
    private nint _icon;

    /// <param name="open">It was clicked, or Enter was pressed on it, or its message was clicked.</param>
    /// <param name="menu">What is in its menu now.</param>
    public TrayIcon(Action open, Func<IReadOnlyList<TrayItem>> menu)
    {
        (_open, _menu) = (open, menu);
        // Never shown. It can't be a "message-only" window: those don't hear that Explorer has started again.
        _window = new HwndSource(new HwndSourceParameters(AppInfo.Name, 0, 0) { WindowStyle = Popup, ExtendedWindowStyle = ToolWindow });
        _window.AddHook(Listen);
        _again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _again.Tick += (_, _) => Add();
        Add();
    }

    /// <summary>How Windows is asked. The tests put something else here, so that no icon appears.</summary>
    internal static Func<int, IconData, bool> Ask { get; set; } = (what, data) => Shell_NotifyIcon(what, ref data);

    /// <summary>How the menu is shown: it returns the number of the line that was chosen, from 1, or 0. The tests put something else here.</summary>
    internal static Func<nint, int, int, IReadOnlyList<TrayItem>, int> ShowMenu { get; set; } = OpenMenu;

    /// <summary>Windows has the icon. When it doesn't, it is offered again every few seconds.</summary>
    public bool IsThere { get; private set; }

    internal nint Handle => _window.Handle;

    /// <param name="tip">The state in words: the tip, and what a screen reader says.</param>
    public void Show(TrayState state, string tip)
    {
        if (state == _state && tip == _tip) return;
        (_state, _tip) = (state, tip);
        Draw();
    }

    /// <summary>The colours or the size may be others now.</summary>
    public void Draw()
    {
        if (IsThere && !Send(Modify, Icon | Tip | ShowTip)) Add();
    }

    /// <summary>A Windows message with the app's name above it.</summary>
    public void Say(string words)
    {
        if (!IsThere) return;
        var data = Data(Info);
        (data.InfoTitle, data.Info, data.InfoFlags) = (AppInfo.Name, words, RespectQuietTime);
        Ask(Modify, data);
    }

    public void Dispose()
    {
        _again.Stop();
        if (IsThere) Ask(Delete, Data(0));
        IsThere = false;
        _window.Dispose();
        DestroyIcon(_icon);
        _icon = 0;
    }

    private void Add()
    {
        // Windows may still have it, for example when only the screen's scale changed: then a second one is refused.
        Ask(Delete, Data(0));
        IsThere = Send(Insert, Message | Icon | Tip | ShowTip);
        if (IsThere) Ask(SetVersion, Data(0));
        _again.IsEnabled = !IsThere;
    }

    private bool Send(int what, int parts)
    {
        var before = _icon;
        _icon = TrayPicture.Icon(_state, SmallIconSize());
        var data = Data(parts);
        (data.Icon, data.Tip) = (_icon, _tip);
        var done = Ask(what, data);
        DestroyIcon(before);
        return done;
    }

    private IconData Data(int parts) => new()
    {
        Size = Marshal.SizeOf<IconData>(),
        Window = _window.Handle,
        Id = 1,
        Parts = parts,
        Callback = FromIcon,
        Tip = "",
        Info = "",
        InfoTitle = "",
        Version = 4,
    };

    private nint Listen(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == _taskbarCreated)
        {
            // Explorer has started again, and has forgotten every icon.
            Add();
        }
        else if (message is DisplayChange or SettingChange)
        {
            Draw();
        }
        else if (message == FromIcon)
        {
            handled = true;
            switch ((int)(lParam & 0xFFFF))
            {
                case Select or KeySelect or InfoClick:
                    _open();
                    break;
                case ContextMenu:
                    Choose((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                    break;
            }
        }
        return 0;
    }

    private void Choose(int x, int y)
    {
        var items = _menu();
        var chosen = ShowMenu(_window.Handle, x, y, items);
        if (chosen > 0) items[chosen - 1].Do();
    }

    /// <summary>The window's thread stays here while the menu is open, but goes on answering: Windows hands out its messages meanwhile.</summary>
    private static int OpenMenu(nint window, int x, int y, IReadOnlyList<TrayItem> items)
    {
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < items.Count; i++) AppendMenu(menu, items[i].IsOn ? 0 : Greyed, i + 1, items[i].Words);
            // Without this it would stay open when the user clicks somewhere else.
            SetForegroundWindow(window);
            var chosen = TrackPopupMenuEx(menu, ReturnCommand | RightButton, x, y, window, 0);
            PostMessage(window, 0, 0, 0);
            return chosen;
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    // As large as the taskbar's screen needs it: 16 at 100%, 32 at 200%.
    private static int SmallIconSize()
    {
        var taskbar = FindWindow("Shell_TrayWnd", null);
        var dpi = taskbar == 0 ? GetDpiForSystem() : GetDpiForWindow(taskbar);
        return Math.Max(16, GetSystemMetricsForDpi(SmallIcon, dpi));
    }

    internal const int Insert = 0, Modify = 1, Delete = 2, SetVersion = 4;
    internal const int FromIcon = 0x8001, Select = 0x400, KeySelect = 0x401, InfoClick = 0x405, ContextMenu = 0x7B;
    private const int Message = 1, Icon = 2, Tip = 4, Info = 0x10, ShowTip = 0x80;
    private const int RespectQuietTime = 0x80;
    private const int DisplayChange = 0x7E, SettingChange = 0x1A;
    private const int Popup = unchecked((int)0x80000000), ToolWindow = 0x80;
    private const int Greyed = 1, ReturnCommand = 0x100, RightButton = 2, SmallIcon = 49;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct IconData
    {
        public int Size;
        public nint Window;
        public int Id;
        public int Parts;
        public int Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State;
        public int StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public int InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int what, ref IconData data);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string name, string? title);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, int flags, nint id, string words);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(nint menu, int flags, int x, int y, nint window, nint rest);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);
}
