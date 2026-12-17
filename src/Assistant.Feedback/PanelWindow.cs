using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Assistant.Contracts;

namespace Assistant.Feedback;

/// <summary>The feedback panel's window (code only). Runs on the panel's UI thread.</summary>
internal sealed partial class PanelWindow : Window
{
    private static readonly Brush RedBack = Frozen(Color.FromRgb(0xFD, 0xE2, 0xE1));
    private static readonly Brush RedLine = Frozen(Color.FromRgb(0xD3, 0x2F, 0x2F));
    private static readonly Brush YellowBack = Frozen(Color.FromRgb(0xFF, 0xF4, 0xC2));
    private static readonly Brush YellowLine = Frozen(Color.FromRgb(0xB7, 0x95, 0x0B));
    private static readonly Brush Grey = Frozen(Color.FromRgb(0x9E, 0x9E, 0x9E));
    private static readonly Brush Ink = Frozen(Color.FromRgb(0x21, 0x21, 0x21));
    private static readonly Brush Picked = Frozen(Color.FromRgb(0x1E, 0x6F, 0xD9));
    private static readonly Brush Green = Frozen(Color.FromRgb(0x2E, 0x7D, 0x32));
    private static readonly TextDecorationCollection RedUnderline = Underline(RedLine, dotted: false);
    private static readonly TextDecorationCollection YellowUnderline = Underline(YellowLine, dotted: true);

