using System.Collections.ObjectModel;
using System.Windows.Input;
using Assistant.App.Pretend;

namespace Assistant.App.ViewModels;

/// <summary>Your words: its four tabs, and the lists in them.</summary>
internal sealed class YourWordsViewModel : Observable
{
    private readonly PretendApp _app;
    private int _tab;
    private string _newWord = "", _newSound = "";

    public YourWordsViewModel(PretendApp app)
    {
        _app = app;
        Add = new RelayCommand(AddNewWord);
        RemoveWord = RemoveFrom.List(Words);
        AddSuggestion = new RelayCommand<Suggestion>(s =>
        {
            AddWord(new Word(s.Text, s.Kind));
            Suggestions.Remove(s);
        });
        IgnoreSuggestion = RemoveFrom.List(Suggestions);
        RemoveApp = RemoveFrom.List(Apps);
        RemoveFix = RemoveFrom.List(Fixes);
        StopLearning = RemoveFrom.List(Learning);
        RemovePhrase = RemoveFrom.List(Phrases);
    }

    /// <summary>The tabs' file names in design/ui-v8, in their order.</summary>
    public static IReadOnlyList<string> Screens { get; } =
        ["settings/06-your-words", "settings/12-your-words-apps", "settings/13-your-words-fixes", "settings/14-your-words-my-phrases"];

    /// <summary>The open tab.</summary>
    public int Tab
    {
        get => _tab;
        set => Set(ref _tab, value);
    }

    // Words

    public string NewWord
    {
        get => _newWord;
        set => Set(ref _newWord, value);
    }

    public string NewSound
    {
        get => _newSound;
        set => Set(ref _newSound, value);
    }

    public ICommand Add { get; }

    public ObservableCollection<Word> Words => _app.Words;

    public ICommand RemoveWord { get; }

    public ObservableCollection<Suggestion> Suggestions => _app.Suggestions;

    public ICommand AddSuggestion { get; }

    public ICommand IgnoreSuggestion { get; }

    // Apps, fixes and phrases

    public ObservableCollection<AppName> Apps => _app.Apps;

    public ICommand RemoveApp { get; }

    public ObservableCollection<Fix> Fixes => _app.Fixes;

    public ICommand RemoveFix { get; }

    public ObservableCollection<Fix> Learning => _app.Learning;

    public ICommand StopLearning { get; }

    public ObservableCollection<Phrase> Phrases => _app.Phrases;

    public ICommand RemovePhrase { get; }

    private void AddNewWord()
    {
        var text = NewWord.Trim();
        if (text.Length == 0) return;
        // Nobody said yet what kind of word it is. "Edit" can change that.
        AddWord(new Word(text, "Other", NewSound.Trim()));
        (NewWord, NewSound) = ("", "");
    }

    // At the top, where it is seen. A word that is already there comes back up and is not there twice.
    private void AddWord(Word word)
    {
        if (Words.FirstOrDefault(w => w.Text.Equals(word.Text, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            if (word.Sounds.Length > 0) same.Change(same.Text, same.Kind, word.Sounds);
            Words.Move(Words.IndexOf(same), 0);
        }
        else Words.Insert(0, word);
    }
}

/// <summary>Edit a word: works on a copy, so Cancel changes nothing.</summary>
internal sealed class EditWordViewModel : Observable
{
    private readonly Word _word;
    private string _text, _sounds;

    public EditWordViewModel(Word word)
    {
        _word = word;
        (Title, _text, _sounds) = (word.Text, word.Text, word.Sounds);
        Kind = new Choice(Word.Kinds, word.Kind);
    }

    public string Title { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value)) Changed(nameof(CanSave));
        }
    }

    public string Sounds
    {
        get => _sounds;
        set => Set(ref _sounds, value);
    }

    public Choice Kind { get; }

    /// <summary>What it typed when the word was last said to test it.</summary>
    public string Result => $"It typed “{Title}”";

    /// <summary>A word can't be empty.</summary>
    public bool CanSave => Text.Trim().Length > 0;

    public void Save() => _word.Change(Text.Trim(), Kind.Selected.Name, Sounds.Trim());
}
