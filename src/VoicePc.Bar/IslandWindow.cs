using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using VoicePc.Bar.Interop;
using VoicePc.Execution;
using VoicePc.Feedback;
using Shapes = System.Windows.Shapes;

namespace VoicePc.Bar;

/// <summary>Which controls do something in this host; the others are hidden or only show state.</summary>
internal sealed record BarFeatures(bool Microphone, bool Mode, bool Stop, bool Help, bool Answer);

/// <summary>What the island's controls ask the controller to do.</summary>
internal sealed record BarActions(
    Action Microphone,
    Action Mode,
    Action Stop,
    Action Help,
    Action History,
    Action Close,
    Action<bool> Answer);

/// <summary>
/// The Voice Island: the status bar redrawn as a near-black capsule at the top centre of the screen
/// (design exploration, 10 Dec, concept A). At rest it is a small pill with the mode; while you speak
/// it widens for a waveform and your words; for a plan's question it drops into a card with one chip
/// per step; while steps run it shows "Step 2 of 3" and one bar segment per step; errors get an amber
/// edge and one short shake. Then it shrinks back. Help, history, close and the mode switch appear on
/// hover; stop whenever something can be stopped.
/// <para>
/// One window, a little larger than the biggest state, with a transparent background
/// (<see cref="Window.AllowsTransparency"/>): Windows passes clicks on its fully transparent pixels
/// to whatever is under them, so only the capsule itself is clickable. It never takes focus
/// (<see cref="NoActivate"/>), follows high contrast, and when Windows' animation effects are off
/// every change is instant and the waveform is a plain level meter. It
/// draws <see cref="BarState"/> and decides nothing.
/// </para>
/// </summary>
internal sealed class IslandWindow : Window
{
    private const double WindowWidth = 720;
    private const double WindowHeight = 400;
    private const double TopGap = 10;
    private const double ContentMaxWidth = 520;

    /// <summary>The widest the head row gets; past it the caption ends in "…" (the window keeps room for the shadow).</summary>
    private const double HeadMaxWidth = 620;
    private static readonly Thickness Pad = new(8, 8, 12, 8);
    private static readonly double[] WaveShape = [0.45, 0.8, 0.6, 1.0, 0.55, 0.75, 0.4];

    private readonly BarActions actions;
    private readonly BarFeatures features;
    private readonly DispatcherTimer waveTimer;
    private Theme theme;
    private Palette p = null!;
    private BarState? last;
    private bool hover;
    private bool historyOpen;
    private bool alarmed;
    private bool dotsOn;
    private double level;
    private Size target;

    // Elements (rebuilt when the theme changes).
    private Border capsule = null!;
    private StackPanel content = null!;
    private TranslateTransform shake = null!;
    private Shapes.Ellipse halo = null!;
    private ScaleTransform haloScale = null!;
    private Button mic = null!;
    private TextBlock micIcon = null!;
    private StackPanel wave = null!;
    private ScaleTransform[] waveScales = [];
    private TextBlock caption = null!;
    private StackPanel dots = null!;
    private Button modeChip = null!;
    private TextBlock modeText = null!;
    private Button stop = null!;
    private Button help = null!;
    private Button history = null!;
    private Button close = null!;
    private StackPanel detail = null!;
    private TextBlock detailIcon = null!;
    private TextBlock detailTitle = null!;
    private WrapPanel chips = null!;
    private UniformGrid progress = null!;
    private TextBlock detailText = null!;
    private StackPanel answers = null!;
    private Border countdown = null!;
    private ScaleTransform countdownScale = null!;

    // The question's countdown: its deadline on this clock, and its whole answer window.
    private readonly DispatcherTimer countdownTimer;
    private long questionDeadline;
    private double questionHoldMs;

