using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Assistant.Theme;

/// <summary>"Say this": the words to say out loud, in a large coloured box. Long words are a little smaller.</summary>
public sealed class SayThis : Control
{
    public static readonly DependencyProperty WordsProperty = DependencyProperty.Register(nameof(Words), typeof(string), typeof(SayThis), new PropertyMetadata(""));

    public static readonly DependencyProperty IsLongProperty = DependencyProperty.Register(nameof(IsLong), typeof(bool), typeof(SayThis), new PropertyMetadata(false));

    public string Words
    {
        get => (string)GetValue(WordsProperty);
        set => SetValue(WordsProperty, value);
    }

    public bool IsLong
    {
        get => (bool)GetValue(IsLongProperty);
        set => SetValue(IsLongProperty, value);
    }
}

/// <summary>A large picture of the talk key.</summary>
public sealed class BigKey : ContentControl;

/// <summary>A green tick and what went well, or a red sign and what did not.</summary>
public sealed class DoneLine : Control
{
    public static readonly DependencyProperty IsProblemProperty = DependencyProperty.Register(nameof(IsProblem), typeof(bool), typeof(DoneLine), new PropertyMetadata(false));

    public bool IsProblem
    {
        get => (bool)GetValue(IsProblemProperty);
        set => SetValue(IsProblemProperty, value);
    }

    public static readonly DependencyProperty IsWaitingProperty = DependencyProperty.Register(nameof(IsWaiting), typeof(bool), typeof(DoneLine), new PropertyMetadata(false));

    /// <summary>Neither done nor a problem: it isn't there yet.</summary>
    public bool IsWaiting
    {
        get => (bool)GetValue(IsWaitingProperty);
        set => SetValue(IsWaitingProperty, value);
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(DoneLine), new PropertyMetadata(""));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}

/// <summary>One of a few things to do, with its number.</summary>
public sealed class NumberedLine : Control
{
    public static readonly DependencyProperty NumberProperty = DependencyProperty.Register(nameof(Number), typeof(string), typeof(NumberedLine), new PropertyMetadata(""));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(NumberedLine), new PropertyMetadata(""));

    public string Number
    {
        get => (string)GetValue(NumberProperty);
        set => SetValue(NumberProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}

/// <summary>Looks like a choice card, but it can't be chosen: a feature that this PC can't run, and why.</summary>
public sealed class LockedCard : Control
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(LockedCard), new PropertyMetadata(""));

    public static readonly DependencyProperty HelpProperty = DependencyProperty.Register(nameof(Help), typeof(string), typeof(LockedCard), new PropertyMetadata(""));

    public static readonly DependencyProperty NoteProperty = DependencyProperty.Register(nameof(Note), typeof(string), typeof(LockedCard), new PropertyMetadata(""));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Help
    {
        get => (string)GetValue(HelpProperty);
        set => SetValue(HelpProperty, value);
    }

    public string Note
    {
        get => (string)GetValue(NoteProperty);
        set => SetValue(NoteProperty, value);
    }
}

/// <summary>One thing that is checked: its icon, name and result, and a green tick when it is done or a red sign when it is not possible.</summary>
public sealed class CheckRow : Control
{
    public static readonly DependencyProperty IsProblemProperty = DependencyProperty.Register(nameof(IsProblem), typeof(bool), typeof(CheckRow), new PropertyMetadata(false));

    public bool IsProblem
    {
        get => (bool)GetValue(IsProblemProperty);
        set => SetValue(IsProblemProperty, value);
    }

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(CheckRow));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(CheckRow), new PropertyMetadata(""));

    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(nameof(Result), typeof(string), typeof(CheckRow), new PropertyMetadata(""));

    public static readonly DependencyProperty IsDoneProperty = DependencyProperty.Register(nameof(IsDone), typeof(bool), typeof(CheckRow), new PropertyMetadata(false));

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Result
    {
        get => (string)GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    public bool IsDone
    {
        get => (bool)GetValue(IsDoneProperty);
        set => SetValue(IsDoneProperty, value);
    }
}

