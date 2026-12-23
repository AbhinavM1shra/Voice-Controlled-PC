using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>One thing it did, in Activity.</summary>
internal sealed class ActivityRow(ActivityLine line) : ItemRow<ActivityLine>(line)
{
    private IReadOnlyList<ActivityButton>? _buttons;

    public string Title => Item.Did;

    public string Help => Item.Help;

    /// <summary>What can still be done with it: copy a dictation. The other buttons are only drawn.</summary>
    public IReadOnlyList<ActivityButton> Buttons => _buttons ??= Item.Buttons is { } drawn ? [.. drawn.Select(b => new ActivityButton(b, null))]
        : Item.IsDictation && Item.Text.Length > 0 ? [new("Copy", new RelayCommand<UIElement>(button => Tip.Show(button, Clip.Put(Item.Text) ? "Copied" : "Another app is using the clipboard. Try again")))] : [];

    /// <summary>The words in place of the buttons.</summary>
    public string? Note => Item.Note;
}

/// <summary>A button in a row of Activity.</summary>
/// <param name="Do">Null: it doesn't work yet.</param>
internal sealed record ActivityButton(string Words, ICommand? Do);

/// <summary>A name or word it should know.</summary>
internal sealed class WordRow(Word word) : ItemRow<Word>(word)
{
    /// <summary>What a word can be.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["Name", "Place", "Work word", "Other"];

    public string Text => Item.Text;

    public string Help => string.Join(". ", ((string[])
    [
        Item.Kind,
        Item.Sounds.Length > 0 ? $"Sounds like “{Item.Sounds.Replace(", ", "”, “", StringComparison.Ordinal)}”" : "",
        Item.IsLearned ? "Learned from your corrections" : "",
        Item.Note,
    ]).Where(s => s.Length > 0));
}

/// <summary>A mistake it corrects by itself, or could learn to.</summary>
internal sealed class CorrectionRow(Correction correction) : ItemRow<Correction>(correction)
{
    public string Text => Item.Right;

    public string Title => $"{Item.Wrong} becomes {Item.Right}";

    public string Help => Item.Help;

    /// <summary>Only drawn: a fix can be removed, not turned off.</summary>
    public Switch Use { get; } = new(true);
}

/// <summary>An app and the user's short name for it.</summary>
/// <param name="isPretend">In the design the short name alone opens the app; really it takes "open" or "switch to".</param>
internal sealed class AppRow(AppName app, bool isPretend) : ItemRow<AppName>(app)
{
    public string Name => Item.Name;

    public string Letter => Item.Letter;

    public string Color => Item.Color;

    public string Help => !Item.IsInstalled ? "It is no longer on this PC" : isPretend ? Item.Help : $"Say “open {Item.Say}”";
}

/// <summary>Another way to say a command, that the user said yes to.</summary>
internal sealed class PhraseRow(Phrase phrase) : ItemRow<Phrase>(phrase)
{
    public string Title => $"“{Item.Say}”";

    public string Does => Item.Does;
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