    public IslandWindow(Theme theme, BarFeatures features, BarActions actions)
    {
        this.theme = theme;
        this.features = features;
        this.actions = actions;
        Title = "Voice control";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // alpha 0: clicks there reach the app below
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        Width = WindowWidth;
        Height = WindowHeight;
        UseLayoutRounding = true;
        AutomationProperties.SetName(this, "Voice control");
        waveTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        waveTimer.Tick += (_, _) => UpdateWave();
        countdownTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        countdownTimer.Tick += (_, _) => UpdateCountdown();
        Content = Build();
        Place();
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) =>
        {
            waveTimer.Stop();
            countdownTimer.Stop();
        };
    }

    /// <summary>The Windows theme or high contrast changed.</summary>
    public event Action? ThemeChanged;

    /// <summary>Where the help and history panels open under, in screen DIPs.</summary>
    public Rect PanelAnchor => new(Left + (WindowWidth - target.Width) / 2, Top + TopGap, target.Width, target.Height);

    /// <summary>Windows' "Animation effects" setting (Accessibility, Visual effects).</summary>
    private static bool Motion => SystemParameters.ClientAreaAnimation;

    public void SetHistoryOpen(bool open)
    {
        if (historyOpen != open)
        {
            historyOpen = open;
            if (last is not null)
            {
                Render(last);
            }
        }
    }

    public void ApplyTheme(Theme newTheme)
    {
        theme = newTheme;
        dotsOn = false;
        alarmed = false;
        target = default;
        Content = Build();
        if (last is not null)
        {
            Render(last);
        }
    }

    /// <summary>Says something to screen readers (UI Automation notification), without moving focus.</summary>
    public void Announce(string text, bool important)
    {
        try
        {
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
        last = s;
        bool sleeping = s.Mic == MicState.Sleeping || s.Mode == RecognitionMode.Sleep;
        bool live = s.Mic is MicState.Listening or MicState.Hearing;
        RenderMicrophone(s, live);
        RenderWave(s, live);
        RenderCaption(s, sleeping);
        bool warn = RenderDetail(s);
        bool idle = s.Caption.Kind == CaptionKind.Idle && detail.Visibility != Visibility.Visible && s.Problem is null;

        modeText.Text = s.ModeLabel;
        modeChip.Visibility = !sleeping && (idle || hover) ? Visibility.Visible : Visibility.Collapsed;
        string policy = s.Mode switch
        {
            RecognitionMode.Spelling => "say “done”",
            _ => s.FollowsFocus ? "follows focus" : "fixed",
        };
        modeChip.ToolTip = features.Mode ? $"{s.ModeLabel} mode, {policy}. Click to change." : $"{s.ModeLabel} mode, {policy}.";
        AutomationProperties.SetName(modeChip, (string)modeChip.ToolTip);

        stop.Visibility = s.CanStop && features.Stop ? Visibility.Visible : Visibility.Collapsed;
        help.Visibility = features.Help && (hover || s.HelpVisible) ? Visibility.Visible : Visibility.Collapsed;
        help.Background = s.HelpVisible ? p.Selected : Brushes.Transparent;
        history.Visibility = hover || historyOpen ? Visibility.Visible : Visibility.Collapsed;
        history.Background = historyOpen ? p.Selected : Brushes.Transparent;
        close.Visibility = hover ? Visibility.Visible : Visibility.Collapsed;

        capsule.Background = sleeping ? p.SleepFill : p.Fill;
        capsule.BorderBrush = warn ? p.Warning : p.Edge;
        if (warn && !alarmed)
        {
            Shake();
        }
        alarmed = warn;
        AutomationProperties.SetName(capsule, Summary(s));
        Resize();
    }

    // ---- Drawing ----

    private void RenderMicrophone(BarState s, bool live)
    {
        (string glyph, Brush fill, Brush fg) = s.Mic switch
        {
            MicState.Problem => (Glyph.Warning, p.Warning, p.OnAccent),
            MicState.MutedInWindows => (Glyph.MicOff, p.Track, p.Warning),
            MicState.Sleeping => (Glyph.Moon, Brushes.Transparent, p.Secondary),
            MicState.Listening or MicState.Hearing => (Glyph.Mic, p.Accent, p.OnAccent),
            _ => (Glyph.Mic, Brushes.Transparent, p.Secondary),
        };
        micIcon.Text = glyph;
        micIcon.Foreground = fg;
        mic.Background = fill;
        double l = Math.Sqrt(Math.Clamp(s.Level, 0, 1));
        halo.Opacity = live ? 0.18 + 0.4 * l : 0;
        haloScale.ScaleX = haloScale.ScaleY = live ? 0.85 + 0.3 * l : 0.85;
        string action = s.Mic == MicState.Sleeping ? "wake up" : s.HandsFree ? "stop hands-free listening" : "start hands-free listening";
        bool clickable = s.Mic == MicState.Sleeping ? features.Mode : features.Microphone;
        string name = clickable ? $"{s.MicLabel}. Click to {action}." : $"{s.MicLabel}.";
        mic.ToolTip = name;
        mic.Cursor = clickable ? Cursors.Hand : null;
        AutomationProperties.SetName(mic, name);
    }

    private void RenderWave(BarState s, bool live)
    {
        level = Math.Sqrt(Math.Clamp(s.Level, 0, 1));
        wave.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (live && Motion)
        {
            waveTimer.Start();
        }
        else
        {
            waveTimer.Stop();
        }
        UpdateWave();
    }

    /// <summary>Bars follow the input level; with motion on they also ripple a little, out of step.</summary>
    private void UpdateWave()
    {
        double t = Environment.TickCount64 / 1000.0;
        bool motion = Motion;
        for (int i = 0; i < waveScales.Length; i++)
        {
            double shape = motion ? WaveShape[i] * (0.7 + 0.3 * Math.Sin(t * 9 + i * 1.7)) : 1;
            waveScales[i].ScaleY = Math.Clamp(0.18 + 0.82 * level * shape * 1.3, 0.18, 1);
        }
    }

    private void RenderCaption(BarState s, bool sleeping)
    {
        var c = s.Caption;
        caption.Inlines.Clear();
        caption.FontSize = 14;
        bool recognising = false;
        if (s.Problem is { } problem)
        {
            caption.Inlines.Add(new Run(problem) { Foreground = p.Warning });
        }
        else if (sleeping)
        {
            caption.FontSize = 13;
            caption.Inlines.Add(new Run("Asleep") { Foreground = p.Text });
            caption.Inlines.Add(new Run("  ·  say “wake up”") { Foreground = p.Secondary });
        }
        else
        {
            switch (c.Kind)
            {
                case CaptionKind.Idle:
                    caption.FontSize = 13;
                    caption.Inlines.Add(new Run(s.IdleText) { Foreground = p.Secondary });
                    break;
                case CaptionKind.Live:
                    caption.Inlines.Add(c.Text.Length == 0
                        ? new Run("Listening…") { Foreground = p.Secondary }
                        : new Run(Tail(c.Text)) { Foreground = p.Text });
                    break;
                case CaptionKind.Recognising:
                    caption.Inlines.Add(new Run(c.Text.Length > 0 ? Tail(c.Text) : "Recognising") { Foreground = p.Text });
                    recognising = true;
                    break;
                case CaptionKind.Final:
                    if (c.Parts.Count == 0)
                    {
                        caption.Inlines.Add(new Run(Tail(c.Text)) { Foreground = p.Text });
                    }
                    else
                    {
                        for (int i = 0; i < c.Parts.Count; i++)
                        {
                            if (i > 0)
                            {
                                caption.Inlines.Add(new Run(" "));
                            }
                            caption.Inlines.Add(PartRun(c.Parts[i]));
                        }
                    }
                    if (c.Decision is { } d)
                    {
                        caption.Inlines.Add(new Run($"  ·  {d.Label}") { Foreground = p.Secondary, FontSize = 12 });
                    }
                    break;
            }
        }
        SetDots(recognising);
    }

    private Run PartRun(CaptionPart part) => part.Kind switch
    {
        PartKind.Command or PartKind.Control => new Run(part.Text) { Foreground = p.Accent, FontWeight = FontWeights.SemiBold },
        PartKind.Ignored => new Run(part.Text) { Foreground = p.Secondary, TextDecorations = TextDecorations.Strikethrough },
        PartKind.Spelling => new Run(part.Text) { Foreground = p.Text, FontFamily = theme.Mono },
        _ => new Run(part.Text) { Foreground = p.Text },
    };

    /// <summary>The detail under the caption: a question, spelling, the running step, a result or a hint. True when it warns.</summary>
    private bool RenderDetail(BarState s)
    {
        chips.Children.Clear();
        progress.Children.Clear();
        chips.Visibility = Visibility.Collapsed;
        progress.Visibility = Visibility.Collapsed;
        bool asking = false;
        var lines = new List<string>();
        string? title = null;
        string? glyph = null;
        Brush glyphBrush = p.Accent;
        bool warn = s.Problem is not null;

        if (s.Hint is { Kind: NoticeKind.Question } question)
        {
            var plan = PlanQuestion.Parse(question.Text);
            if (plan.Count > 1)
            {
                title = $"Run these {plan.Count} steps?";
                for (int i = 0; i < plan.Steps.Count; i++)
                {
                    chips.Children.Add(StepChip(i + 1, plan.Steps[i]));
                }
                if (plan.MoreSteps > 0)
                {
                    chips.Children.Add(StepChip(null, $"+{plan.MoreSteps} more"));
                }
                chips.Visibility = Visibility.Visible;
            }
            else
            {
                title = $"{plan.Steps[0]}?";
            }
            glyph = Glyph.Help;
            asking = features.Answer;
            lines.Add(asking ? "Say “yes” or “no”, or click" : "Say “yes” or “no”");
        }
        else if (s.Spelling is { Length: > 0 } spelled && s.Problem is null)
        {
            title = "Spelled so far";
            glyph = Glyph.Keyboard;
            lines.Add($"{string.Join(' ', spelled.Select(ch => ch == ' ' ? "␣" : ch.ToString()))}   ·   say “done” to finish");
        }
        else if (s.Now is { } now)
        {
            title = now.Of > 1 ? $"Step {now.Number} of {now.Of}  ·  {now.Title}" : now.Title;
            glyph = now.Status == StepStatus.Running ? Glyph.Sync : Glyph.Play;
            if (now.Of > 1)
            {
                progress.Columns = now.Of;
                for (int k = 1; k <= now.Of; k++)
                {
                    progress.Children.Add(new Border
                    {
                        Height = 4,
                        CornerRadius = new CornerRadius(2),
                        Margin = new Thickness(k == 1 ? 0 : 3, 0, 0, 0),
                        Background = k < now.Number ? p.Success : k == now.Number ? p.Accent : p.Track,
                    });
                }
                progress.Visibility = Visibility.Visible;
            }
            if (s.Next is { } next)
            {
                lines.Add(s.MoreQueued > 0 ? $"Next: {next.Title}   +{s.MoreQueued} more" : $"Next: {next.Title}");
            }
            if (s.Hint is { } hint)
            {
                lines.Add(hint.Text);
                warn |= hint.Kind is NoticeKind.Error or NoticeKind.Warning;
            }
        }
        else if (s.Result is { } r)
        {
            (glyph, glyphBrush) = r.Kind switch
            {
                ResultKind.Success => (Glyph.Check, p.Success),
                ResultKind.Failure => (Glyph.Error, p.Warning),
                ResultKind.Preview => (Glyph.View, p.Warning),
                ResultKind.Cancelled => (Glyph.Cancel, p.Secondary),
                _ => (Glyph.Info, p.Secondary),
            };
            title = r.Kind == ResultKind.Preview ? $"Preview: {r.Text}" : r.Text;
            warn |= r.Kind == ResultKind.Failure;
            if (s.Hint is { } hint)
            {
                lines.Add(hint.Text);
                warn |= hint.Kind is NoticeKind.Error or NoticeKind.Warning;
            }
        }
        else if (s.Hint is { } hint && !(hint.Kind is NoticeKind.Info or NoticeKind.Hint
            && s.Caption.Kind == CaptionKind.Idle && SameWords(hint.Text, s.IdleText)))
        {
            // (An idle notice that only repeats the idle caption, "Hold Right Shift and speak", is shown once.)
            title = hint.Text;
            (glyph, glyphBrush) = hint.Kind switch
            {
                NoticeKind.Error => (Glyph.Error, p.Warning),
                NoticeKind.Warning => (Glyph.Warning, p.Warning),
                _ => (Glyph.Info, p.Secondary),
            };
            warn |= hint.Kind is NoticeKind.Error or NoticeKind.Warning;
        }

        detailTitle.Text = title ?? "";
        detailIcon.Text = glyph ?? "";
        detailIcon.Foreground = glyphBrush;
        detailIcon.Visibility = glyph is null ? Visibility.Collapsed : Visibility.Visible;
        detailText.Text = string.Join("\n", lines);
        detailText.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        detail.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        RenderAnswers(s, asking && title is not null);
        return warn;
    }

    /// <summary>Yes and No under a question, and a bar that runs down over its answer window (<see cref="BarState.QuestionLeft"/>).</summary>
    private void RenderAnswers(BarState s, bool show)
    {
        answers.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        countdown.Visibility = show && s.QuestionHold > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        if (countdown.Visibility != Visibility.Visible)
        {
            countdownTimer.Stop();
            questionDeadline = 0;
            return;
        }
        long deadline = Environment.TickCount64 + (long)s.QuestionLeft.TotalMilliseconds;
        // Render runs many times a second (levels): only a new question, or a new hold, restarts the bar.
        if (Math.Abs(deadline - questionDeadline) > 400)
        {
            questionDeadline = deadline;
            questionHoldMs = Math.Max(1, s.QuestionHold.TotalMilliseconds);
        }
        // With animation effects off, the bar steps once a second instead of gliding.
        countdownTimer.Interval = TimeSpan.FromMilliseconds(Motion ? 50 : 1000);
        countdownTimer.Start();
        UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        double left = Math.Max(0, questionDeadline - Environment.TickCount64);
        countdownScale.ScaleX = Math.Clamp(left / questionHoldMs, 0, 1);
        int seconds = (int)Math.Ceiling(left / 1000);
        AutomationProperties.SetName(countdown, $"{seconds} seconds left to answer");
        if (left <= 0)
        {
            countdownTimer.Stop();
        }
    }

    private static bool SameWords(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('.', '…'), b.Trim().TrimEnd('.', '…'), StringComparison.OrdinalIgnoreCase);

    private Border StepChip(int? number, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (number is int n)
        {
            row.Children.Add(new Border
            {
                Width = 17,
                Height = 17,
                CornerRadius = new CornerRadius(8.5),
                Background = p.Accent,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = n.ToString(CultureInfo.InvariantCulture),
                    FontFamily = theme.Font,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = p.OnAccent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        var label = Ui.Text(theme, text, 12.5, p.ChipText, FontWeights.Medium);
        label.MaxWidth = 300;
        row.Children.Add(label);
        var chip = new Border
        {
            Child = row,
            Background = p.ChipFill,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(number is null ? 10 : 4, 3, 10, 3),
            Margin = new Thickness(0, 0, 6, 6),
        };
        AutomationProperties.SetName(chip, number is int k ? $"Step {k}: {text}" : text);
        return chip;
    }

    private void SetDots(bool on)
    {
        dots.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on == dotsOn)
        {
            return;
        }
        dotsOn = on;
        for (int i = 0; i < dots.Children.Count; i++)
        {
            var dot = (UIElement)dots.Children[i];
            if (on && Motion)
            {
                dot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(500))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromMilliseconds(160 * i),
                });
            }
            else
            {
                dot.BeginAnimation(OpacityProperty, null);
                dot.Opacity = 0.8;
            }
        }
    }

    private void Shake()
    {
        if (!Motion)
        {
            return;
        }
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(320) };
        foreach (var (ms, x) in new[] { (0, 0.0), (60, -6.0), (120, 6.0), (180, -4.0), (240, 3.0), (320, 0.0) })
        {
            a.KeyFrames.Add(new LinearDoubleKeyFrame(x, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms))));
        }
        shake.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>Sizes the capsule to its content: a short spring when motion is on, at once otherwise.</summary>
    private void Resize()
    {
        content.Width = double.NaN;
        // A direct Measure reuses each panel's last answer unless the panel itself is marked dirty, and
        // a changed caption only marks the TextBlock: mark the whole (small) tree, or the size is stale
        // and the end of the row gets cut off ("Comma").
        InvalidateTree(content);
        content.Measure(new Size(HeadMaxWidth, double.PositiveInfinity));
        var desired = content.DesiredSize;
        // +2: layout rounding can arrange a hair narrower than measured, and a wrapping line would then
        // wrap once more and lose its last word below the capsule's edge.
        double w = Math.Ceiling(desired.Width) + 2;
        double edge = capsule.BorderThickness.Left * 2;
        var size = new Size(w + Pad.Left + Pad.Right + edge, Math.Ceiling(desired.Height) + Pad.Top + Pad.Bottom + edge);
        // Lay the content out at its final width now, so text does not rewrap while the capsule moves.
        content.Width = w;
        capsule.CornerRadius = new CornerRadius(Math.Min(size.Height / 2, 24));
        if (size == target)
        {
            return;
        }
        bool first = target.Width == 0;
        target = size;
        if (first || !Motion)
        {
            capsule.BeginAnimation(WidthProperty, null);
            capsule.BeginAnimation(HeightProperty, null);
            capsule.Width = size.Width;
            capsule.Height = size.Height;
            return;
        }
        var ease = new BackEase { Amplitude = 0.2, EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(260);
        capsule.BeginAnimation(WidthProperty, new DoubleAnimation(size.Width, time) { EasingFunction = ease });
        capsule.BeginAnimation(HeightProperty, new DoubleAnimation(size.Height, time) { EasingFunction = ease });
    }

    private static void InvalidateTree(DependencyObject node)
    {
        if (node is UIElement element)
        {
            element.InvalidateMeasure();
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            InvalidateTree(VisualTreeHelper.GetChild(node, i));
        }
    }

    private string Summary(BarState s)
    {
        var parts = new List<string> { $"{s.ModeLabel} mode", s.MicLabel };
        string words = s.Caption.Kind == CaptionKind.Idle ? s.Problem ?? s.IdleText : s.Caption.Text;
        if (words.Length > 0)
        {
            parts.Add(words);
        }
        if (detail.Visibility == Visibility.Visible)
        {
            parts.Add(detailTitle.Text);
            if (detailText.Text.Length > 0)
            {
                parts.Add(detailText.Text.Replace('\n', ' '));
            }
        }
        return string.Join(". ", parts.Where(x => x.Length > 0));
    }

    private static string Tail(string text) => text.Length <= 56 ? text : "…" + text[^55..].TrimStart();

    // ---- Layout ----

    private UIElement Build()
    {
        p = Palette.For(theme);

        // Microphone with its level halo.
        halo = new Shapes.Ellipse { Width = 32, Height = 32, Fill = p.Accent, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
        haloScale = new ScaleTransform(0.85, 0.85);
        halo.RenderTransform = haloScale;
        micIcon = Ui.Icon(theme, Glyph.Mic, 13, p.Secondary);
        mic = IconButton(micIcon, "Microphone", actions.Microphone, size: 26, hoverFill: false);
        var micArea = new Grid { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        micArea.Children.Add(halo);
        micArea.Children.Add(mic);

        wave = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        waveScales = new ScaleTransform[WaveShape.Length];
        for (int i = 0; i < WaveShape.Length; i++)
        {
            waveScales[i] = new ScaleTransform(1, 0.18);
            wave.Children.Add(new Shapes.Rectangle
            {
                Width = 3,
                Height = 18,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = p.Accent,
                Margin = new Thickness(1, 0, 1, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = waveScales[i],
            });
        }
        AutomationProperties.SetName(wave, "Input level");

        caption = new TextBlock
        {
            FontFamily = theme.Font,
            FontSize = 14,
            Foreground = p.Text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 4, 1),
            TextTrimming = TextTrimming.CharacterEllipsis, // the caption gives way; the chips and buttons never do
        };

        dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 4, 0), Visibility = Visibility.Collapsed };
        for (int i = 0; i < 3; i++)
        {
            dots.Children.Add(new Shapes.Ellipse { Width = 5, Height = 5, Fill = p.Accent, Margin = new Thickness(1.5, 0, 1.5, 0), Opacity = 0.8 });
        }

        modeText = Ui.Text(theme, "", 12, p.ChipText, FontWeights.SemiBold);
        modeChip = new Button
        {
            Template = Ui.FlatTemplate(11),
            Content = new Border { Padding = new Thickness(10, 3, 10, 4), Child = modeText },
            Background = p.ChipFill,
            BorderThickness = new Thickness(0),
            Focusable = false,
            IsTabStop = false,
            Cursor = features.Mode ? Cursors.Hand : null,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        modeChip.Click += (_, _) => actions.Mode();
        ToolTipService.SetPlacement(modeChip, PlacementMode.Bottom);

        stop = PillButton(Glyph.Stop, "Stop", "Stop (or say “stop”)", p.ChipFill, p.Text, actions.Stop);
        help = IconButton(Ui.Icon(theme, Glyph.Help, 12, p.Text), "What can I say?", actions.Help);
        history = IconButton(Ui.Icon(theme, Glyph.History, 12, p.Text), "Recent: what was heard and what happened", actions.History);
        close = IconButton(Ui.Icon(theme, Glyph.Close, 11, p.Text), "Close voice control", actions.Close);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var b in new[] { stop, help, history, close })
        {
            tools.Children.Add(b);
        }

        // Left: microphone and wave. Right, from the edge in: tools, mode chip, dots. The caption fills
        // what is left and ends in "…" when it does not fit, so nothing else is ever cut off.
        var head = new DockPanel { LastChildFill = true, MaxWidth = HeadMaxWidth };
        DockPanel.SetDock(micArea, Dock.Left);
        DockPanel.SetDock(wave, Dock.Left);
        DockPanel.SetDock(tools, Dock.Right);
        DockPanel.SetDock(modeChip, Dock.Right);
        DockPanel.SetDock(dots, Dock.Right);
        head.Children.Add(micArea);
        head.Children.Add(wave);
        head.Children.Add(tools);
        head.Children.Add(modeChip);
        head.Children.Add(dots);
        head.Children.Add(caption);

        detailIcon = Ui.Icon(theme, Glyph.Info, 14, p.Accent);
        detailIcon.Margin = new Thickness(0, 1, 8, 0);
        detailIcon.VerticalAlignment = VerticalAlignment.Top;
        detailTitle = Ui.Text(theme, "", 13.5, p.Text, FontWeights.SemiBold);
        detailTitle.TextTrimming = TextTrimming.None;
        detailTitle.TextWrapping = TextWrapping.Wrap;
        var detailHead = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(detailIcon, Dock.Left);
        detailHead.Children.Add(detailIcon);
        detailHead.Children.Add(detailTitle);
        chips = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        progress = new UniformGrid { Rows = 1, Height = 4, Margin = new Thickness(0, 10, 0, 2) };
        detailText = Ui.Text(theme, "", 12.5, p.Secondary);
        detailText.TextTrimming = TextTrimming.None;
        detailText.TextWrapping = TextWrapping.Wrap;
        detailText.Margin = new Thickness(0, 6, 0, 0);
        detail = new StackPanel { Margin = new Thickness(6, 8, 0, 3), MaxWidth = ContentMaxWidth, Visibility = Visibility.Collapsed };
        detail.Children.Add(detailHead);
        detail.Children.Add(chips);
        detail.Children.Add(progress);
        detail.Children.Add(detailText);

        // A question's answers: the same as saying "yes" or "no" (FeedbackBarOptions.OnAnswer).
        var yes = PillButton(Glyph.Check, "Yes", "Yes, do it (or say “yes”)", p.Accent, p.OnAccent, () => actions.Answer(true));
        var no = PillButton(Glyph.Cancel, "No", "No, don't (or say “no”)", p.ChipFill, p.Text, () => actions.Answer(false));
        yes.Margin = new Thickness(0, 0, 8, 0);
        answers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        answers.Children.Add(yes);
        answers.Children.Add(no);
        countdownScale = new ScaleTransform(1, 1);
        countdown = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = p.Track,
            Margin = new Thickness(0, 10, 0, 1),
            Visibility = Visibility.Collapsed,
            Child = new Border
            {
                CornerRadius = new CornerRadius(1.5),
                Background = p.Accent,
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = countdownScale,
            },
        };
        detail.Children.Add(answers);
        detail.Children.Add(countdown);

        content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        content.Children.Add(head);
        content.Children.Add(detail);
        var clip = new Grid { ClipToBounds = true };
        clip.Children.Add(content);

        shake = new TranslateTransform();
        capsule = new Border
        {
            Child = clip,
            Background = p.Fill,
            BorderBrush = p.Edge,
            BorderThickness = new Thickness(theme.IsHighContrast ? 2 : 1),
            Padding = Pad,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, TopGap, 0, 0),
            RenderTransform = shake,
            SnapsToDevicePixels = true,
        };
        if (p.Shadow)
        {
            capsule.Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Direction = 270, Opacity = 0.65, Color = Colors.Black };
        }
        capsule.MouseEnter += (_, _) => SetHover(true);
        capsule.MouseLeave += (_, _) => SetHover(false);

        var root = new Grid();
        root.Children.Add(capsule);
        return root;
    }

    private void SetHover(bool on)
    {
        if (hover != on)
        {
            hover = on;
            if (last is not null)
            {
                Render(last);
            }
        }
    }

    private Button IconButton(TextBlock icon, string name, Action onClick, double size = 26, bool hoverFill = true)
    {
        var button = new Button
        {
            Template = Ui.FlatTemplate(size / 2),
            Content = icon,
            Width = size,
            Height = size,
            Focusable = false,
            IsTabStop = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(1, 0, 1, 0),
            ToolTip = name,
        };
        ToolTipService.SetPlacement(button, PlacementMode.Bottom); // the island is at the top of the screen
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => onClick();
        if (hoverFill)
        {
            Brush? before = null;
            button.MouseEnter += (_, _) => { before = button.Background; button.Background = p.Hover; };
            button.MouseLeave += (_, _) => { if (ReferenceEquals(button.Background, p.Hover)) button.Background = before ?? Brushes.Transparent; };
        }
        else
        {
            button.MouseEnter += (_, _) => button.Opacity = 0.85;
            button.MouseLeave += (_, _) => button.Opacity = 1;
        }
        return button;
    }

    /// <summary>A labelled pill (an icon and a word): Stop, Yes, No.</summary>
    private Button PillButton(string glyph, string label, string name, Brush fill, Brush fg, Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Ui.Icon(theme, glyph, 10.5, fg);
        icon.Margin = new Thickness(0, 1, 6, 0);
        row.Children.Add(icon);
        row.Children.Add(Ui.Text(theme, label, 12.5, fg, FontWeights.SemiBold));
        var button = new Button
        {
            Template = Ui.FlatTemplate(13),
            Content = row,
            Height = 26,
            Padding = new Thickness(11, 0, 13, 1),
            Focusable = false,
            IsTabStop = false,
            Background = fill,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 3, 0),
            ToolTip = name,
        };
        ToolTipService.SetPlacement(button, PlacementMode.Bottom);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => onClick();
        button.MouseEnter += (_, _) => button.Opacity = 0.85;
        button.MouseLeave += (_, _) => button.Opacity = 1;
        return button;
    }

    // ---- Window plumbing ----

    /// <summary>Top centre of the primary monitor's work area.</summary>
    private void Place()
    {
        var area = SystemParameters.WorkArea; // primary monitor, in DIPs
        Left = area.Left + (area.Width - WindowWidth) / 2;
        Top = area.Top;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = NoActivate.Apply(this);
        HwndSource.FromHwnd(hwnd)?.AddHook(WatchSettings);
    }

    private IntPtr WatchSettings(IntPtr window, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_SYSCOLORCHANGE
            || msg == Native.WM_SETTINGCHANGE && lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) is "ImmersiveColorSet" or "WindowsThemeElement")
        {
            Dispatcher.InvokeAsync(() => ThemeChanged?.Invoke());
        }
        else if (msg == Native.WM_DISPLAYCHANGE || msg == Native.WM_SETTINGCHANGE)
        {
            Dispatcher.InvokeAsync(Place); // the work area or resolution changed
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// The island's colours. It is near-black in both light and dark themes (it reads as an object on
    /// top of the screen, and gives the highest contrast); in high contrast it uses the system colours.
    /// </summary>
    private sealed record Palette(
        Brush Fill, Brush SleepFill, Brush Edge, Brush Text, Brush Secondary, Brush Accent, Brush OnAccent,
        Brush ChipFill, Brush ChipText, Brush Success, Brush Warning, Brush Track, Brush Hover, Brush Selected, bool Shadow)
    {
        public static Palette For(Theme theme) => theme.IsHighContrast
            ? new(theme.Background, theme.Background, theme.Border, theme.Text, theme.Text, theme.Accent, theme.OnAccent,
                theme.ChipBackground, theme.ChipText, theme.Text, theme.Text, theme.Border, theme.Hover, theme.Selected, false)
            : new(B(0xF20C0D10), B(0xF216181D), B(0xFF3A404C), B(0xFFEEF2F7), B(0xFFA3AEBD), B(0xFF60CDFF), B(0xFF04121C),
                B(0xFF1B2733), B(0xFFCDEEFF), B(0xFF6CCB5F), B(0xFFFFB454), B(0xFF2A2E36), B(0xFF262B33), B(0xFF33404F), true);

        private static SolidColorBrush B(uint argb)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            brush.Freeze();
            return brush;
        }
    }
}