/// <summary>A face or hand gesture and what it does.</summary>
public sealed class GestureCard : Control
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(GestureCard));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(GestureCard), new PropertyMetadata(""));

    public static readonly DependencyProperty DoesProperty = DependencyProperty.Register(nameof(Does), typeof(string), typeof(GestureCard), new PropertyMetadata(""));

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Does
    {
        get => (string)GetValue(DoesProperty);
        set => SetValue(DoesProperty, value);
    }
}

public enum BarState
{
    Listening,
    Done,
    NotHeard,
}

/// <summary>
/// The status bar as it is drawn in the practice screens. It is a picture inside the page: the real one is a window of its
/// own, and gets this look in a later stage.
/// </summary>
public sealed class BarPicture : Control
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State), typeof(BarState), typeof(BarPicture));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(BarPicture), new PropertyMetadata(""));

    public static readonly DependencyProperty HelpProperty = DependencyProperty.Register(nameof(Help), typeof(string), typeof(BarPicture), new PropertyMetadata(""));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(string), typeof(BarPicture), new PropertyMetadata(""));

    public BarState State
    {
        get => (BarState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Help
    {
        get => (string)GetValue(HelpProperty);
        set => SetValue(HelpProperty, value);
    }

    /// <summary>The word in the chip at the right, such as "Commands".</summary>
    public string Mode
    {
        get => (string)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }
}

/// <summary>What the camera test shows: a face in an outline, and a hand. A drawing, never a camera picture.</summary>
public sealed class CameraPicture : Control;

/// <summary>A gesture to copy: its icon, large, in a circle.</summary>
public sealed class GesturePicture : Control
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(GesturePicture));

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }
}

/// <summary>
/// The user's screen, small: which of the five dots is the one to look at, and how full its ring is. The dots themselves are in the corners of the real
/// screen, because the head has to turn that far.
/// </summary>
public sealed class DotMap : FrameworkElement
{
    public static readonly DependencyProperty PointProperty = Register(nameof(Point), 1), ProgressProperty = Register(nameof(Progress), 0.0);

    public static readonly DependencyProperty BackProperty = Register<Brush?>(nameof(Back), null), EdgeProperty = Register<Brush?>(nameof(Edge), null),
        QuietProperty = Register<Brush?>(nameof(Quiet), null), NowProperty = Register<Brush?>(nameof(Now), null);

    /// <summary>1 is the middle, and then the corners from the top left, clockwise. 0: none.</summary>
    public int Point { get => (int)GetValue(PointProperty); set => SetValue(PointProperty, value); }

    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public Brush? Back { get => (Brush?)GetValue(BackProperty); set => SetValue(BackProperty, value); }

    public Brush? Edge { get => (Brush?)GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }

    public Brush? Quiet { get => (Brush?)GetValue(QuietProperty); set => SetValue(QuietProperty, value); }

    public Brush? Now { get => (Brush?)GetValue(NowProperty); set => SetValue(NowProperty, value); }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, System.Windows.Automation.Peers.AutomationControlType.Image);

    protected override void OnRender(DrawingContext dc)
    {
        const double fromEdge = 40, dot = 16, ring = 34;
        var (w, h) = (ActualWidth, ActualHeight);
        dc.DrawRoundedRectangle(Back, new Pen(Edge, 1), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)), 16, 16);
        Point[] places = [new(w / 2, h / 2), new(fromEdge, fromEdge), new(w - fromEdge, fromEdge), new(w - fromEdge, h - fromEdge), new(fromEdge, h - fromEdge)];
        for (var i = 0; i < places.Length; i++)
        {
            var isNow = i == Point - 1;
            // The one in the middle is only there while it is wanted.
            if (i > 0 || isNow) dc.DrawEllipse(isNow ? Now : Quiet, null, places[i], dot, dot);
            if (!isNow || Progress <= 0) continue;
            var pen = new Pen(Now, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (Progress >= 0.999)
            {
                dc.DrawEllipse(null, pen, places[i], ring, ring);
                continue;
            }
            var angle = 2 * Math.PI * Progress;
            var arc = new StreamGeometry();
            using (var draw = arc.Open())
            {
                draw.BeginFigure(places[i] + new Vector(0, -ring), isFilled: false, isClosed: false);
                draw.ArcTo(places[i] + new Vector(ring * Math.Sin(angle), -ring * Math.Cos(angle)), new Size(ring, ring), 0, Progress > 0.5, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, pen, arc);
        }
    }

    private static DependencyProperty Register<T>(string name, T start) =>
        DependencyProperty.Register(name, typeof(T), typeof(DotMap), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));
}

