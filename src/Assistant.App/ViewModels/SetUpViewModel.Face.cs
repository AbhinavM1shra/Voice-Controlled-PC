using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Assistant.App.ViewModels;

/// <summary>What the pages about face and hands show: with the design's pretend data here, and for real in <see cref="RealSetUp"/>.</summary>
internal partial class SetUpViewModel
{
    // 01: what to use

    public virtual Switch WantsFace => App.FaceGestures;

    public virtual Switch WantsPointing => App.PointWithHead;

    public virtual Switch WantsHands => App.HandGestures;

    public virtual string HandsHelp => "Thumbs up for yes. Point a finger to scroll.";

    public virtual Choice FaceCamera { get; } = new(["Built-in camera"]);

    // 02: can it see you?

    /// <summary>Until there is a picture; null: there is one.</summary>
    public virtual string? FaceCameraSays => null;

    public virtual IReadOnlyList<Line> SeenLines { get; } = [new("Face found"), new("Hand found"), new("Enough light")];

    /// <summary>The words of the button that leaves the page: the last of them is "Finish".</summary>
    public virtual string AfterCamera => "Next";

    public virtual string AfterDots => "Next";

    public virtual string AfterFace => "Next";

    // 03: the five dots

    /// <summary>Which dot, from 1; 0: none.</summary>
    public virtual int DotPoint => 1;

    public virtual double DotProgress => 0.6;

    public virtual string DotSays => "Dot 1 of 5";

    /// <summary>It came to nothing, on this page or the next.</summary>
    public virtual bool CanMeasureAgain => false;

    public ICommand? MeasureAgain { get; protected init; }

    // 04: one gesture of the face

    public virtual string FaceTitle => "Raise your eyebrows, then relax";

    public virtual string FaceDoes => "This clicks whatever is outlined.";

    public Geometry FaceIcon => (Geometry)Application.Current.FindResource(FaceIconName);

    protected virtual string FaceIconName => "Icon.FaceBrows";

    public virtual double FaceLevel => 0.645;

    public virtual IReadOnlyList<Line> FaceLines { get; } = [new("First one done. Once more")];

    public ICommand? CantMakeIt { get; protected init; }

    // 05: one of the hands

    /// <summary>How far down the page is that scrolls: 0 to 1.</summary>
    public virtual double ScrollPlace => 0.42;

    public virtual IReadOnlyList<Line> ScrollLines { get; } = [new("It’s scrolling")];

    // 07: not on this PC

    public virtual string CantFollow => "It needs a graphics or AI chip that this PC doesn’t have.";
}
