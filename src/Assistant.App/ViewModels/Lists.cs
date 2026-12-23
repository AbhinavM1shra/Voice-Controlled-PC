using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;

namespace Assistant.App.ViewModels;

/// <summary>One thing it did, in Activity.</summary>
/// <param name="Buttons">What can still be done with it.</param>
/// <param name="Note">The words in place of the buttons.</param>
internal sealed record ActivityItem(string Title, string Help, bool IsDictation, string[] Buttons, string? Note = null);

/// <summary>A name or word it should know.</summary>
/// <param name="note">What else there is to say about it, such as "Heard wrong twice this week".</param>
internal sealed class Word(string text, string kind, string sounds = "", string? note = null) : Observable
{
    /// <summary>What a word can be.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["Name", "Place", "Work word", "Other"];

    public string Text { get; private set; } = text;

    public string Kind { get; private set; } = kind;

    /// <summary>How it is said, when that is unusual; otherwise empty.</summary>
    public string Sounds { get; private set; } = sounds;

    public string Help => string.Join(". ", ((string?[])[Kind, Sounds.Length > 0 ? $"Sounds like “{Sounds}”" : null, note]).OfType<string>());

    public void Change(string text, string kind, string sounds)
    {
        (Text, Kind, Sounds) = (text, kind, sounds);
        // Null means: everything may be different.
        Changed(null);
    }
}

/// <summary>A word it could learn, because it was corrected.</summary>
internal sealed record Suggestion(string Text, string Help, string Kind);

/// <summary>An app and the short name that opens it.</summary>
/// <param name="Color">The colour of its tile. These are the apps' own colours, so they are not in the theme.</param>
internal sealed record AppName(string Name, string Say, string Color)
{
    public string Letter => Name[..1];

    public string Help => $"Say “{Say}”";
}

/// <summary>A mistake it corrects by itself, or is still learning to.</summary>
internal sealed record Fix(string Wrong, string Right, string Help)
{
    public string Title => $"{Wrong} becomes {Right}";

    public Switch Use { get; } = new(true);
}

/// <summary>Another way to say a command, that the user said yes to.</summary>
internal sealed record Phrase(string Say, string Does)
{
    public string Title => $"“{Say}”";
}

/// <summary>A face or hand gesture that can be turned off.</summary>
internal sealed record Gesture(string Name, string Does, bool StartsOn)
{
    public Switch Use { get; } = new(StartsOn);
}

/// <summary>One thing that set-up checks.</summary>
/// <param name="icon">Its icon's key in the theme.</param>
/// <param name="isProblem">It is not possible, for example because the company blocks it.</param>
internal sealed class Check(string icon, string title, string result, bool isDone = true, bool isProblem = false)
{
    public bool IsProblem => isProblem;

    public Geometry Icon => (Geometry)Application.Current.FindResource(icon);

    public string Title => title;

    public string Result => result;

    public bool IsDone => isDone;
}

/// <summary>An app that can be chosen in set-up.</summary>
internal sealed record AppPick(AppName App, bool StartsOn)
{
    public Switch Use { get; } = new(StartsOn);
}

/// <summary>Removes an item from a list: the ✕ behind it.</summary>
internal static class RemoveFrom
{
    public static RelayCommand<T> List<T>(ObservableCollection<T> list) => new(item => list.Remove(item));
}
