using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Assistant.Theme;

namespace Assistant.Bar;

/// <summary>What can be pressed on the bar.</summary>
public enum BarPress
{
    /// <summary>The microphone: hands-free on or off, or awake again.</summary>
    Microphone,

    /// <summary>The button with words: <see cref="BarLook.Button"/>.</summary>
    Button,

    /// <summary>The chip: from commands to dictation and back.</summary>
    Mode,
    Help,
    History,
    Close,
}

/// <summary>Draws a <see cref="BarLook"/>. It decides nothing.</summary>
public partial class BarView : UserControl
{
    /// <summary>The design's sound level, in pixels.</summary>
    private static readonly double[] Shape = [8, 14, 22, 12, 20, 10, 6];

    private const double Lowest = 4;

    private bool _turns;

    public BarView()
    {
        InitializeComponent();
        ShowLevel(1);
        IsVisibleChanged += (_, _) => Turn();
    }

    /// <summary>What it shows now.</summary>
    public BarLook? Look { get; private set; }

    public event Action<BarPress>? Pressed;

    /// <summary>Windows' "Animation effects". The tests put something else here.</summary>
    internal static Func<bool> Moves { get; set; } = () => SystemParameters.ClientAreaAnimation;

    public void Show(BarLook look)
    {
        if (look == Look) return;
        Look = look;
        var busy = look.Sign == BarSign.Working;
        (Sign.Visibility, Ring.Visibility) = busy ? (Visibility.Hidden, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);
        if (!busy)
        {
            var (fill, icon) = Colours(look.Sign);
            Sign.SetResourceReference(BackgroundProperty, fill);
            Sign.SetResourceReference(ForegroundProperty, icon);
            Sign.SetResourceReference(Ui.IconProperty, look.Icon);
        }
        Turn();
        // Without something to do it is a picture, and not a button for screen readers.
        Sign.IsHitTestVisible = look.Press is not null;
        AutomationProperties.SetName(Sign, look.Press ?? "");
        Sign.ToolTip = look.Press;
        Say(TitleText, look.Title);
        Say(SmallText, look.Small);
        SmallText.Visibility = look.Small.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Level.Visibility = Shown(look.HasLevel);
        Does.Visibility = Shown(look.Button is not null);
        if (look.Button is { } button) Does.Content = button.Words;
        ModeButton.Content = look.Chip.ToString();
        ModeButton.Tag = look.Chip is BarChip.Dictation or BarChip.Pointing ? ChipKind.Primary : ChipKind.Neutral;
        AutomationProperties.SetName(ModeButton, look.Chip.ToString());
        AutomationProperties.SetName(this, look.Small.Length == 0 ? look.Title : $"{look.Title}. {look.Small}");

        static void Say(TextBlock text, string words)
        {
            if (text.Text == words) return;
            text.Text = words;
            // Only when it is cut off: otherwise the tip says what is there anyway.
            text.ToolTip = null;
        }
    }

    /// <summary>The pointer is over the bar, or one of its cards is open: then it has the three buttons at the right.</summary>
    public void ShowTools(bool on, bool canHelp)
    {
        Tools.Visibility = Shown(on);
        HelpButton.Visibility = Shown(canHelp);
    }

    /// <summary>What a click on the chip does, for its tip; null: nothing.</summary>
    public void ShowMode(string? tip)
    {
        ModeButton.IsHitTestVisible = tip is not null;
        ModeButton.ToolTip = tip;
        AutomationProperties.SetHelpText(ModeButton, tip ?? " ");
    }

    /// <summary>How loud it is, from 0 to 1. The design's picture is 1.</summary>
    public void ShowLevel(double loud)
    {
        var heights = new DoubleCollection(Shape.Select(h => Math.Round(Lowest + (h - Lowest) * Math.Clamp(loud, 0, 1), 1)));
        heights.Freeze();
        Level.Levels = heights;
    }

    /// <summary>Gives the lines that don't fit a tip with all of their words. Call it when the bar is laid out.</summary>
    internal void TipWhatIsCut()
    {
        foreach (var text in (TextBlock[])[TitleText, SmallText])
        {
            var whole = new FormattedText(text.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, 1).Width;
            text.ToolTip = whole > text.ActualWidth + 0.5 ? text.Text : null;
        }
    }

    // The ring turns while it is seen, and stands still when Windows shows no animations.
    private void Turn()
    {
        var turns = Ring.Visibility == Visibility.Visible && IsVisible && Moves();
        if (turns == _turns) return;
        _turns = turns;
        var ring = (RotateTransform)Turning.RenderTransform;
        if (!turns)
        {
            ring.BeginAnimation(RotateTransform.AngleProperty, null);
            return;
        }
        var round = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever };
        // It is a small ring: more pictures a second only cost.
        Timeline.SetDesiredFrameRate(round, 30);
        ring.BeginAnimation(RotateTransform.AngleProperty, round);
    }

    private static (string Fill, string Icon) Colours(BarSign sign) => sign switch
    {
        BarSign.Ready => ("Brush.State.OffSubtle", "Brush.Text.Primary"),
        BarSign.Listening => ("Brush.Primary.Base", "Brush.Primary.OnPrimary"),
        BarSign.Info => ("Brush.Tint.Info", "Brush.Status.Info"),
        BarSign.Success => ("Brush.Tint.Success", "Brush.Status.Success"),
        BarSign.Warning => ("Brush.Tint.Warning", "Brush.Status.Warning"),
        BarSign.Error => ("Brush.Tint.Error", "Brush.Status.Error"),
        _ => ("Brush.State.OffSubtle", "Brush.Text.Secondary"),
    };

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void OnSign(object sender, RoutedEventArgs e) => Pressed?.Invoke(BarPress.Microphone);

    private void OnButton(object sender, RoutedEventArgs e) => Pressed?.Invoke(BarPress.Button);

    private void OnMode(object sender, RoutedEventArgs e) => Pressed?.Invoke(BarPress.Mode);

    private void OnHelp(object sender, RoutedEventArgs e) => Pressed?.Invoke(BarPress.Help);

    private void OnHistory(object sender, RoutedEventArgs e) => Pressed?.Invoke(BarPress.History);

    private void OnClose(object sender, RoutedEventArgs e) => Pressed?.Invoke(BarPress.Close);
}
