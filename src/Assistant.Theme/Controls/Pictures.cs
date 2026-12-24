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
