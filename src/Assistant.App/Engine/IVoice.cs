using Assistant.Bar;

namespace Assistant.App.Engine;

/// <summary>How voice control is doing.</summary>
internal enum VoiceState
{
    Starting,

    /// <summary>It listens.</summary>
    Ready,

    /// <summary>It runs, but gets no sound from a microphone. It listens again by itself when there is sound.</summary>
    CantHear,

    /// <summary>It only listens for "wake up".</summary>
    Paused,

    /// <summary>It did not start.</summary>
    Failed,

    /// <summary>It ran, and has stopped with an error.</summary>
    Broken,
}

/// <summary>How it is doing at one moment.</summary>
/// <param name="TalkKey">The talk key's name: "Right Shift".</param>
/// <param name="Words">The engine's own words about it, such as why it did not start; empty when it has none.</param>
/// <param name="IsPaused">It only listens for "wake up". It can be paused and get no sound, too: then <paramref name="State"/> says that.</param>
/// <param name="IsBarShown">The status bar is on the screen.</param>
/// <param name="HandsFree">It listens without the talk key. A double tap of that key changes it, too.</param>
/// <param name="IsRestarting">It starts again with another setting, or waits until nothing is going on to do so.</param>
/// <param name="IsCameraShown">The window with the camera's picture is open. The user can close it, too.</param>
/// <param name="HasBarFailed">The status bar does not work. The rest goes on without it, and "Show the bar" tries again.</param>
/// <param name="WentBack">The last time it did not start with a new setting. Another one each time that happens.</param>
internal sealed record VoiceNow(VoiceState State, string TalkKey, string Words = "", bool IsPaused = false, bool IsBarShown = false, bool HandsFree = false, bool IsRestarting = false, WentBack? WentBack = null, bool IsCameraShown = false, bool HasBarFailed = false)
{
    /// <summary>The camera is on. Null: there is none to turn on now, because face and hands are off, or voice control isn't running.</summary>
    public bool? Camera { get; init; }

    /// <summary>The engine has started, so that it can be paused and its bar shown or hidden.</summary>
    public bool IsRunning => State is not (VoiceState.Starting or VoiceState.Failed or VoiceState.Broken);
}

/// <summary>It did not start with a new setting, and runs with the old one again.</summary>
/// <param name="To">The settings it has now.</param>
/// <param name="Why">The engine's own words.</param>
internal sealed record WentBack(VoiceSettings To, string Why);

/// <summary>The settings that change what the engine does.</summary>
/// <param name="HandsFree">Listen without the talk key.</param>
/// <param name="IgnoreOthers">Leave out other people's voices while it listens without the talk key.</param>
/// <param name="LongerRequests">Ask the language model about what the commands don't cover.</param>
/// <param name="FaceAndHands">Use the camera, with everything that --gesture turns on.</param>
/// <param name="IsBarShown">Show the status bar.</param>
internal sealed record VoiceSettings(bool HandsFree = false, bool IgnoreOthers = true, bool LongerRequests = true, bool FaceAndHands = false, bool IsBarShown = true)
{
    /// <summary>The microphone; null: Windows' default.</summary>
    public MicrophoneChoice? Microphone { get; init; }

    /// <summary>The talk key, by the engine's name for it.</summary>
    public string TalkKey { get; init; } = "RightShift";

    /// <summary>A sound when it starts listening, asks, or can't do something.</summary>
    public bool Sounds { get; init; } = true;

    /// <summary>In emails, documents and on the web: leave out "um", and follow the user when they correct themselves.</summary>
    public bool TidyDocuments { get; init; } = true;

    /// <summary>The same in code editors and terminals.</summary>
    public bool TidyEditors { get; init; }

    /// <summary>10,00,000 and not 1,000,000.</summary>
    public bool IndianNumbers { get; init; }

    /// <summary>Learn names from the user's corrections.</summary>
    public bool LearnCorrections { get; init; } = true;

