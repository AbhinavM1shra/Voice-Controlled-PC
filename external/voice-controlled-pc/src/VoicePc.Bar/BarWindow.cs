using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VoicePc.Bar.Interop;
using VoicePc.Execution;
using VoicePc.Feedback;
using Shapes = System.Windows.Shapes;

namespace VoicePc.Bar;

/// <summary>What the bar's controls ask the controller to do.</summary>
/// <summary>Which controls do something in this host; the others are hidden or only show state.</summary>
internal sealed record BarFeatures(bool Microphone, bool Mode, bool Stop, bool Help, bool Answer = false);

internal sealed record BarActions(
    Action Microphone,
    Action Mode,
    Action Stop,
    Action Help,
    Action History,
    Action Dock,
    Action Close,
    Action<bool>? Answer = null);

/// <summary>
/// The status bar (architecture doc, Layer 9): docked to the top of the screen like Voice Access's bar,
/// or floating. It never takes focus. From left to right: the microphone (state, input level; click
/// for hands-free), the mode (click to change), the caption (live text while you speak, then the
/// final text with the commands in it marked, and the router's decision), a hint line under it, the
/// step running now and the next one (or the last result), a PREVIEW badge while Layers 5–8 are not
/// built, and buttons for stop, help, history, dock/float and close. It draws <see cref="BarState"/>
/// and nothing else: every decision is made in <see cref="FeedbackModel"/>.
/// </summary>
internal sealed class BarWindow : Window, IBarView
{
    public const double BarHeight = 56;
    private const double FloatWidth = 1040;

    private readonly BarActions actions;
    private readonly BarFeatures features;
    private Theme theme;
    private IntPtr hwnd;
    private AppBar? appBar;
    private bool docked;
    private BarState? last;
    private string captionKey = "";
    private bool spinning;

    // Elements (rebuilt when the theme changes).
    private Border root = null!;
    private Shapes.Ellipse ring = null!;
    private ScaleTransform ringScale = null!;
    private BarButton mic = null!;
    private Button modeChip = null!;
    private TextBlock modeName = null!;
    private TextBlock modePolicy = null!;
    private Grid captionArea = null!;
    private ScrollViewer captionScroll = null!;
    private TextBlock caption = null!;
    private Border decision = null!;
    private TextBlock decisionText = null!;
    private DockPanel hintRow = null!;
    private TextBlock hintIcon = null!;
    private TextBlock hintText = null!;
    private StackPanel queue = null!;
    private TextBlock line1Icon = null!;
    private RotateTransform spin = null!;
    private TextBlock line1Label = null!;
    private TextBlock line1Text = null!;
    private DockPanel line2 = null!;
    private TextBlock line2Label = null!;
    private TextBlock line2Text = null!;
    private Border previewBadge = null!;
    private BarButton stop = null!;
    private BarButton help = null!;
    private BarButton history = null!;
    private BarButton dock = null!;

    public BarWindow(Theme theme, bool floating, BarFeatures features, BarActions actions)
    {
        this.theme = theme;
        this.features = features;
        this.actions = actions;
        docked = !floating;
        Title = "Voice control";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.Manual;
        Height = BarHeight;
        Width = FloatWidth;
        UseLayoutRounding = true;
        Background = theme.Background;
        AutomationProperties.SetName(this, "Voice control status bar");
        Content = Build();
        PlaceFloating();
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => appBar?.Dispose();
    }

    /// <summary>The Windows theme or high contrast changed.</summary>
    public event Action? ThemeChanged;

    public bool Docked => docked;

    public Rect PanelAnchor => new(Left, Top, ActualWidth, ActualHeight);

    public bool CentrePanels => false;

    /// <summary>Redraws everything with a new theme.</summary>
    public void ApplyTheme(Theme newTheme)
    {
        theme = newTheme;
        Background = theme.Background;
        spinning = false;
        captionKey = "";
        Content = Build();
        if (last is not null)
        {
            Render(last);
        }
    }

