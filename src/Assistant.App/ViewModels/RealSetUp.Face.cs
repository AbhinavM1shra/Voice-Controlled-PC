using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>
/// Setting up face and hands, for real (design/ui-v8/face-and-hands 01 to 05 and 07). The measuring is the camera lane's own (<see cref="IVoice.MeasureFace"/>);
/// these pages only say what to do and show how it goes. Until "Finish" everything can be left, and then it is as it was before, with the camera, too.
/// </summary>
internal sealed partial class RealSetUp
{
    private const string Faces = "face-and-hands/", Choose = Faces + "01-choose-what-to-use", SitInView = Faces + "02-sit-in-view", Dots = Faces + "03-look-at-the-dots",
        FaceGesture = Faces + "04-practise-a-gesture", HandGesture = Faces + "05-practise-hands", CantDoIt = Faces + "07-if-this-pc-cant-do-it", AfterFaces = Folder + "26-ready";

    /// <summary>As it was before these pages; null: they are not open.</summary>
    private FaceBefore? _faceBefore;

    private sealed record FaceBefore(bool IsOn, bool Pointing, bool Face, bool Hands, string Camera, bool? CameraOn);

    private readonly Switch _wantsFace = new(true), _wantsPointing = new(true), _wantsHands = new(true);
    private (bool Face, bool Hand, double Light)? _faceSees;
    private FaceMeasured? _measured;
    private bool _measureAsked, _faceGivesNothing, _hasScrolled;
    private double _scrollPlace;

    /// <summary>The gestures that can be measured: what the page says, by the engine's names. The first that is on is asked for.</summary>
    private static readonly (string Id, string Title, string Does)[] Measurable =
    [
        ("raise_eyebrows", "Raise your eyebrows, then relax", "This clicks whatever is outlined."), ("smile", "Smile, then relax", "This starts listening."),
        ("open_mouth", "Open your mouth, then close it", "This pauses pointing, or goes on with it."), ("tilt", "Tilt your head, then straighten it", "This scrolls."),
        ("mouth_left", "Pull your mouth to the left, then relax", "This is a right-click."), ("mouth_right", "Pull your mouth to the right, then relax", "This is a double-click."),
    ];

    private (string Id, string Title, string Does)? Asked => Measurable.Where(m => Settings.Gestures.All.First(g => g.Id == m.Id).Use.IsOn).Select(m => ((string, string, string)?)m).FirstOrDefault();

    private static bool IsFacePage(string screen) => screen.StartsWith(Faces, StringComparison.Ordinal) && screen != CantDoIt;

    /// <summary>A page about something that was not chosen, or whose gesture is off.</summary>
    private bool IsFaceLeftOut(string screen) => screen switch
    {
        Dots => !_wantsPointing.IsOn,
        FaceGesture => !_wantsFace.IsOn || Asked is null,
        HandGesture => !_wantsHands.IsOn || !Settings.Gestures.All.First(g => g.Id == "one_finger").Use.IsOn,
        _ => false,
    };

    /// <summary>The page after or before this one; null: there is none, so this is the last.</summary>
    private string? FaceNext(string screen, bool forward = true)
    {
        string[] all = [Choose, SitInView, Dots, FaceGesture, HandGesture];
        for (var i = Array.IndexOf(all, screen) + (forward ? 1 : -1); i >= 0 && i < all.Length; i += forward ? 1 : -1) if (!IsFaceLeftOut(all[i])) return all[i];
        return null;
    }

    private string NextOrFinish(string screen) => FaceNext(screen) is null ? "Finish" : "Next";

    /// <summary>One of these pages is wanted, from the page before them or from the page Face and hands.</summary>
    private async Task<string?> BeginFaceAsync()
    {
        _pc ??= await _parts.LookAtPc();
        if (_ended) return null;
        if (_pc is { FaceAndHands.Can: false }) return CantDoIt;
        return Choose;
    }

    /// <summary>Before one of them opens for the first time.</summary>
    private void RememberFace()
    {
        if (_faceBefore is not null) return;
        _faceBefore = new FaceBefore(Settings.FaceAndHands.IsOn, Settings.PointWithHead.IsOn, Settings.FaceGestures.IsOn, Settings.HandGestures.IsOn, Settings.Camera.Selected.Id, _voice.Now.Camera);
        // Whoever has turned one of them off sees that, and may choose it again.
        var isNew = !Settings.FaceAndHands.IsOn;
        (_wantsPointing.IsOn, _wantsFace.IsOn, _wantsHands.IsOn) = isNew ? (true, true, true) : (Settings.PointWithHead.IsOn, Settings.FaceGestures.IsOn, Settings.HandGestures.IsOn);
        _voice.GuideFace(true);
    }