    /// <summary>What is said in a text box is typed, without "dictation mode" before it.</summary>
    public bool StartsInTextBoxes { get; init; }

    /// <summary>Type by voice.</summary>
    public bool Dictation { get; init; } = true;

    /// <summary>"Start a numbered list", "bold that" and the like.</summary>
    public bool ListsByVoice { get; init; } = true;

    /// <summary>"Click this" clicks what the pointer is on. It needs no camera.</summary>
    public bool ClickThis { get; init; } = true;

    /// <summary>The head moves the pointer. This and the next two are for <see cref="FaceAndHands"/>; all three off is the same as that off.</summary>
    public bool PointWithHead { get; init; } = true;

    public bool FaceGestures { get; init; } = true;

    public bool HandGestures { get; init; } = true;

    /// <summary>The gestures that are on, by the engine's names for them, with a space between.</summary>
    public string Gestures { get; init; } = GestureList.AtFirst;

    /// <summary>Holding the pointer still with the head clicks.</summary>
    public bool ClickByHolding { get; init; }

    /// <summary>Of the pointer that the head moves: 0 to 100.</summary>
    public int Steadiness { get; init; } = 70;

    /// <summary>The camera's name; empty: the one in front.</summary>
    public string Camera { get; init; } = "";

    /// <summary>The camera goes off after 5 minutes without anybody.</summary>
    public bool CameraOffWhenAway { get; init; } = true;

    /// <summary>The camera is used, and for this.</summary>
    public (bool Face, bool Hands) CameraFor => FaceAndHands ? (PointWithHead || FaceGestures, HandGestures) : (false, false);

    public bool UsesCamera => CameraFor is not (false, false);

    /// <summary>The settings that count at once are these, and those that are only read at the start are the other's.</summary>
    public VoiceSettings StartedAs(VoiceSettings other)
    {
        var same = other with { HandsFree = HandsFree, LongerRequests = LongerRequests, IsBarShown = IsBarShown, Sounds = Sounds };
        // Only for a face or a hand that it didn't look for before it needs other models.
        if (CameraFor != other.CameraFor) return same;
        same = same with
        {
            FaceAndHands = FaceAndHands, PointWithHead = PointWithHead, FaceGestures = FaceGestures, HandGestures = HandGestures, Gestures = Gestures,
            ClickByHolding = ClickByHolding, Steadiness = Steadiness, Camera = Camera, CameraOffWhenAway = CameraOffWhenAway,
        };
        // Next to the camera's gestures "click this" is a switch; without them it is all that runs, or nothing does.
        return UsesCamera ? same with { ClickThis = ClickThis } : same;
    }

    public bool NeedsRestartFrom(VoiceSettings running) => this != StartedAs(running);
}

/// <summary>A microphone the user chose.</summary>
/// <param name="Id">Windows' own id for it.</param>
/// <param name="Name">For the user, also while it isn't connected.</param>
internal sealed record MicrophoneChoice(string Id, string Name);

/// <summary>What the microphone gave while it was tested.</summary>
internal enum MicrophoneHears
{
    /// <summary>The user, loud enough.</summary>
    You,

    /// <summary>Something, but very quiet.</summary>
    Little,

    Nothing,
}

/// <summary>What became of a sentence in practice.</summary>
internal enum HeardKind
{
    /// <summary>It was no command, or heard too unsurely.</summary>
    Nothing,

    /// <summary>It would open an app. In practice nothing is opened.</summary>
    Opens,

    /// <summary>It clicks something in our window.</summary>
    Clicks,

    ShowsNumbers,

    Types,

    Yes,

    No,

    Other,
}

/// <summary>A sentence that was heard in practice. It is only for the page that is open: never write it down.</summary>
/// <param name="What">The app, the button or the typed words.</param>
/// <param name="Did">What it does, in the words of Activity.</param>
internal sealed record Heard(string Text, HeardKind Kind, string What = "", string Did = "");

