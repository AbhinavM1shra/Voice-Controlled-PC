using System.Windows.Automation;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.Bar;

/// <summary>What a gesture has just done, with its picture. It is there for about a second, one at a time. A sentence stays longer (<see cref="SmallNote"/>).</summary>
public partial class GestureMessage : UserControl
{
    public GestureMessage() => InitializeComponent();

    public void Show(GestureWords words)
    {
        Picture.SetResourceReference(Icon.DataProperty, words.Icon);
        Words.Text = words.Text;
        AutomationProperties.SetName(this, words.Text);
    }
}

/// <summary>The words and the picture for what a gesture did.</summary>
public sealed record GestureWords(string Icon, string Text)
{
    /// <param name="did">The engine's names for the gesture and for what it did.</param>
    /// <param name="app">The app that has the keyboard now, when the gesture has changed that; empty: not yet known.</param>
    /// <param name="setting">"Volume is 60%", when it has changed that; empty: not yet known.</param>
    public static GestureWords? Of(GestureDid did, string app = "", string setting = "") => did.Action switch
    {
        "listen" => new("Icon.FaceSmile", "Listening"),
        "click" => new(Picture(did.Gesture), "Click"),
        "right_click" => new(Picture(did.Gesture), "Right click"),
        "double_click" => new(Picture(did.Gesture), "Double click"),
        "pointer_on" => new("Icon.FaceOpen", "Pointing is on"),
        "pointer_paused" => new("Icon.FaceOpen", "Pointing is paused"),
        "scroll_up" => new(Picture(did.Gesture), "Scrolling up"),
        "scroll_down" => new(Picture(did.Gesture), "Scrolling down"),
        "scroll_end" => new(Picture(did.Gesture), "The page doesn’t move any more"),
        "scroll_stopped" => new(Picture(did.Gesture), "Stopped. Point again to go on"),
        "next_tab" => new("Icon.Hand2", "Next tab"),
        "previous_tab" => new("Icon.Hand2", "The tab before"),
        "next_app" => new("Icon.Hand3", app.Length > 0 ? $"Next app: {app}" : "Next app"),
        "previous_app" => new("Icon.Hand3", app.Length > 0 ? $"The app before: {app}" : "The app before"),
        "task_view" => new("Icon.Hand4", "All windows"),
        "show_desktop" => new("Icon.Hand4", "The desktop"),
        "back" => new("Icon.HandSide", "Back"),
        "forward" => new("Icon.HandSide", "Forward"),
        "copy" => new("Icon.HandRock", "Copied"),
        "paste" => new("Icon.HandCall", "Pasted"),
        "page_top" => new("Icon.Hand2", "The top of the page"),
        "page_end" => new("Icon.Hand2", "The end of the page"),
        "zoom_in" => new("Icon.HandL", "Zooming in"),
        "zoom_out" => new("Icon.HandL", "Zooming out"),
        "volume_up" => new("Icon.ThumbUp", Setting(setting, "Louder")),
        "volume_down" => new("Icon.ThumbDown", Setting(setting, "Quieter")),
        "mute" => new("Icon.HandLittle", Setting(setting, "Sound")),
        "yes" => new("Icon.ThumbUp", "Yes"),
        "no" => new("Icon.ThumbDown", "No"),
        "not_enough" => new("Icon.ThumbUp", "Seen, but not used here"),
        "stop" => new("Icon.Palm", "Stop"),
        "drag_start" => new("Icon.Pinch", "Dragging"),
        "drag_end" => new("Icon.Pinch", "Dropped"),
        _ => null,
    };

    public static GestureWords Of(SmallNote note) => note.Kind switch
    {
        SmallNoteKind.NothingToClick => new("Icon.Touch", "Nothing to click here. Say “click here” to click this spot."),
        SmallNoteKind.PointerStuck or SmallNoteKind.GestureHeld => Held(note) is var (icon, title, small) ? new(icon, $"{title}. {small}.") : null!,
        _ => IsOff(note.Gesture),
    };