    private readonly PanelOptions _options;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _status = new() { Foreground = Grey, Margin = new Thickness(8, 4, 8, 6), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = new() { Text = FeedbackPanel.SelectedHint, Foreground = Picked, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _delete;
    private readonly Button _wrong;
    private readonly Button _right;
    private WordRef? _picked;
    private WordView? _pickedView;

    public PanelWindow(PanelOptions options)
    {
        _options = options;
        Title = "Feedback";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 460;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        BorderBrush = Grey;
        BorderThickness = new Thickness(1);
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;

        var header = new DockPanel { Background = Frozen(Color.FromRgb(0xF3, 0xF3, 0xF3)) };
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 8, 4) };
        legend.Children.Add(Chip("unsure", Doubt.Red, small: true));
        legend.Children.Add(Chip("maybe", Doubt.Yellow, small: true));
        DockPanel.SetDock(legend, Dock.Right);
        header.Children.Add(legend);
        header.Children.Add(new TextBlock { Text = "Feedback · dictation", Margin = new Thickness(8, 5, 8, 5), FontWeight = FontWeights.SemiBold, Foreground = Ink });
        header.MouseLeftButtonDown += (_, _) => DragMove();

        _delete = Tool("\U0001F5D1 Delete", "Select the word in the app and delete it");
        _wrong = Tool("✗ Wrong", "Mark the word wrong");
        _right = Tool("✓ Right", "Mark the word right");
        _delete.Click += async (_, _) => await Act(w => _options.Delete(w), "deleted");
        _wrong.Click += async (_, _) => await Act(w => _options.Tracker.MarkAsync(w, wrong: true), "marked wrong:");
        _right.Click += async (_, _) => await Act(w => _options.Tracker.MarkAsync(w, wrong: false), "marked right:");
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 2, 6, 0) };
        tools.Children.Add(_delete);
        tools.Children.Add(_wrong);
        tools.Children.Add(_right);

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        var bottom = new StackPanel { Background = Frozen(Color.FromRgb(0xFA, 0xFA, 0xFA)) };
        bottom.Children.Add(_hint);
        bottom.Children.Add(tools);
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);
        body.Children.Add(new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 4, 6, 4) });
        Content = body;

        SourceInitialized += (_, _) => NeverActivate();
        SizeChanged += (_, _) => PlaceBottomRight();
        Say("Click a word to select it in the app.");
        Enable();
    }

    public void Say(string line) => _status.Text = line;

    /// <summary>Shows the tracker's dictations again (oldest first).</summary>
    public void Refresh()
    {
        _rows.Children.Clear();
        var utterances = _options.Tracker.Utterances;
        if (utterances.Count == 0) _rows.Children.Add(new TextBlock { Text = "Dictate something: its words show here.", Foreground = Grey, Margin = new Thickness(2, 6, 2, 6) });
        _pickedView = null;
        foreach (var u in utterances)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
            foreach (var w in u.Words)
            {
                var reference = new WordRef(u.UtteranceId, u.IntentId, w.Index);
                var picked = reference == _picked;
                if (picked) _pickedView = w;
                var chip = WordChip(w, picked, u.WouldDrop);
                chip.MouseLeftButtonUp += async (_, _) => await Pick(reference, w);
                row.Children.Add(chip);
            }
            _rows.Children.Add(row);
            if (u.NotFollowed is { } why) _rows.Children.Add(new TextBlock { Text = why, Foreground = Grey, FontSize = 11, Margin = new Thickness(4, 0, 0, 4) });
        }
        if (_pickedView is null) _picked = null;
        _hint.Visibility = _options.Tracker.Selected is null ? Visibility.Collapsed : Visibility.Visible;
        Enable();
    }

    private async Task Pick(WordRef word, WordView view)
    {
        _picked = word;
        _pickedView = view;
        Refresh();
        if (view.State != WordState.Live)
        {
            Say(view.State == WordState.Deleted ? "deleted: nothing to select" : "not followed in the app: mark it with ✗ or ✓");
            return;
        }
        var result = await Task.Run(() => _options.Tracker.SelectAsync(word));
        Say(FeedbackPanel.Say(result, "selected", view.Now ?? view.Typed));
    }

    private async Task Act(Func<WordRef, Task<PanelResult>> action, string done)
    {
        if (_picked is not { } word || _pickedView is not { } view) return;
        Enable(busy: true);
        try
        {
            var result = await Task.Run(() => action(word));
            Say(FeedbackPanel.Say(result, done, view.Now ?? view.Typed));
        }
        finally
        {
            Enable();
        }
    }

    private void Enable(bool busy = false)
    {
        var any = !busy && _pickedView is not null;
        _delete.IsEnabled = any && _pickedView!.State == WordState.Live;
        _wrong.IsEnabled = any;
        _right.IsEnabled = any;
    }

    private static Button Tool(string text, string tip) => new()
    {
        Content = text,
        ToolTip = tip,
        Margin = new Thickness(2, 4, 4, 2),
        Padding = new Thickness(10, 3, 10, 3),
        Focusable = false,
    };

    /// <param name="wouldDrop">Round 2, step 2: normal mode would have held the dictation back or dropped it: grey italics.</param>
    private Border WordChip(WordView w, bool picked, WouldDropReason? wouldDrop = null)
    {
        var chip = Chip(w.Now ?? w.Typed, w.State == WordState.Live ? w.Doubt : Doubt.None, small: false);
        var text = (TextBlock)chip.Child;
        if (w.State == WordState.Deleted)
        {
            text.Text = w.Typed;
            text.Foreground = Grey;
            text.TextDecorations = TextDecorations.Strikethrough;
        }
        else if (w.State == WordState.NotFollowed || wouldDrop is not null)
        {
            text.Foreground = Grey;
            text.FontStyle = FontStyles.Italic;
        }
        if (w.Marked is { } wrong) text.Inlines.Add(new System.Windows.Documents.Run(wrong ? " ✗" : " ✓") { Foreground = wrong ? RedLine : Green, FontSize = 11 });
        if (picked)
        {
            chip.BorderBrush = Picked;
            chip.BorderThickness = new Thickness(1.5);
        }
        chip.Cursor = Cursors.Hand;
        chip.ToolTip = Tip(w, wouldDrop);
        return chip;
    }

    private Border Chip(string text, Doubt doubt, bool small) => new()
    {
        Background = doubt switch { Doubt.Red => RedBack, Doubt.Yellow => YellowBack, _ => Brushes.Transparent },
        BorderBrush = Brushes.Transparent,
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(3),
        Padding = new Thickness(3, 1, 3, 2),
        Margin = new Thickness(small ? 4 : 1, 1, small ? 0 : 1, 1),
        Child = new TextBlock
        {
            Text = text,
            Foreground = Ink,
            FontSize = small ? 11 : 14,
            TextDecorations = doubt switch { Doubt.Red => RedUnderline, Doubt.Yellow => YellowUnderline, _ => null },
        },
    };

    private string Tip(WordView w, WouldDropReason? wouldDrop)
    {
        var lines = new List<string>
        {
            w.Conf is { } c ? $"confidence {c.ToString("0.00", CultureInfo.InvariantCulture)}" : "confidence unknown",
        };
        if (w.Doubt == Doubt.Red) lines.Add($"red: below {_options.Config.RedBelow.ToString("0.00", CultureInfo.InvariantCulture)}");
        else if (w.Doubt == Doubt.Yellow) lines.Add($"yellow: below {_options.Config.YellowBelow.ToString("0.00", CultureInfo.InvariantCulture)}, or heard differently without hotwords");
        if (w.Now is { } now && now != w.Typed) lines.Add($"typed as “{w.Typed}”");
        if (w.IsLastWord) lines.Add("the last word heard");
        if (w.State == WordState.Deleted) lines.Add(w.TypedOver ? "a later dictation was typed over it" : "deleted");
        if (w.State == WordState.NotFollowed) lines.Add("not followed in the app");
        if (wouldDrop is { } why) lines.Add(FeedbackPanel.WouldDropTip(why));
        return string.Join("\n", lines);
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 12;
        Top = area.Bottom - ActualHeight - 12;
    }

    private static TextDecorationCollection Underline(Brush brush, bool dotted)
    {
        var pen = new Pen(brush, 2) { DashStyle = dotted ? DashStyles.Dot : DashStyles.Solid, DashCap = PenLineCap.Round };
        pen.Freeze();
        var decorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel) };
        decorations.Freeze();
        return decorations;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // A tool palette that never takes focus: clicks reach it, the app being dictated into stays active.
    private void NeverActivate()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtrW(handle, GwlExStyle);
        SetWindowLongPtrW(handle, GwlExStyle, (style | WsExNoActivate | WsExToolWindow) & ~WsExAppWindow);
        HwndSource.FromHwnd(handle)?.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message != WmMouseActivate) return 0;
            handled = true;
            return MaNoActivate;
        });
    }

    private const int GwlExStyle = -20;
    private const nint WsExNoActivate = 0x08000000;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExAppWindow = 0x00040000;
    private const int WmMouseActivate = 0x0021;
    private const nint MaNoActivate = 3;

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);
}