/// <summary>Who practises. Everything comes on the engine's threads, which must not be made to wait.</summary>
internal interface IPractises
{
    /// <summary>How loud the microphone is now, in dB: -60 is quiet, 0 the loudest.</summary>
    void OnLevel(double decibels);

    void OnHeard(Heard heard);

    /// <summary>The talk key was pressed or let go, or tapped twice.</summary>
    void OnKey(bool isHeld, bool handsFree);

    /// <summary>What the camera sees, a few times a second while it is on.</summary>
    /// <param name="light">How light the picture is, from 0 (black) to 1.</param>
    void OnCamera(bool face, bool hand, double light);

    /// <summary>How far measuring is (<see cref="IVoice.MeasureFace"/>), several times a second.</summary>
    void OnMeasured(FaceMeasured now) { }

    /// <summary>A gesture was made while set-up guides: what it would do, as "scroll_up".</summary>
    void OnGesture(string did) { }
}

/// <summary>What set-up measures.</summary>
internal enum FaceMeasure
{
    Nothing,

    /// <summary>Where the head points, at five dots.</summary>
    Head,

    /// <summary>How far one gesture of the face goes.</summary>
    Gesture,
}

/// <summary>Why measuring came to nothing.</summary>
internal enum FaceProblem
{
    None,
    NoFace,

    /// <summary>The head turned too little, or the gesture was too small.</summary>
    TooSmall,

    /// <summary>The gesture is off, or the camera went off.</summary>
    NotThere,
}

/// <param name="Point">Which of the five dots, from 1.</param>
/// <param name="Progress">Through this dot or this moment: 0 to 1.</param>
/// <param name="Rests">The gesture: the face should be at rest now.</param>
/// <param name="Times">The gesture: how often it has been made.</param>
/// <param name="Level">The gesture: how far it is made now, 0 to 1.</param>
internal sealed record FaceMeasured(FaceMeasure What, int Point = 1, double Progress = 0, bool Rests = true, int Times = 0, double Level = 0, bool IsDone = false, FaceProblem Problem = FaceProblem.None);

/// <summary>What "Check again" found. Each part was really used a moment ago.</summary>
/// <param name="Microphone">It gives sound.</param>
/// <param name="TalkKey">A tap of the key arrives.</param>
/// <param name="LongerRequests">The language model answers; null: longer requests are off, or see <paramref name="IsModelWanted"/>.</param>
/// <param name="Camera">What Windows says about the camera. It is not opened for this.</param>
/// <param name="CameraAnswers">The camera is on and gives pictures, or it is off.</param>
/// <param name="IsModelWanted">Longer requests are on, but the language model has not answered yet: it may still start, or not be on this PC.</param>
internal sealed record CheckResult(bool Microphone, bool TalkKey, bool? LongerRequests, Permission Camera, bool CameraAnswers = true, bool IsModelWanted = false)
{
    public bool AllAnswer => Microphone && TalkKey && LongerRequests != false && CameraAnswers;
}

/// <summary>Things to say that belong together.</summary>
internal sealed record SayGroup(string Title, IReadOnlyList<SayItem> Items);

/// <summary>Something that can be said.</summary>
/// <param name="Note">What it does, when the words don't tell; otherwise empty.</param>
internal sealed record SayItem(string Words, string Note);

/// <summary>
/// All that the windows know about voice control and can do with it. <see cref="RealVoice"/> is the engine; the pretend one
/// (<see cref="Pretend.PretendVoice"/>) is for --pretend, the pictures and the tests. Everything here returns at once: the
/// engine reads our own windows, so a window that waits for it can freeze both.
/// </summary>
internal interface IVoice
{
    VoiceNow Now { get; }

    /// <summary>"Open" and the app's name was said: the window has to show itself. Raised on any thread, which must not be made to wait.</summary>
    event Action? OpenAsked;