    /// <summary>What was chosen counts now, and the camera opens. False: nothing was chosen.</summary>
    private bool UseChosen()
    {
        if (!(_wantsFace.IsOn || _wantsPointing.IsOn || _wantsHands.IsOn))
        {
            Say("Choose at least one, or press “Not now”.");
            return false;
        }
        (Settings.PointWithHead.IsOn, Settings.FaceGestures.IsOn, Settings.HandGestures.IsOn) = (_wantsPointing.IsOn, _wantsFace.IsOn, _wantsHands.IsOn);
        Settings.FaceAndHands.IsOn = true;
        // It was on, and the camera was turned off with "camera off" or because nobody was there.
        if (_voice.Now.Camera == false) _voice.TurnCamera(true);
        return true;
    }

    /// <summary>The end of these pages, by "Finish", by "Not now", or because the window has closed.</summary>
    private void EndFace(bool isFinished)
    {
        if (_faceBefore is not { } before) return;
        _faceBefore = null;
        _voice.MeasureFace(FaceMeasure.Nothing);
        if (isFinished)
        {
            _voice.GuideFace(false, points: Settings.PointWithHead.IsOn);
            return;
        }
        _voice.GuideFace(false);
        // Only what these pages have changed. A gesture that the user can't make stays off.
        (Settings.PointWithHead.IsOn, Settings.FaceGestures.IsOn, Settings.HandGestures.IsOn, Settings.FaceAndHands.IsOn) = (before.Pointing, before.Face, before.Hands, before.IsOn);
        if (Settings.Camera.Options.FirstOrDefault(o => o.Id == before.Camera) is { } camera) Settings.Camera.Selected = camera;
        if (before is { IsOn: true, CameraOn: false }) _voice.TurnCamera(false);
    }

    /// <summary>A button at the bottom of one of these pages.</summary>
    /// <returns>The page to open; null: stay.</returns>
    private string? LeaveFace(string from, string to)
    {
        _voice.MeasureFace(FaceMeasure.Nothing);
        if (IsLeftByOther)
        {
            EndFace(isFinished: false); // "Not now"
            return to;
        }
        if (to == Current?.BackTo) return FaceNext(from, forward: false) ?? Choose;
        if (from == Choose)
        {
            if (!UseChosen()) return null;
            if (!_voice.Models.Of(ModelOf.FaceAndHands).IsHere)
            {
                // There is nothing to see with yet. It begins when it has arrived, and then the page Face and hands has "Set up again".
                _voice.Models.Get(ModelOf.FaceAndHands);
                EndFace(isFinished: true);
                return AfterFaces;
            }
        }
        if (FaceNext(from) is { } next) return next;
        EndFace(isFinished: true);
        return AfterFaces;
    }

    private void BeforeFaceOpens(string screen)
    {
        RememberFace();
        (_measured, _measureAsked) = (null, false);
        if (screen == SitInView) (_faceSees, _dark, _faceGivesNothing) = (null, 0, false);
        if (screen == HandGesture) (_scrollPlace, _hasScrolled) = (0, false);
    }

    private void AfterFaceOpened(string screen)
    {
        if (screen == SitInView) _ = Safely(WaitForFaceCameraAsync);
        // Opened from the page Face and hands: nobody has looked at this PC yet.
        if (screen == Choose && _pc is null) _ = Safely(async () =>
        {
            _pc = await _parts.LookAtPc();
            if (!_ended && CurrentScreen == Choose && _pc is { FaceAndHands.Can: false }) Show(CantDoIt);
        });
    }

    private async Task WaitForFaceCameraAsync()
    {
        await Task.Delay(LongestCamera);
        if (_ended || _faceSees is not null || CurrentScreen != SitInView) return;
        _faceGivesNothing = true;
        Changed("");
    }

    /// <summary>What the camera sees while one of these pages is open. On the window's thread.</summary>
    private void OnFaceCamera(bool face, bool hand, double light)
    {
        _dark = light < Black ? _dark + 1 : 0;
        var changes = _faceSees is not { } before || before.Face != face || before.Hand != hand || before.Light < TooDark != light < TooDark;
        _faceSees = (face, hand, light);
        // Not before there is somebody to measure: the camera may have to open first.
        if (face && !_measureAsked && _measured is null) Measure();
        if (changes) Changed("");
    }

    private void Measure()
    {
        if (CurrentScreen is not (Dots or FaceGesture)) return;
        (_measured, _measureAsked) = (null, true);
        _voice.MeasureFace(CurrentScreen == Dots ? FaceMeasure.Head : FaceMeasure.Gesture, CurrentScreen == Dots ? null : Asked?.Id);
        Changed("");
    }

    void IPractises.OnMeasured(FaceMeasured now) => _window.BeginInvoke(() =>
    {
        // One that was asked for on another page has nothing to say here.
        if (_ended || !_measureAsked || CurrentScreen != (now.What == FaceMeasure.Head ? Dots : FaceGesture)) return;
        _measured = now;
        Changed("");
    });

    void IPractises.OnGesture(string did) => _window.BeginInvoke(() =>
    {
        if (_ended || CurrentScreen != HandGesture || did is not ("scroll_up" or "scroll_down")) return;
        _hasScrolled = true;
        _scrollPlace = Math.Clamp(_scrollPlace + (did == "scroll_down" ? 0.08 : -0.08), 0, 1);
        Changed("");
    });

