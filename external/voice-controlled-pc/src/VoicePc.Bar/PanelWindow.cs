using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using VoicePc.Bar.Interop;
using VoicePc.Feedback;

namespace VoicePc.Bar;

/// <summary>
/// A panel that drops down under the bar for "what can I say" and the history. Like the bar it never
/// takes focus, so it can stay open while the user keeps talking to the app underneath.
/// </summary>
internal sealed class PanelWindow : Window
{
    private const double PanelWidth = 470;

    private readonly Action onClose;
    private Theme theme;
    private TextBlock title = null!;
    private TextBlock subtitle = null!;
    private StackPanel body = null!;
    private ScrollViewer scroll = null!;

    public PanelWindow(Theme theme, Action onClose)
    {
        this.theme = theme;
        this.onClose = onClose;
        Title = "Voice control";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        Width = PanelWidth;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 560;
        UseLayoutRounding = true;
        Content = Build();
        SourceInitialized += (_, _) =>
        {
            var hwnd = NoActivate.Apply(this);
            Native.SetCorners(hwnd, round: true);
        };
    }

    public void ApplyTheme(Theme newTheme)
    {
        theme = newTheme;
        Content = Build();
    }

    public void ShowHelp(IReadOnlyList<HelpSection> sections, string mode)
    {
        title.Text = "What you can say";
        subtitle.Text = $"{mode} mode";
        body.Children.Clear();
        foreach (var section in sections)
        {
            body.Children.Add(Heading(section.Title));
            foreach (var item in section.Items)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };
                var phrase = Ui.Text(theme, item.Phrase, 13, theme.Text, FontWeights.SemiBold);
                phrase.TextTrimming = TextTrimming.None;
                phrase.TextWrapping = TextWrapping.Wrap;
                if (item.Note is { } note)
                {
                    var noteText = Ui.Text(theme, note, 12, theme.TextSecondary);
                    noteText.Margin = new Thickness(12, 0, 0, 0);
                    noteText.MaxWidth = 200;
                    noteText.TextAlignment = TextAlignment.Right;
                    DockPanel.SetDock(noteText, Dock.Right);
                    row.Children.Add(noteText);
                }
                row.Children.Add(phrase);
                AutomationProperties.SetName(row, item.Note is null ? item.Phrase : $"{item.Phrase}: {item.Note}");
                body.Children.Add(row);
            }
        }
        scroll.ScrollToTop();
    }

    public void ShowHistory(IReadOnlyList<HistoryEntry> entries, Func<TimeSpan, DateTime> wallClock)
    {
        title.Text = "Recent";
        subtitle.Text = "what was heard, and what happened";
        body.Children.Clear();
        if (entries.Count == 0)
        {
            body.Children.Add(Ui.Text(theme, "Nothing yet.", 13, theme.TextSecondary));
        }
        foreach (var entry in entries)
        {
            var item = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 4, 0, 6) };
            var top = new DockPanel { LastChildFill = true };
            var time = Ui.Text(theme, wallClock(entry.At).ToString("HH:mm:ss", CultureInfo.InvariantCulture), 11, theme.TextTertiary);
            time.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(time, Dock.Left);
            top.Children.Add(time);
            var heard = Ui.Text(theme, $"“{entry.Heard}”", 13, theme.Text);
            heard.TextTrimming = TextTrimming.None;
            heard.TextWrapping = TextWrapping.Wrap;
            top.Children.Add(heard);
            item.Children.Add(top);

            var outcome = new DockPanel { LastChildFill = true, Margin = new Thickness(56, 1, 0, 0) };
            (string glyph, Brush brush) = entry.Kind switch
            {
                ResultKind.Success => (Glyph.Check, theme.Success),
                ResultKind.Preview => (Glyph.View, theme.Warning),
                ResultKind.Failure => (Glyph.Error, theme.Error),
                ResultKind.Cancelled => (Glyph.Cancel, theme.TextSecondary),
                _ => (Glyph.Info, theme.TextSecondary),
            };
            var icon = Ui.Icon(theme, glyph, 11, brush);
            icon.Margin = new Thickness(0, 1, 6, 0);
            DockPanel.SetDock(icon, Dock.Left);
            outcome.Children.Add(icon);
            var text = Ui.Text(theme, entry.Outcome, 12, entry.Kind == ResultKind.Failure ? theme.Error : theme.TextSecondary);
            text.TextTrimming = TextTrimming.None;
            text.TextWrapping = TextWrapping.Wrap;
            outcome.Children.Add(text);
            item.Children.Add(outcome);
            AutomationProperties.SetName(item, $"{entry.Heard}: {entry.Outcome}");
            body.Children.Add(item);
        }
        scroll.ScrollToTop();
    }

    /// <summary>Shows the panel under the bar's right-hand end.</summary>
    public void PlaceUnder(Window bar) => PlaceUnder(new Rect(bar.Left, bar.Top, bar.ActualWidth, bar.ActualHeight), centre: false);

    /// <summary>Shows the panel under a part of the screen (DIPs): under its right-hand end, or centred (the island).</summary>
    public void PlaceUnder(Rect anchor, bool centre)
    {
        Left = centre ? anchor.Left + (anchor.Width - PanelWidth) / 2 : Math.Max(anchor.Left + 8, anchor.Right - PanelWidth - 8);
        Top = anchor.Bottom + 6;
        if (!IsVisible)
        {
            Show();
        }
    }

    private UIElement Build()
    {
        Background = theme.Panel;
        title = Ui.Text(theme, "", 15, theme.Text, FontWeights.SemiBold);
        subtitle = Ui.Text(theme, "", 12, theme.TextSecondary);
        var close = new BarButton(theme, Glyph.Close, "Close", onClose, size: 28, iconSize: 11);
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(16, 12, 10, 8) };
        DockPanel.SetDock(close.Button, Dock.Right);
        header.Children.Add(close.Button);
        var titles = new StackPanel { Orientation = Orientation.Vertical };
        titles.Children.Add(title);
        titles.Children.Add(subtitle);
        header.Children.Add(titles);

        body = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(16, 0, 16, 14) };
        scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            IsTabStop = false,
        };
        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(scroll);
        return new Border
        {
            Child = layout,
            Background = theme.Panel,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        };
    }

    private TextBlock Heading(string text)
    {
        var heading = Ui.Text(theme, text.ToUpperInvariant(), 11, theme.AccentText, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 10, 0, 4);
        heading.TextTrimming = TextTrimming.None;
        heading.TextWrapping = TextWrapping.Wrap;
        return heading;
    }
}