    /// <summary>"Quit" and the app's name was said, and then yes: the app ends, as with Quit in the icon's menu. Raised on any thread, which must not be made to wait.</summary>
    event Action? QuitAsked;

    /// <summary><see cref="Now"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    event Action? Changed;

    void Start();

    /// <summary>Stops the engine, also one that is still starting; done when it has stopped. Nothing starts after this.</summary>
    Task StopAsync();

    /// <summary>Starts again after a start that failed, or after an error.</summary>
    void TryAgain();

    /// <summary>The PC was asleep. The engine is checked, and starts again when a part of it no longer answers.</summary>
    void WokeUp();

    /// <summary>
    /// Uses each part once and says which of them answer, within half a minute. When one doesn't, the engine starts again, as after
    /// sleep. Null: voice control does not run.
    /// </summary>
    Task<CheckResult?> CheckAsync();

    /// <summary>
    /// While this is not disposed, only what stays in our own window is done, whatever is said, and <paramref name="who"/> hears
    /// about each sentence. It stays so when the engine starts again meanwhile.
    /// </summary>
    IDisposable Practise(IPractises who);

    /// <summary>Something is being said, done, typed or asked right now.</summary>
    bool IsBusy { get; }

    /// <summary>Tells something of the app's own on the status bar, when it is there. The bar has the words for each kind.</summary>
    void Tell(AppNoteKind what, string name = "", string text = "", int percent = 0);

    /// <summary>A button under something that <see cref="Tell"/> has put there. Raised on any thread.</summary>
    event Action<BarAct>? BarPressed;

    /// <summary>New versions of the app.</summary>
    IUpdates Updates { get; }

    IRemoval Removal { get; }

    /// <summary>It really does what is said. False with --no-act.</summary>
    bool Acts { get; }

    /// <summary>Types these words into the box of ours that has the keyboard. Null: not tried, as with --no-act; or whether it worked.</summary>
    Task<bool?> TryTypingAsync(string text);

    /// <summary>How many seconds two short questions to the language model take; null: it doesn't run yet, or gave no answer.</summary>
    Task<double?> TimeLongerRequestAsync();

    /// <summary>What set-up remembers and who the user is; null with pretend data.</summary>
    SetUpParts? SetUp { get; }

    /// <summary>The last lines the engine has printed, the oldest first. They hold spoken words: never write them to a file.</summary>
    IReadOnlyList<string> Lines { get; }

    /// <summary>Adds a line of the app's own to them.</summary>
    /// <param name="error">What kind it is and where in the program goes into the report, too; its words don't.</param>
    void Note(string line, Exception? error = null);

    /// <summary>True: the same as saying "go to sleep". False: the same as "wake up".</summary>
    void Pause(bool on);

    /// <summary>True: the same as saying "dictation mode". False: the same as "command mode".</summary>
    void Dictate(bool on);

    /// <summary>
    /// Runs with these settings from now on. Some of them at once; the others need a new start, which waits until nobody speaks
    /// and nothing is being done or asked. <see cref="VoiceNow"/> says when it does that, and when it had to go back.
    /// </summary>
    /// <param name="by">Where they were changed, for the log: "Home", "set-up/06-choose-features".</param>
    void Use(VoiceSettings settings, string by = "");

    /// <summary>The status bar gets the colours of the app's other windows.</summary>
    void SetAppearance(Assistant.Theme.Appearance appearance);

    /// <summary>The colours of what is drawn over other apps: the numbers, the grid, and the line around what the head points at.</summary>
    void SetOverlay(System.Windows.Media.Color line, System.Windows.Media.Color halo, System.Windows.Media.Color onLine);

    /// <summary>A card of the app's own is here, in the design's pixels, so the bar's cards open beside it; null: it is closed.</summary>
    void KeepFree(System.Windows.Rect? card);

    /// <summary>The status bar goes to the bottom of the screen, or back to the top.</summary>
    void PlaceBar(bool atBottom);

