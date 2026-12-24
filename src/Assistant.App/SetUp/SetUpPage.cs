using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.App.SetUp;

/// <summary>
/// One page of set-up: what is in the middle of the window, and where the buttons at the bottom go. The files are named
/// like the design's: SetUp/02-sign-in.xaml is design/ui-v8/set-up/02-sign-in.
/// </summary>
public class SetUpPage : ContentControl
{
    public static readonly DependencyProperty StepProperty = Register<int>(nameof(Step), -1);
    public static readonly DependencyProperty PictureProperty = Register<object?>(nameof(Picture), null);
    public static readonly DependencyProperty HeadingProperty = Register(nameof(Heading), "");
    public static readonly DependencyProperty SubheadingProperty = Register(nameof(Subheading), "");
    public static readonly DependencyProperty RemarkProperty = Register(nameof(Remark), "");
    public static readonly DependencyProperty BackToProperty = Register<string?>(nameof(BackTo), null);
    public static readonly DependencyProperty OtherProperty = Register<string?>(nameof(Other), null);
    public static readonly DependencyProperty OtherToProperty = Register<string?>(nameof(OtherTo), null);
    public static readonly DependencyProperty MainProperty = Register<string?>(nameof(Main), null);
    public static readonly DependencyProperty MainToProperty = Register<string?>(nameof(MainTo), null);

    /// <summary>Where the step bar stands, from 0. With -1 there is no step bar, and the page is in the middle of the window.</summary>
    public int Step
    {
        get => (int)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    /// <summary>It belongs to setting up face and hands, which has steps of its own.</summary>
    public bool IsFace { get; set; }

    /// <summary>Something above the heading, such as a large icon.</summary>
    public object? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public string Heading
    {
        get => (string)GetValue(HeadingProperty);
        set => SetValue(HeadingProperty, value);
    }

    public string Subheading
    {
        get => (string)GetValue(SubheadingProperty);
        set => SetValue(SubheadingProperty, value);
    }

    /// <summary>The quiet line under everything else.</summary>
    public string Remark
    {
        get => (string)GetValue(RemarkProperty);
        set => SetValue(RemarkProperty, value);
    }

    /// <summary>The screen that "Back" opens. Without it there is no such button.</summary>
    public string? BackTo
    {
        get => (string?)GetValue(BackToProperty);
        set => SetValue(BackToProperty, value);
    }

    /// <summary>The words of the grey button at the right, such as "Skip".</summary>
    public string? Other
    {
        get => (string?)GetValue(OtherProperty);
        set => SetValue(OtherProperty, value);
    }

    public string? OtherTo
    {
        get => (string?)GetValue(OtherToProperty);
        set => SetValue(OtherToProperty, value);
    }

    /// <summary>The words of the coloured button, such as "Next".</summary>
    public string? Main
    {
        get => (string?)GetValue(MainProperty);
        set => SetValue(MainProperty, value);
    }

    /// <summary>The screen it opens; empty when that is for a later stage.</summary>
    public string? MainTo
    {
        get => (string?)GetValue(MainToProperty);
        set => SetValue(MainToProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Pane);

    /// <summary>The page opens this screen by itself...</summary>
    public string? MovesOnTo { get; set; }

    /// <summary>...after so many seconds.</summary>
    public double MovesOnAfter { get; set; }

    private static DependencyProperty Register<T>(string name, T start) => DependencyProperty.Register(name, typeof(T), typeof(SetUpPage), new PropertyMetadata(start));
}