/// <summary>A page of text as grey lines, with a scroll bar: to try scrolling with.</summary>
public sealed class PageSketch : FrameworkElement
{
    public static readonly DependencyProperty PlaceProperty = Register(nameof(Place), 0.0);

    public static readonly DependencyProperty BackProperty = Register<Brush?>(nameof(Back), null), InkProperty = Register<Brush?>(nameof(Ink), null), BarProperty = Register<Brush?>(nameof(Bar), null);

    private static readonly double[] Lines = [420, 380, 440, 300, 400, 360, 410, 330, 430, 390, 350, 440, 310, 400, 370, 420];

    /// <summary>How far down it is: 0 is the top, 1 the end.</summary>
    public double Place { get => (double)GetValue(PlaceProperty); set => SetValue(PlaceProperty, value); }

    public Brush? Back { get => (Brush?)GetValue(BackProperty); set => SetValue(BackProperty, value); }

    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    public Brush? Bar { get => (Brush?)GetValue(BarProperty); set => SetValue(BarProperty, value); }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, System.Windows.Automation.Peers.AutomationControlType.Image);

    protected override void OnRender(DrawingContext dc)
    {
        const double around = 24, thick = 10, step = 24, bar = 48;
        var (w, h, place) = (ActualWidth, ActualHeight, Math.Clamp(Place, 0, 1));
        var all = new RectangleGeometry(new Rect(0, 0, w, h), 12, 12);
        dc.PushClip(all);
        dc.DrawGeometry(Back, null, all);
        var down = place * Math.Max(0, 20 + Lines.Length * step - h);
        for (var i = 0; i < Lines.Length; i++) dc.DrawRoundedRectangle(Ink, null, new Rect(around, 20 + i * step - down, Math.Min(Lines[i], Math.Max(0, w - 3 * around)), thick), thick / 2, thick / 2);
        dc.DrawRoundedRectangle(Bar, null, new Rect(w - 16, 8 + place * Math.Max(0, h - 16 - bar), 6, bar), 3, 3);
        dc.Pop();
    }

    private static DependencyProperty Register<T>(string name, T start) =>
        DependencyProperty.Register(name, typeof(T), typeof(PageSketch), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));
}

/// <summary>The bars of a sound level: rounded, next to each other, in the middle of the height.</summary>
public sealed class SoundBars : FrameworkElement
{
    public static readonly DependencyProperty LevelsProperty = DependencyProperty.Register(
        nameof(Levels), typeof(DoubleCollection), typeof(SoundBars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BarWidthProperty = DependencyProperty.Register(
        nameof(BarWidth), typeof(double), typeof(SoundBars), new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(SoundBars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The height of each bar, in pixels.</summary>
    public DoubleCollection? Levels
    {
        get => (DoubleCollection?)GetValue(LevelsProperty);
        set => SetValue(LevelsProperty, value);
    }

    /// <summary>The width of a bar, and of the gap between two.</summary>
    public double BarWidth
    {
        get => (double)GetValue(BarWidthProperty);
        set => SetValue(BarWidthProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override Size MeasureOverride(Size available) => Levels is not { Count: > 0 } levels ? default : new Size((levels.Count * 2 - 1) * BarWidth, levels.Max());

    protected override void OnRender(DrawingContext dc)
    {
        if (Levels is null) return;
        for (var i = 0; i < Levels.Count; i++)
            dc.DrawRoundedRectangle(Fill, null, new Rect(i * 2 * BarWidth, (ActualHeight - Levels[i]) / 2, BarWidth, Levels[i]), BarWidth / 2, BarWidth / 2);
    }
}