    /// <summary>"I can’t make this one": it is left off, and the next page opens.</summary>
    private void CantMake()
    {
        if (CurrentScreen != FaceGesture || Asked is not { } asked) return;
        // Before it is off: then the next one that is on would be the page's.
        var next = FaceNext(FaceGesture);
        _voice.MeasureFace(FaceMeasure.Nothing);
        Settings.Gestures.All.First(g => g.Id == asked.Id).Use.IsOn = false;
        if (next is null) EndFace(isFinished: true);
        Go(next ?? AfterFaces, isLeft: true);
    }

    private void Go(string screen, bool isLeft)
    {
        if (isLeft) Show(_for == SetUpFor.OnePage && screen == AfterFaces ? MainView.Home : screen);
    }

    // ---- What the pages show ---------------------------------------------------------------------------------------------

    public override Switch WantsFace => _wantsFace;

    public override Switch WantsPointing => _wantsPointing;

    public override Switch WantsHands => _wantsHands;

    public override string HandsHelp => "Thumbs up for yes, but not to anything risky. Point a finger to scroll.";

    public override Choice FaceCamera => Settings.Camera;

    public override string? FaceCameraSays => _faceSees is not null ? _dark >= 12 ? "The picture is black. Is something over the camera?" : null : _voice.Now.State switch
    {
        VoiceState.Failed or VoiceState.Broken => _voice.Now.Words,
        _ when _faceGivesNothing => "The camera gives no picture. Close other apps that use it, or press “Not now”.",
        _ => "The camera is starting. This takes a few seconds.",
    };

    public override IReadOnlyList<Line> SeenLines => _faceSees is not { } sees ? [] :
    [
        new(sees.Face ? "Face found" : "No face yet", IsWaiting: !sees.Face), new(sees.Hand ? "Hand found" : "No hand yet. Hold one up", IsWaiting: !sees.Hand),
        new(sees.Light < TooDark ? "Too dark. Turn a light on" : "Enough light", sees.Light < TooDark),
    ];

    public override string AfterCamera => NextOrFinish(SitInView);

    public override string AfterDots => NextOrFinish(Dots);

    public override string AfterFace => NextOrFinish(FaceGesture);

    private const string NoFace = "It can’t see your face. Sit in view of the camera.";

    public override int DotPoint => _measured is { IsDone: false } now ? now.Point : _measured is { Problem: FaceProblem.None } ? 0 : _measureAsked ? 1 : 0;

    public override double DotProgress => _measured is { IsDone: false } now ? now.Progress : 0;

    public override string DotSays => _measured switch
    {
        null => _measureAsked || _faceSees is { Face: true } ? "Dot 1 of 5" : _faceSees is null ? "The camera is starting. This takes a few seconds." : NoFace,
        { IsDone: false } now => $"Dot {now.Point} of 5",
        { Problem: FaceProblem.None } => "That’s all five. Your head moves the pointer when you’re finished here.",
        { Problem: FaceProblem.NoFace } => NoFace,
        { Problem: FaceProblem.TooSmall } => "It didn’t see your head turn enough. Turn it a little further to each dot.",
        _ => "The camera went off, so it couldn’t measure.",
    };

    public override bool CanMeasureAgain => _measured is { IsDone: true, Problem: not FaceProblem.None };

    public override string FaceTitle => Asked?.Title ?? base.FaceTitle;

    public override string FaceDoes => Asked?.Does ?? base.FaceDoes;

    protected override string FaceIconName => Asked is { } asked ? Assistant.Bar.GestureWords.IconOf(asked.Id) : base.FaceIconName;

    public override double FaceLevel => _measured is { IsDone: false } now ? now.Level : 0;

    public override IReadOnlyList<Line> FaceLines => _measured switch
    {
        null => [new(_faceSees is null ? "The camera is starting. This takes a few seconds." : _faceSees is { Face: false } ? NoFace : "Relax your face", IsWaiting: true)],
        { IsDone: false, Times: 0, Rests: true } => [new("Relax your face", IsWaiting: true)],
        { IsDone: false, Times: 0 } => [new("Now, as far as you can", IsWaiting: true)],
        { IsDone: false, Rests: true } => [new("First one done. Relax")],
        { IsDone: false } => [new("First one done. Once more")],
        { Problem: FaceProblem.None } => [new("Done. It knows how far you can move")],
        { Problem: FaceProblem.NoFace } => [new(NoFace, IsProblem: true)],
        { Problem: FaceProblem.TooSmall } => [new("That was too small to tell from a resting face", IsProblem: true)],
        _ => [new("The camera went off, so it couldn’t measure", IsProblem: true)],
    };

    public override double ScrollPlace => _scrollPlace;

    public override IReadOnlyList<Line> ScrollLines => _hasScrolled ? [new("It’s scrolling")] : [new(_faceSees is { Hand: true } ? "It sees your hand. Point one finger up or down" : "Hold one hand up, in view of the camera", IsWaiting: true)];

    public override string CantFollow => _pc is { FaceAndHands.WhyNot: { Length: > 0 } why } ? why : base.CantFollow;
}