    /// <summary>Docks to the top edge (reserving the strip), or floats near the top centre.</summary>
    public void SetDocked(bool toTop)
    {
        docked = toTop;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }
        if (toTop)
        {
            appBar ??= NewAppBar();
            if (!appBar.Dock())
            {
                docked = false; // the shell refused; stay floating
            }
        }
        else
        {
            appBar?.Undock();
            PlaceFloating();
        }
        Native.SetCorners(hwnd, round: !docked);
        StyleFrame();
    }

    /// <summary>Says something to screen readers (UI Automation notification), without moving focus.</summary>
    public void Announce(string text, bool important)
    {
        try
        {
            // The window's own peer: a plain Border may have none, and then nothing would be said.
            var peer = UIElementAutomationPeer.FromElement(this) ?? UIElementAutomationPeer.CreatePeerForElement(this);
            peer?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                important ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent,
                text, "VoicePc.Bar");
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // No UI Automation client is listening, or it went away: nothing to say.
        }
    }

    public void Render(BarState s)
    {
        RenderMicrophone(s);
        RenderMode(s);
        RenderCaption(s);
        RenderHint(s);
        RenderQueue(s);
        previewBadge.Visibility = s.Preview ? Visibility.Visible : Visibility.Collapsed;
        stop.Button.Visibility = s.CanStop && features.Stop ? Visibility.Visible : Visibility.Collapsed;
        help.Active = s.HelpVisible;
        captionArea.Opacity = s.Mic == MicState.Sleeping ? 0.6 : 1;
        last = s;
    }

    /// <summary>Marks the history button while the history panel is open.</summary>
    public void SetHistoryOpen(bool open) => history.Active = open;

    // ---- Layout ----

    private UIElement Build()
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        // Microphone with its level ring.
        var micArea = new Grid { Width = 48, Height = 48, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        ringScale = new ScaleTransform(1, 1);
        ring = new Shapes.Ellipse
        {
            Width = 44,
            Height = 44,
            StrokeThickness = 3,
            Stroke = theme.Accent,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = ringScale,
        };
        mic = new BarButton(theme, Glyph.Mic, "Microphone", actions.Microphone, size: 36, iconSize: 16, radius: 18, filled: true);
        micArea.Children.Add(ring);
        micArea.Children.Add(mic.Button);
        Grid.SetColumn(micArea, 0);
        grid.Children.Add(micArea);

        // Mode chip.
        modeName = Ui.Text(theme, "Command", 13, theme.Text, FontWeights.SemiBold);
        modePolicy = Ui.Text(theme, "follows focus", 10, theme.TextSecondary);
        var modeStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        modeStack.Children.Add(modeName);
        modeStack.Children.Add(modePolicy);
        modeChip = new Button
        {
            Template = Ui.FlatTemplate(6),
            Content = modeStack,
            Padding = new Thickness(10, 3, 10, 4),
            MinWidth = 96,
            Height = 38,
            Focusable = false,
            IsTabStop = false,
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 12, 0),
            ToolTip = features.Mode ? "Change mode: default (follows focus) → command → dictation" : "Mode",
        };
        modeChip.Click += (_, _) => actions.Mode();
        if (!features.Mode)
        {
            modeChip.Cursor = null; // shows the mode; nothing to click
        }
        Grid.SetColumn(modeChip, 1);
        grid.Children.Add(modeChip);

        // Caption and hint.
        captionArea = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        captionArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        captionArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var captionRow = new DockPanel { LastChildFill = true };
        decisionText = Ui.Text(theme, "", 11, theme.TextSecondary, FontWeights.SemiBold);
        decision = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = decisionText,
            Visibility = Visibility.Collapsed,
        };
        DockPanel.SetDock(decision, Dock.Right);
        captionRow.Children.Add(decision);
        caption = new TextBlock
        {
            FontFamily = theme.Font,
            FontSize = 16,
            Foreground = theme.Text,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(caption, "Caption");
        captionScroll = new ScrollViewer
        {
            Content = caption,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        captionRow.Children.Add(captionScroll);
        Grid.SetRow(captionRow, 0);
        captionArea.Children.Add(captionRow);

        hintRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed };
        hintIcon = Ui.Icon(theme, Glyph.Info, 11, theme.TextSecondary);
        hintIcon.Margin = new Thickness(0, 1, 5, 0);
        DockPanel.SetDock(hintIcon, Dock.Left);
        hintRow.Children.Add(hintIcon);
        hintText = Ui.Text(theme, "", 12, theme.TextSecondary);
        hintRow.Children.Add(hintText);
        Grid.SetRow(hintRow, 1);
        captionArea.Children.Add(hintRow);
        Grid.SetColumn(captionArea, 2);
        grid.Children.Add(captionArea);

        // Now / Next, or the last result.
        queue = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 400, MinWidth = 180, Margin = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };
        var line1 = new DockPanel { LastChildFill = true };
        spin = new RotateTransform(0);
        line1Icon = Ui.Icon(theme, Glyph.Play, 13, theme.AccentText);
        line1Icon.Margin = new Thickness(0, 1, 6, 0);
        line1Icon.RenderTransformOrigin = new Point(0.5, 0.5);
        line1Icon.RenderTransform = spin;
        DockPanel.SetDock(line1Icon, Dock.Left);
        line1.Children.Add(line1Icon);
        line1Label = Ui.Label(theme, "NOW");
        DockPanel.SetDock(line1Label, Dock.Left);
        line1.Children.Add(line1Label);
        line1Text = Ui.Text(theme, "", 14, theme.Text, FontWeights.SemiBold);
        line1.Children.Add(line1Text);
        queue.Children.Add(line1);
        line2 = new DockPanel { LastChildFill = true, Margin = new Thickness(19, 0, 0, 0) };
        line2Label = Ui.Label(theme, "NEXT");
        DockPanel.SetDock(line2Label, Dock.Left);
        line2.Children.Add(line2Label);
        line2Text = Ui.Text(theme, "", 12, theme.TextSecondary);
        line2.Children.Add(line2Text);
        queue.Children.Add(line2);
        Grid.SetColumn(queue, 3);
        grid.Children.Add(queue);

        // Preview badge.
        previewBadge = new Border
        {
            BorderBrush = theme.Warning,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.Text(theme, "PREVIEW", 10, theme.Warning, FontWeights.SemiBold),
            ToolTip = "Preview: Layers 5, 7 and 8 are not built yet, so commands and text are shown here but not carried out.",
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(previewBadge, "Preview: commands are shown, not carried out");
        Grid.SetColumn(previewBadge, 4);
        grid.Children.Add(previewBadge);

        // Buttons.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        stop = new BarButton(theme, Glyph.Stop, "Stop (or say “stop”)", actions.Stop);
        stop.Icon.Foreground = theme.Error;
        help = new BarButton(theme, Glyph.Help, "What can I say?", actions.Help);
        history = new BarButton(theme, Glyph.History, "Recent: what was heard and what happened", actions.History);
        dock = new BarButton(theme, docked ? Glyph.Unpin : Glyph.Pin, docked ? "Float the bar" : "Dock the bar to the top of the screen", actions.Dock);
        var close = new BarButton(theme, Glyph.Close, "Close voice control", actions.Close);
        foreach (var b in new[] { stop, help, history, dock, close })
        {
            b.Button.Margin = new Thickness(2, 0, 2, 0);
            buttons.Children.Add(b.Button);
        }
        stop.Button.Visibility = Visibility.Collapsed;
        help.Button.Visibility = features.Help ? Visibility.Visible : Visibility.Collapsed;
        if (!features.Microphone)
        {
            mic.Button.Cursor = null;
        }
        Grid.SetColumn(buttons, 5);
        grid.Children.Add(buttons);

        root = new Border { Child = grid, Background = theme.Background, BorderBrush = theme.Border };
        // Floating: drag the bar by any empty part of it.
        root.MouseLeftButtonDown += (_, e) =>
        {
            if (!docked && e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                }
            }
        };
        StyleFrame();
        return root;
    }

    private void StyleFrame()
    {
        if (root is null)
        {
            return;
        }
        root.BorderThickness = docked ? new Thickness(0, 0, 0, 1) : new Thickness(1);
        root.CornerRadius = docked ? new CornerRadius(0) : new CornerRadius(8);
        if (dock is not null)
        {
            dock.Icon.Text = docked ? Glyph.Unpin : Glyph.Pin;
            dock.SetName(docked ? "Float the bar" : "Dock the bar to the top of the screen");
        }
    }

    // ---- Drawing ----

    private void RenderMicrophone(BarState s)
    {
        (Brush fill, Brush fg, string glyph) = s.Mic switch
        {
            MicState.Problem => (theme.ErrorFill, theme.OnAccent, Glyph.Warning),
            MicState.MutedInWindows => (theme.Subtle, theme.Warning, Glyph.MicOff),
            MicState.Sleeping => (theme.Subtle, theme.TextSecondary, Glyph.Moon),
            MicState.Listening or MicState.Hearing => (theme.Accent, theme.OnAccent, Glyph.Mic),
            MicState.Muted or MicState.Starting => (theme.Subtle, theme.TextTertiary, Glyph.Mic),
            _ => (theme.Subtle, theme.Text, Glyph.Mic),
        };
        mic.Fill = fill;
        mic.Icon.Foreground = fg;
        mic.Icon.Text = glyph;
        bool live = s.Mic is MicState.Listening or MicState.Hearing;
        ring.Opacity = live ? 0.25 + 0.75 * s.Level : 0;
        double scale = live ? 0.9 + 0.18 * s.Level : 1;
        ringScale.ScaleX = scale;
        ringScale.ScaleY = scale;
        string action = s.Mic == MicState.Sleeping ? "wake up" : s.HandsFree ? "stop hands-free listening" : "start hands-free listening";
        bool clickable = s.Mic == MicState.Sleeping ? features.Mode : features.Microphone;
        mic.SetName(clickable ? $"{s.MicLabel}. Click to {action}." : $"{s.MicLabel}.");
    }

    private void RenderMode(BarState s)
    {
        modeName.Text = s.ModeLabel;
        modePolicy.Text = s.Mode switch
        {
            RecognitionMode.Sleep => "say “wake up”",
            RecognitionMode.Spelling => "say “done”",
            _ => s.FollowsFocus ? "follows focus" : "fixed",
        };
        modeChip.Background = theme.ModeTint(s.Mode);
        AutomationProperties.SetName(modeChip, features.Mode ? $"{s.ModeLabel} mode, {modePolicy.Text}. Click to change." : $"{s.ModeLabel} mode, {modePolicy.Text}.");
    }

    private void RenderCaption(BarState s)
    {
        var c = s.Caption;
        string key = $"{c.Kind}|{c.UtteranceId}|{c.Text}|{c.Parts.Count}|{c.Decision?.Label}|{s.IdleText}|{s.Problem}";
        if (key == captionKey)
        {
            return;
        }
        captionKey = key;
        caption.Inlines.Clear();
        caption.FontStyle = FontStyles.Normal;
        decision.Visibility = Visibility.Collapsed;
        switch (c.Kind)
        {
            case CaptionKind.Idle:
                caption.Inlines.Add(new Run(s.Problem ?? s.IdleText) { Foreground = s.Problem is not null ? theme.Error : theme.TextSecondary });
                break;
            case CaptionKind.Live:
                if (c.Text.Length == 0)
                {
                    caption.Inlines.Add(new Run("Listening…") { Foreground = theme.TextSecondary });
                }
                else
                {
                    // Live text may still change: lighter, until the final transcript replaces it.
                    caption.Inlines.Add(new Run(c.Text) { Foreground = theme.TextSecondary });
                }
                break;
            case CaptionKind.Recognising:
                caption.Inlines.Add(new Run(c.Text.Length > 0 ? c.Text : "…") { Foreground = theme.TextSecondary });
                caption.Inlines.Add(new Run("  ·  recognising") { Foreground = theme.TextTertiary, FontSize = 12 });
                break;
            case CaptionKind.Final:
                if (c.Parts.Count == 0)
                {
                    caption.Inlines.Add(new Run(c.Text) { Foreground = theme.Text });
                }
                else
                {
                    for (int i = 0; i < c.Parts.Count; i++)
                    {
                        if (i > 0)
                        {
                            caption.Inlines.Add(new Run(" "));
                        }
                        caption.Inlines.Add(PartInline(c.Parts[i]));
                    }
                }
                if (c.Decision is { } d)
                {
                    decisionText.Text = d.Label;
                    (decision.Background, decisionText.Foreground) = d.Kind switch
                    {
                        DecisionKind.Command or DecisionKind.DictationCommand or DecisionKind.TextAndCommands or DecisionKind.Control
                            => (theme.ChipBackground, theme.ChipText),
                        DecisionKind.UnknownCommand => (theme.Subtle, theme.Warning),
                        DecisionKind.Ignored => (theme.Subtle, theme.TextTertiary),
                        _ => (theme.Subtle, theme.TextSecondary),
                    };
                    decision.ToolTip = d.Detail is { } detail ? $"{d.Label}: {detail}" : d.Label;
                    AutomationProperties.SetName(decision, (string)decision.ToolTip);
                    decision.Visibility = Visibility.Visible;
                }
                break;
        }
        AutomationProperties.SetName(caption, c.Kind == CaptionKind.Idle ? s.Problem ?? s.IdleText : c.Text);
        // Keep the newest words in view: live captions grow at the end.
        captionScroll.UpdateLayout();
        captionScroll.ScrollToRightEnd();
    }

    private Inline PartInline(CaptionPart part) => part.Kind switch
    {
        PartKind.Command or PartKind.Control => new InlineUIContainer(Ui.Chip(theme, part.Text, theme.ChipBackground, theme.ChipText, 14))
        {
            BaselineAlignment = BaselineAlignment.Center,
        },
        PartKind.Ignored => new Run(part.Text) { Foreground = theme.TextTertiary, TextDecorations = TextDecorations.Strikethrough },
        PartKind.Spelling => new Run(part.Text) { Foreground = theme.Text, FontFamily = theme.Mono },
        _ => new Run(part.Text) { Foreground = theme.Text },
    };

    private void RenderHint(BarState s)
    {
        if (s.Spelling is { Length: > 0 } spelled && s.Problem is null)
        {
            hintIcon.Text = Glyph.Keyboard;
            hintIcon.Foreground = theme.AccentText;
            hintText.Text = $"Spelled so far:  {string.Join(' ', spelled.Select(ch => ch == ' ' ? "␣" : ch.ToString()))}   ·  say “done” to finish";
            hintText.Foreground = theme.Text;
            hintRow.Visibility = Visibility.Visible;
            return;
        }
        if (s.Hint is not { } h)
        {
            hintRow.Visibility = Visibility.Collapsed;
            return;
        }
        hintIcon.Text = h.Kind switch
        {
            NoticeKind.Error => Glyph.Error,
            NoticeKind.Warning => Glyph.Warning,
            NoticeKind.Question => Glyph.Help,
            _ => Glyph.Info,
        };
        hintIcon.Foreground = theme.NoticeBrush(h.Kind);
        hintText.Text = h.Text;
        hintText.Foreground = theme.NoticeBrush(h.Kind);
        hintText.ToolTip = h.Text;
        hintRow.Visibility = Visibility.Visible;
    }

    private void RenderQueue(BarState s)
    {
        if (s.Now is { } now)
        {
            queue.Visibility = Visibility.Visible;
            line1Label.Visibility = Visibility.Visible;
            line1Label.Text = now.Of > 1 ? $"NOW {now.Number}/{now.Of}" : "NOW";
            line1Text.Text = now.Title;
            line1Text.Foreground = theme.Text;
            line1Text.ToolTip = now.Title;
            SetLine1Icon(now.Status == StepStatus.Running ? Glyph.Sync : Glyph.Play, theme.AccentText, spinning: now.Status == StepStatus.Running);
            if (s.Next is { } next)
            {
                line2.Visibility = Visibility.Visible;
                line2Label.Text = "NEXT";
                line2Text.Text = s.MoreQueued > 0 ? $"{next.Title}   +{s.MoreQueued} more" : next.Title;
                line2Text.ToolTip = line2Text.Text;
            }
            else
            {
                line2.Visibility = Visibility.Collapsed;
            }
            AutomationProperties.SetName(queue, s.Next is null ? $"Now: {now.Title}" : $"Now: {now.Title}. Next: {s.Next.Title}");
            return;
        }
        if (s.Result is { } r)
        {
            queue.Visibility = Visibility.Visible;
            (string glyph, Brush brush, string label) = r.Kind switch
            {
                ResultKind.Success => (Glyph.Check, theme.Success, "DONE"),
                ResultKind.Preview => (Glyph.View, theme.Warning, "PREVIEW"),
                ResultKind.Failure => (Glyph.Error, theme.Error, ""),
                ResultKind.Cancelled => (Glyph.Cancel, theme.TextSecondary, ""),
                _ => (Glyph.Info, theme.TextSecondary, ""),
            };
            SetLine1Icon(glyph, brush, spinning: false);
            line1Label.Text = label;
            line1Label.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            line1Text.Text = r.Text;
            line1Text.Foreground = r.Kind == ResultKind.Failure ? theme.Error : theme.Text;
            line1Text.ToolTip = r.Text;
            if (r.Kind == ResultKind.Preview)
            {
                line2.Visibility = Visibility.Visible;
                line2Label.Text = "";
                line2Text.Text = "shown, not carried out";
            }
            else
            {
                line2.Visibility = Visibility.Collapsed;
            }
            AutomationProperties.SetName(queue, r.Text);
            return;
        }
        SetLine1Icon(Glyph.Play, theme.AccentText, spinning: false);
        queue.Visibility = Visibility.Collapsed;
    }

    private void SetLine1Icon(string glyph, Brush brush, bool spinning)
    {
        line1Icon.Text = glyph;
        line1Icon.Foreground = brush;
        if (spinning == this.spinning)
        {
            return;
        }
        this.spinning = spinning;
        if (spinning)
        {
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(1.2)))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            });
        }
        else
        {
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            spin.Angle = 0;
        }
    }

    // ---- Window plumbing ----

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        hwnd = NoActivate.Apply(this);
        HwndSource.FromHwnd(hwnd)?.AddHook(WatchSettings);
        Native.SetCorners(hwnd, round: !docked);
        // Dock once Show() has finished: WPF applies its own placement after SourceInitialized,
        // which would otherwise undo the app bar's.
        Dispatcher.InvokeAsync(() => SetDocked(docked), DispatcherPriority.Loaded);
    }

    private AppBar NewAppBar()
    {
        var bar = new AppBar(hwnd, BarHeight, Dispatcher);
        // Step back while a full-screen app (a video, a slide show) has the monitor.
        bar.FullScreenChanged += fullScreen => Topmost = !fullScreen;
        return bar;
    }

    private void PlaceFloating()
    {
        var area = SystemParameters.WorkArea; // primary monitor, in DIPs
        double width = Math.Min(FloatWidth, Math.Max(480, area.Width - 32));
        double left = area.Left + (area.Width - width) / 2;
        double top = area.Top + 8;
        Width = width;
        Height = BarHeight;
        Left = left;
        Top = top;
        if (hwnd != IntPtr.Zero)
        {
            // Coming from the docked strip: WPF may still believe it has this width and not resize,
            // so size the window directly as well.
            uint dpi = Native.GetDpiForWindow(hwnd);
            double scale = (dpi == 0 ? 96 : dpi) / 96.0;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, (int)Math.Round(left * scale), (int)Math.Round(top * scale),
                (int)Math.Round(width * scale), (int)Math.Round(BarHeight * scale), Native.SWP_NOACTIVATE);
        }
    }

    private IntPtr WatchSettings(IntPtr window, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_SYSCOLORCHANGE
            || msg == Native.WM_SETTINGCHANGE && lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) is "ImmersiveColorSet" or "WindowsThemeElement")
        {
            Dispatcher.InvokeAsync(() => ThemeChanged?.Invoke());
        }
        return IntPtr.Zero;
    }
}
