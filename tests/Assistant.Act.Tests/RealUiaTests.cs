using System.Runtime.InteropServices;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;

namespace Assistant.Act.Tests;

/// <summary>
/// 28 Dec 2026: from 23 Dec every click on a named control failed (0x80004005), because the elements FindAll returned
/// could not be asked or clicked. The fakes hid it, so this uses the real UI Automation, on a small window of its own
/// that is off the screen, is not in the taskbar and never takes the focus.
/// </summary>
public sealed class RealUiaTests
{
    [DesktopFact]
    public void An_element_from_FindAll_can_be_asked_and_clicked()
    {
        using var window = new OffScreenWindow();
        using var windows = new WindowsPlatform();
        var tree = windows.Platform.Tree;
        var root = tree.FromHandle(window.Handle)!;
        var query = new ElementQuery(null, OffScreenWindow.ButtonName, "Button");

        var found = Assert.Single(tree.FindAll(root, query));
        Assert.Equal(OffScreenWindow.ButtonName, found.Name);
        Assert.Equal([120, 40], found.Rect!.Skip(2));
        var element = found.Element;
        Assert.True(element.IsEnabled); // the first thing asked before a click, and where it failed
        Assert.Equal("Button", element.ControlType);
        Assert.Equal(OffScreenWindow.ButtonName, element.Name);
        Assert.False(element.IsPassword);
        Assert.NotNull(element.Parent);
        Assert.True(element.SameAs(tree.FindFirst(root, query)!));
        Assert.True(element.CanInvoke);
        element.TryScrollIntoView();
        Assert.Equal(InvokeOutcome.Completed, element.Invoke(TimeSpan.FromSeconds(5)));
        Assert.True(window.Clicked.Wait(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Skipped where no desktop is there for a window.</summary>
    private sealed class DesktopFactAttribute : FactAttribute
    {
        public DesktopFactAttribute()
        {
            if (!Environment.UserInteractive) Skip = "needs a desktop";
        }
    }

    /// <summary>A plain Windows window with one button, on a thread of its own.</summary>
    private sealed class OffScreenWindow : IDisposable
    {
        public const string ButtonName = "Assistant test button";
        private const int ToolWindow = 0x80, NoActivate = 0x08000000, Visible = 0x10000000, Child = 0x40000000, Popup = unchecked((int)0x80000000);
        private const uint Command = 0x0111, Quit = 0x0012;
        private readonly Thread _thread;
        private readonly WindowProc _proc; // kept, or it is collected while Windows still calls it
        private uint _threadId;

        public nint Handle { get; private set; }
        public ManualResetEventSlim Clicked { get; } = new();

        public OffScreenWindow()
        {
            using var ready = new ManualResetEventSlim();
            _proc = (window, message, w, l) =>
            {
                if (message == Command) Clicked.Set();
                return DefWindowProc(window, message, w, l);
            };
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                Handle = CreateWindowEx(ToolWindow | NoActivate, "STATIC", "Assistant test window", Popup | Visible, -3000, -3000, 300, 200, 0, 0, 0, 0);
                SetWindowLongPtr(Handle, -4, Marshal.GetFunctionPointerForDelegate(_proc));
                CreateWindowEx(0, "BUTTON", ButtonName, Child | Visible, 20, 20, 120, 40, Handle, 1, 0, 0);
                ready.Set();
                while (GetMessage(out var m, 0, 0, 0) > 0) DispatchMessage(ref m);
                DestroyWindow(Handle);
            }) { IsBackground = true };
            _thread.Start();
            ready.Wait();
        }

        public void Dispose()
        {
            PostThreadMessage(_threadId, Quit, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(5));
            GC.KeepAlive(_proc);
        }

        private delegate nint WindowProc(nint window, uint message, nint w, nint l);

        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            public nint Window;
            public uint Id;
            public nint W, L;
            public uint Time;
            public int X, Y;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
        private static extern nint CreateWindowEx(int exStyle, string type, string name, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern nint SetWindowLongPtr(nint window, int index, nint value);
        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
        private static extern nint DefWindowProc(nint window, uint message, nint w, nint l);
        [DllImport("user32.dll", EntryPoint = "GetMessageW")]
        private static extern int GetMessage(out Message message, nint window, uint first, uint last);
        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
        private static extern nint DispatchMessage(ref Message message);
        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(nint window);
        [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
        private static extern bool PostThreadMessage(uint thread, uint message, nint w, nint l);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
    }
}
