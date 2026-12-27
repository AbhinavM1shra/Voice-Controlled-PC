using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Assistant.TestWindow;

/// <summary>
/// A window with a few controls that writes down what happens to it: what was clicked, and what stands in its boxes. One line for each, with tabs between:
/// the time in milliseconds, what, the name, and more. They go to the standard output, and to the file that is its first argument.
/// It does what comes in at the standard input (<see cref="Do"/>), and ends when that ends: it never outlives the test that has started it.
/// </summary>
internal sealed class TestWindow : Window
{
    private readonly StreamWriter? _file;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FrameworkElement> _named = [];
    private readonly TextBox _message, _subject;
    private readonly DispatcherTimer _settled;

    [STAThread]
    private static int Main(string[] args) => new Application().Run(new TestWindow(args.FirstOrDefault()));

    private TestWindow(string? file)
    {
        // With the screen off, Windows shows nothing of what the graphics card draws, and there would be nothing on a picture.
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        if (file is not null) _file = new StreamWriter(file, append: true) { AutoFlush = true };
        (Title, Width, Height, Left, Top, FontSize, Background) = ("Test window", 1000, 640, 160, 170, 16, Brushes.White);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var name in (string[])["Bold", "Italic", "Send", "Delete", "Share"]) tools.Children.Add(Button(name, name));
        var tick = new CheckBox { Content = "Remember me", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        // Not Click: that one is not raised when a program ticks it.
        tick.Checked += (_, _) => Write("click", "Remember me", "on");
        tick.Unchecked += (_, _) => Write("click", "Remember me", "off");
        _named["Remember me"] = tick;
        tools.Children.Add(tick);
        _subject = Box("Subject", lines: false);
        _message = Box("Message", lines: true);
        var list = new ListBox { Width = 180, Height = 130, ItemsSource = (string[])["Apples", "Pears", "Plums", "Cherries"], VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(list, "Fruit");
        list.SelectionChanged += (_, _) => Write("click", $"{list.SelectedItem}", "chosen");
        // Under it is an empty place, where a click does nothing.
        var side = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Children = { Button("Share", "Share 2"), list } };
        _named["Empty"] = new Border { Height = 120, Background = Brushes.Transparent };
        side.Children.Add(_named["Empty"]);
        var all = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(tools, Dock.Top);
        DockPanel.SetDock(_subject, Dock.Top);
        DockPanel.SetDock(side, Dock.Right);
        foreach (var part in (UIElement[])[tools, _subject, side, _message]) all.Children.Add(part);
        Content = all;
        ComponentDispatcher.ThreadFilterMessage += Slowly;
        _settled = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) => Places(), Dispatcher);
        LocationChanged += (_, _) => Soon();
        SizeChanged += (_, _) => Soon();
        Activated += (_, _) => Write("front", "window", "yes");
        Deactivated += (_, _) => Write("front", "window", "no");
        ContentRendered += (_, _) =>
        {
            _message.Focus();
            Places();
            Write("ready", $"{new WindowInteropHelper(this).Handle}", $"{Environment.ProcessId}");
            new Thread(Listen) { IsBackground = true, Name = "Orders" }.Start();
        };
    }

    private Button Button(string name, string log)
    {
        var button = new Button { Content = name, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) };
        button.Click += (_, _) => Write("click", log, "");
        _named[log] = button;
        return button;
    }

    private TextBox Box(string name, bool lines)
    {
        var box = new TextBox { Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, lines ? 0 : 12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (lines) (box.AcceptsReturn, box.TextWrapping, box.FontSize) = (true, TextWrapping.Wrap, 20);
        AutomationProperties.SetName(box, name);
        box.TextChanged += (_, _) =>
        {
            Tell(box, name);
            Soon();
        };
        box.SelectionChanged += (_, _) => Write("caret", name, string.Create(CultureInfo.InvariantCulture, $"{box.SelectionStart}\t{box.SelectionLength}"));
        box.GotKeyboardFocus += (_, _) => Write("keyboard", name, "");
        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Soon()));
        _named[name] = box;
        return box;
    }

    private void Tell(TextBox box, string name) => Write("text", name, box.Text.Replace("\\", "\\\\").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\t", "\\t"));

    private void Soon()
    {
        _settled.Stop();
        _settled.Start();
    }

    /// <summary>Where everything is on the screen, in pixels: the controls, and each word of the message that can be seen.</summary>
    private void Places()
    {
        _settled.Stop();
        foreach (var (name, control) in _named)
        {
            if (PresentationSource.FromVisual(control) is null) continue;
            var (a, b) = (control.PointToScreen(new Point(0, 0)), control.PointToScreen(new Point(control.ActualWidth, control.ActualHeight)));
            Write("place", name, Rect(a, b));
        }
        var (text, start, words) = (_message.Text, 0, new List<string>());
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !char.IsWhiteSpace(text[i])) continue;
            if (i > start)
            {
                var (first, last) = (_message.GetRectFromCharacterIndex(start), _message.GetRectFromCharacterIndex(i - 1, trailingEdge: true));
                if (first.Top >= 0 && last.Bottom <= _message.ActualHeight) words.Add($"{start}:{text[start..i]}:{Rect(_message.PointToScreen(first.TopLeft), _message.PointToScreen(last.BottomRight))}");
            }
            start = i + 1;
        }
        Write("words", "Message", string.Join("\t", words));
        Write("settled", "window", "");
    }

    private static string Rect(Point a, Point b) => string.Create(CultureInfo.InvariantCulture, $"{a.X:0},{a.Y:0},{b.X - a.X:0},{b.Y - a.Y:0}");

    private void Listen()
    {
        while (Console.In.ReadLine() is { } line) Dispatcher.Invoke(() => Do(line.Split(' ', 2)));
        Dispatcher.Invoke(Application.Current.Shutdown);
    }

    /// <summary>"clear", "focus Message", "text two words", "caret 3", "scroll 0", "scrollby -40", "move 200 180", "front", "slow 150", "late 150" (<see cref="Slowly"/>), "say 7" (it answers "said 7": all before it is done).</summary>
    private void Do(string[] order)
    {
        var rest = order.Length > 1 ? order[1] : "";
        switch (order[0])
        {
            case "clear":
                (_message.Text, _subject.Text) = ("", "");
                _message.UndoLimit = 0; // a new life: nothing of the last test can be undone
                _message.UndoLimit = -1;
                _message.Focus();
                break;
            case "focus":
                _named[rest].Focus();
                break;
            case "text":
                _message.Text = rest.Replace("\\n", "\r\n");
                _message.CaretIndex = _message.Text.Length;
                break;
            case "caret":
                _message.CaretIndex = int.Parse(rest, CultureInfo.InvariantCulture);
                break;
            case "scroll":
                _message.ScrollToVerticalOffset(double.Parse(rest, CultureInfo.InvariantCulture));
                break;
            case "scrollby":
                _message.ScrollToVerticalOffset(_message.VerticalOffset + double.Parse(rest, CultureInfo.InvariantCulture));
                break;
            case "move":
                var to = rest.Split(' ');
                (Left, Top) = (double.Parse(to[0], CultureInfo.InvariantCulture), double.Parse(to[1], CultureInfo.InvariantCulture));
                break;
            case "front":
                Activate();
                break;
            case "slow" or "late":
                (_slow, _late) = order[0] == "slow" ? (int.Parse(rest, CultureInfo.InvariantCulture), 0) : (0, int.Parse(rest, CultureInfo.InvariantCulture));
                break;
            case "say":
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Write("said", rest, ""));
                break;
        }
    }

    private int _slow, _late;
    private readonly List<char> _waiting = [];

    /// <summary>
    /// Handles typed letters as Notepad does when the PC is busy (27 Dec 2026), when it is told to. "slow": the window hangs for so long with each key, then fetches
    /// all the keys that wait, and asks Windows for the letter of each only after that: Windows knows just the last one. "late": it takes every key at once, and
    /// puts the letters into the box so much later, all of them the last one, as a program with a thread of its own for the keyboard.
    /// </summary>
    private void Slowly(ref MSG message, ref bool handled)
    {
        const int Down = 0x100, Up = 0x101, Char = 0x102, Packet = 0xE7;
        if (_slow > 0 && message.message == Down && (int)message.wParam == Packet)
        {
            Thread.Sleep(_slow);
            var all = new List<MSG> { message };
            while (PeekMessage(out var next, 0, Down, Up, 1)) if (next.message == Down) all.Add(next);
            foreach (var each in all)
            {
                var one = each;
                TranslateMessage(ref one);
            }
            handled = true;
        }
        else if (_late > 0 && message.message == Char && FocusManager.GetFocusedElement(this) is TextBox box)
        {
            _waiting.Add((char)message.wParam);
            handled = true;
            if (_waiting.Count > 1) return;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_late) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                box.SelectedText = new string(_waiting[^1], _waiting.Count);
                box.Select(box.SelectionStart + box.SelectionLength, 0);
                _waiting.Clear();
            };
            timer.Start();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG message, nint window, uint from, uint to, uint remove);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG message);

    private void Write(string what, string name, string more)
    {
        var line = $"{Environment.TickCount64}\t{what}\t{name}\t{more}";
        lock (_gate)
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
            _file?.WriteLine(line);
        }
    }
}
