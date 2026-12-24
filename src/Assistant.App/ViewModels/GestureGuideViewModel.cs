using System.Windows;
using System.Windows.Input;
using Assistant.App.Dialogs;
using Assistant.Theme;

namespace Assistant.App.ViewModels;

/// <summary>
/// The gesture guide. It has no list of its own: the gestures, their words and whether each is on are those of "Change gestures"
/// (<see cref="GestureSwitches"/>), and it changes with them.
/// </summary>
internal sealed class GestureGuideViewModel : Observable
{
    private readonly ConnectedSettings _settings;
    private readonly bool _isReal;

    /// <param name="isReal">With the pretend data it is the design's picture: the six and the rest.</param>
    public GestureGuideViewModel(ConnectedSettings settings, bool isReal)
    {
        (_settings, _isReal) = (settings, isReal);
        Change = new RelayCommand<DependencyObject>(from => DialogWindow.Show(from, "settings/16-change-gestures", new GesturesView { DataContext = new GesturesViewModel(settings.Gestures) }));
        foreach (var each in (Switch[])[settings.FaceAndHands, settings.FaceGestures, settings.HandGestures, .. settings.Gestures.All.Select(g => g.Use)]) each.PropertyChanged += (_, _) => Changed("");
    }

    public ICommand Change { get; }

    private GestureSwitches All => _settings.Gestures;

    /// <summary>It does something when it is made: its own switch is on, and so are the two above it.</summary>
    private bool IsOn(Gesture gesture) => gesture.Use.IsOn && (!_isReal || _settings.FaceAndHands.IsOn && (All.Face.Contains(gesture) ? _settings.FaceGestures.IsOn : _settings.HandGestures.IsOn));

    public IReadOnlyList<Gesture> On => [.. All.All.Where(IsOn)];

    public IReadOnlyList<Gesture> Off => [.. All.All.Where(g => !IsOn(g))];

    /// <summary>Why more of them are off than "Change gestures" says; empty: nothing to say.</summary>
    public string Message => !_isReal ? "" : !_settings.FaceAndHands.IsOn ? "Face and hands is off, so none of them does anything now. You can turn it on in Features."
        : (_settings.FaceGestures.IsOn, _settings.HandGestures.IsOn) switch
        {
            (false, false) => "Face gestures and hand gestures are both off. You can turn them on on the page Face and hands.",
            (false, _) => "Face gestures are off. You can turn them on on the page Face and hands.",
            (_, false) => "Hand gestures are off. You can turn them on on the page Face and hands.",
            _ => "",
        };

    /// <summary>The six that are on at first, or what the user has made of them.</summary>
    public string? OnTitle => On.Count == 0 ? null : All.All.Where(IsOn).SequenceEqual(All.All.Where(g => g.StartsOn)) ? "Start with these six" : "These are on";

    public string? OffTitle => Off.Count == 0 ? null : "Turn these on when you’re ready";

    /// <summary>The hands don't wait while the user speaks: a thumbs up can answer, and an open hand can stop.</summary>
    public string Foot => _isReal ? "Gestures wait while you type or use the mouse, and those of the face while you speak, so everyday movements won’t set them off."
        : "Gestures wait while you speak, type or use the mouse, so everyday movements won’t set them off.";
}