    /// <summary>What was dictated: a panel with the words, and marks for those that it was unsure about. With both off no document is read.</summary>
    /// <param name="showsEmpty">The panel is there also before anything was dictated.</param>
    void UseWords(bool panel, bool marks, bool showsEmpty);

    /// <summary>The user has closed that panel. Raised on any thread.</summary>
    event Action? PanelClosed;

    /// <summary>Shows the status bar or takes it away. Without it voice still works, and a question brings it back.</summary>
    void ShowBar(bool on);

    /// <summary>The microphones that are on now, in Windows' order; null: not known yet.</summary>
    IReadOnlyList<MicrophoneChoice>? Microphones { get; }

    /// <summary><see cref="Microphones"/> are others. Raised on any thread.</summary>
    event Action? MicrophonesChanged;

    /// <summary>The cameras that are there now, by Windows' names; null: not known yet.</summary>
    IReadOnlyList<string>? Cameras { get; }

    /// <summary><see cref="Cameras"/> are others. Raised on any thread.</summary>
    event Action? CamerasChanged;

    /// <summary>The same as "camera on" and "camera off". <see cref="VoiceNow.Camera"/> says when that is done.</summary>
    void TurnCamera(bool on);

    /// <summary>Opens or closes a small window with what the camera sees. <see cref="VoiceNow.IsCameraShown"/> says when that is done.</summary>
    void ShowCamera(bool on);

    /// <summary>
    /// The pages of set-up go through face and hands now: nothing is measured by itself, the pointer stays where it is, and gestures do nothing but come to
    /// <see cref="IPractises.OnGesture"/>. It holds over a new start of voice control, which turning the camera on needs.
    /// </summary>
    /// <param name="points">When it ends: the head moves the pointer from now on, also when "pointer off" was said before.</param>
    void GuideFace(bool on, bool points = false);

    /// <summary>Begins to measure while <see cref="GuideFace"/> is on, or stops. <see cref="IPractises.OnMeasured"/> says how it goes.</summary>
    /// <param name="gesture">The engine's name for the gesture of the face.</param>
    void MeasureFace(FaceMeasure what, string? gesture = null);

    /// <summary>
    /// Listens to how loud the microphone is, for up to 5 seconds. What is said meanwhile is not recorded, and nothing is done
    /// with it. Null: voice control does not run.
    /// </summary>
    Task<MicrophoneHears?> TestMicrophoneAsync();

    /// <summary>Everything that can be said now, as the bar's "What can I say" lists it. Empty while the engine does not run.</summary>
    IReadOnlyList<SayGroup> WhatCanISay();

    /// <summary>The user's words, corrections and phrases. They are there whether the engine runs or not.</summary>
    IYourWords YourWords { get; }

    /// <summary>What was said and done.</summary>
    IActivity Activity { get; }

    /// <summary>The app's parts on this PC.</summary>
    IParts Parts { get; }

    /// <summary>Getting, removing and moving the models.</summary>
    IModels Models { get; }

    /// <summary>Starting with Windows; null with pretend data.</summary>
    IStartUp? StartUp { get; }

    /// <summary>What Windows lets it do; null with pretend data.</summary>
    IPermissions? Permissions { get; }

    /// <summary>One zip file with the user's settings, lists and kept activity. Null: it is there; or why not.</summary>
    Task<string?> SaveCopyAsync(string to);

    /// <summary>
    /// A zip file for whoever helps with a problem: the version, what this PC can do, the settings and the last errors. It has no
    /// spoken words, and no names of people or folders. Null: it is there; or why not.
    /// </summary>
    Task<string?> SaveReportAsync(string to);

    /// <summary>Forgets all that the user has taught it, and what was said and done. The settings stay. Null: it is gone; or what is not.</summary>
    Task<string?> ForgetEverythingAsync();

    /// <summary>There is no engine: its buttons say that they don't work.</summary>
    bool IsPretend { get; }
}