    /// <summary>Why a gesture did nothing, and what helps: the picture, and the bar's two lines.</summary>
    public static (string Icon, string Title, string Small) Held(SmallNote note)
    {
        if (note.Kind == SmallNoteKind.PointerStuck) return ("Icon.Touch", "The pointer is at the edge", "Look at the middle of the screen and say “recenter”");
        var (icon, name) = Known(note.Gesture);
        var (title, small) = note.HeldBy switch
        {
            "face_turned_away" => ("No click: your face was turned away", "Look at the screen with the camera, and do it again"),
            "speaking" => ("No click: you were speaking", "Do it again when you have finished"),
            "user_input" => ("No click: you just used the mouse or a key", "Wait a second, and do it again"),
            "not_calibrated" => ($"“{name}” looks like your face at rest", "Measure it again: Set up again, in Face and hands"),
            "pointer_paused" => ("No click: pointing is off", "Say “start pointing”"),
            "no_target" => ("No click: the pointer was still moving", "Hold your head still for a moment, and do it again"),
            _ => ("That gesture did nothing", "Do it again"),
        };
        return (icon, title, small);
    }

    // Its name as on the page "Change gestures", because that is where the user looks for it.
    private static GestureWords IsOff(string gesture)
    {
        var (icon, name) = Known(gesture);
        return new(icon, $"{name} is off. Turn it on in Change gestures.");
    }

    /// <summary>The picture of a gesture, by the name that "Change gestures" saves.</summary>
    public static string IconOf(string gesture) => Known(gesture).Icon;

    private static (string Icon, string Name) Known(string gesture) => gesture switch
    {
        "smile" => ("Icon.FaceSmile", "Smile"),
        "raise_eyebrows" => ("Icon.FaceBrows", "Raise your eyebrows"),
        "double_blink" => ("Icon.FaceBlink", "Blink twice"),
        "open_mouth" => ("Icon.FaceOpen", "Open your mouth"),
        "tilt" => ("Icon.FaceTilt", "Tilt your head"),
        "mouth_left" => ("Icon.FaceLeft", "Mouth to the left"),
        "mouth_right" => ("Icon.FaceRight", "Mouth to the right"),
        "thumbs_up" => ("Icon.ThumbUp", "Thumbs up"),
        "thumbs_down" => ("Icon.ThumbDown", "Thumbs down"),
        "one_finger" => ("Icon.Hand1", "One finger"),
        "two_fingers" => ("Icon.Hand2", "Two fingers"),
        "three_fingers" => ("Icon.Hand3", "Three fingers"),
        "four_fingers" => ("Icon.Hand4", "Four fingers"),
        "thumb_sideways" => ("Icon.HandSide", "Thumb to the side"),
        "rock_sign" => ("Icon.HandRock", "Rock sign"),
        "call_me" => ("Icon.HandCall", "Call me sign"),
        "little_finger" => ("Icon.HandLittle", "Little finger"),
        "thumb_and_finger" => ("Icon.HandL", "Thumb and finger"),
        _ => ("Icon.InfoFilled", "This gesture"),
    };

    // "Volume is 60%" is a sentence for the bar; here it is only the thing.
    private static string Setting(string setting, string otherwise) => setting.Length > 0 ? setting.Replace(" is ", " ", StringComparison.Ordinal) : otherwise;

    private static string Picture(string gesture) => gesture switch
    {
        "raise_eyebrows" => "Icon.FaceBrows",
        "double_blink" => "Icon.FaceBlink",
        "mouth_left" => "Icon.FaceLeft",
        "mouth_right" => "Icon.FaceRight",
        "pinch" => "Icon.Pinch",
        "dwell" => "Icon.Touch",
        _ when gesture.StartsWith("tilt", StringComparison.Ordinal) => "Icon.FaceTilt",
        _ => "Icon.Hand1",
    };
}
