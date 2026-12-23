using System.Collections.ObjectModel;
using Assistant.App.ViewModels;

namespace Assistant.App.Pretend;

/// <summary>
/// Everything the new windows show that is made up, and the settings as they are when the app opens. In a later stage the
/// engine takes the place of this folder; the view models and pages stay as they are. Words that belong to the design
/// itself are in the pages. Nothing here is saved: a new start is a fresh start.
/// </summary>
internal sealed class PretendApp
{
    // Who and what

    public string Version => "1.2";

    public string LastCheck => "Checked today at 11:40 am";

    public string UserName => "Priya";

    public string UserId => "priya";

    public string Greeting => "Good morning";

    public string TalkKey => "Right Shift";

    public string TalkingSize => "661 MB";

    public string LongerRequestsSize => "4.2 GB";

    public string ModelsDrive => "C: drive";

    public string ModelsUsed => "4.9 GB";

    /// <summary>The download on Home, in GB.</summary>
    public (double Done, double Total) Download => (2.1, 4.2);

    // General. The drop-downs' other choices are not in the design: it only draws them closed.

    public Choice Microphone { get; } = new("Default", "Built-in", "Headset");

    public Switch HandsFree { get; } = new(false);

    public Switch IgnoreOthers { get; } = new(true);

    public Switch StartWithWindows { get; } = new(true);

    public Choice BarPosition { get; } = new("Top", "Bottom");

    public Switch Sounds { get; } = new(true);

    public string Language => "English";

    // Dictation

    public Choice Documents { get; } = new("Tidy", "Word for word");

    public Choice Editors { get; } = new(["Tidy", "Word for word"], "Word for word");

    public Choice LargeNumbers { get; } = new("1,000,000", "10,00,000");

    public Switch MarkUnsure { get; } = new(true);

    public Switch ShowPanel { get; } = new(true);

    public Switch LearnNames { get; } = new(true);

    public Switch FixRepeated { get; } = new(true);

    // Face and hands

    public Choice Camera { get; } = new("Built-in", "USB camera");

    public Switch CameraOffWhenAway { get; } = new(true);

    public Switch PointWithHead { get; } = new(true);

    public Switch FaceGestures { get; } = new(true);

    public Switch HandGestures { get; } = new(true);

    public Switch ClickByHolding { get; } = new(false);

    public Level Steadiness { get; } = new(60);

    // Features

    public Switch LongerRequests { get; } = new(true);

    public Switch FaceAndHands { get; } = new(true);

    public Choice LongerRequestsVersion { get; } = new(["2.6 GB", "Full, 4.2 GB"], "Full, 4.2 GB");

    public Switch Dictation { get; } = new(true);

    public Switch ClickThis { get; } = new(true);

    public Switch ListsByVoice { get; } = new(true);

    public Switch SmartSteps { get; } = new(true);

    // Permissions

    public Switch AnswerWithoutMouse { get; } = new(true);

    public Choice HowToAllow { get; } = new("“Allow” and the number", "Only the number");

    public Choice OtherAppsAsk { get; } = new("Ask me every time", "Never allow");

    // Activity and Privacy. How long the list is kept is one setting that both pages show.

    public Switch KeepActivity { get; } = new(true);

    public Choice DeleteAfter { get; } = new(["7 days", "30 days", "90 days"], "30 days");

    public Switch KeepCorrections { get; } = new(true);

    public Switch KeepRecordings { get; } = new(false);

    public Switch HelpTrain { get; } = new(false);

    // Updates

    public Switch UpdateByItself { get; } = new(true);

    public Choice CheckForUpdates { get; } = new("Every 6 hours", "Once a day", "Once a week");

    public Switch EarlyVersions { get; } = new(false);

    public Switch AskBigDownloads { get; } = new(true);

    // Your profile

    public Switch SignInWithWindows { get; } = new(true);

    public Switch StaySignedIn { get; } = new(true);

    public Switch Sync { get; } = new(false);

    // Lists

    public IReadOnlyList<ActivityItem> Activity { get; } =
    [
        new("Typed 17 words in Notepad", "You dictated, 3:42 pm", true, ["Copy", "Undo"]),
        new("Clicked Send in Mail", "You said “click send”, then “yes”, 3:31 pm", false, [], "Can’t be undone"),
        new("Allowed Printer Setup", "You said “allow 47”, 3:30 pm", false, [], "Can’t be undone"),
        new("Opened Word", "You said “open Word”, 3:28 pm", false, ["Close it"]),
        new("Did nothing", "It heard “open no bad” and wasn’t sure, 3:14 pm", false, ["Teach it"]),
    ];

    public ObservableCollection<Word> Words { get; } =
    [
        new("Priya", "Name"),
        new("Bengaluru", "Place", "beng a loo roo"),
        new("Karthik", "Name", note: "Heard wrong twice this week"),
        new("ThinkPad", "Work word", note: "Always written with a capital P"),
    ];

    public ObservableCollection<Suggestion> Suggestions { get; } = [new("Deepika", "You corrected this twice", "Name")];

    public ObservableCollection<AppName> Apps { get; } =
    [
        new("Outlook", "mail", "#005eb0"),
        new("Word", "Word", "#394edb"),
        new("Teams", "Teams", "#6d35e0"),
        new("Chrome", "browser", "#0b6a5b"),
    ];

    public ObservableCollection<Fix> Fixes { get; } =
    [
        new("Ramon", "Rahul", "You fixed this 3 times"),
        new("Preyavi", "Priya", "You fixed this 3 times"),
    ];

    public ObservableCollection<Fix> Learning { get; } = [new("Buddha", "B402", "You fixed this once")];

    public ObservableCollection<Phrase> Phrases { get; } =
    [
        new("Start a new numbered list", "Starts a numbered list"),
        new("Make it louder", "Turns the volume up"),
    ];

    public IReadOnlyList<Gesture> FaceSigns { get; } =
    [
        new("Smile", "Start listening", true),
        new("Raise your eyebrows", "Click", true),
        new("Blink twice", "Click", false),
        new("Open your mouth", "Pause or resume pointing", false),
        new("Tilt your head", "Scroll", false),
        new("Mouth to the left", "Right-click", false),
        new("Mouth to the right", "Double-click", false),
    ];

    public IReadOnlyList<Gesture> HandSigns { get; } =
    [
        new("Thumbs up", "Yes. Louder if nothing’s being asked", true),
        new("Thumbs down", "No. Quieter if nothing’s being asked", true),
        new("One finger", "Point up or down to scroll", true),
        new("Three fingers", "Swipe left or right to change app", true),
        new("Two fingers", "Point sideways to change tab, up or down for top or end", false),
    ];

    public IReadOnlyList<Gesture> MoreHandSigns { get; } =
    [
        new("Four fingers", "Up shows open windows, down shows the desktop", false),
        new("Thumb to the side", "Left goes back, right goes forward", false),
        new("Rock sign", "Copy", false),
        new("Call me sign", "Paste", false),
        new("Little finger", "Mute, or sound on again", false),
        new("Thumb and finger", "Open or close to zoom in Maps and Photos", false),
    ];
}
