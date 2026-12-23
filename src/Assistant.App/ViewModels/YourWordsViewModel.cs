using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Engine;
using Assistant.App.Pretend;

namespace Assistant.App.ViewModels;

/// <summary>Your words: its four tabs, and the lists in them.</summary>
internal sealed class YourWordsViewModel : Observable
{
    private readonly PretendApp _app;
    private readonly IYourWords _lists;
    private int _tab;
    private string _newWord = "", _newSound = "";

    public YourWordsViewModel(PretendApp app, IYourWords lists)
    {
        (_app, _lists) = (app, lists);
        Add = new RelayCommand(AddNewWord);
        RemoveWord = new RelayCommand<WordRow>(w => lists.Remove(w.Item));
        AddSuggestion = new RelayCommand<Suggestion>(s =>
        {
            lists.AddAsync(new Word(s.Text, Kind: s.Kind));
            Suggestions.Remove(s);
        });
        IgnoreSuggestion = RemoveFrom.List(Suggestions);
        RemoveApp = RemoveFrom.List(Apps);
        RemoveFix = RemoveFrom.List(Fixes);
        StopLearning = RemoveFrom.List(Learning);
        RemovePhrase = RemoveFrom.List(Phrases);
        var window = Dispatcher.CurrentDispatcher;
        lists.Changed += () =>
        {
            if (window.CheckAccess()) Follow();
            else window.BeginInvoke(Follow);
        };
        Follow();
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

    public ObservableCollection<WordRow> Words { get; } = [];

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

    /// <summary>To edit a word in a window of its own.</summary>
    public EditWordViewModel EditorOf(WordRow word) => new(word.Item, _lists);

    private void Follow() => Words.Follow(_lists.Now.Words, w => w.Text, w => new WordRow(w));

    private async void AddNewWord()
    {
        var text = NewWord.Trim();
        if (text.Length == 0) return;
        // Nobody said yet what kind of word it is. "Edit" can change that.
        await _lists.AddAsync(new Word(text, NewSound.Trim(), Kind: "Other"));
        (NewWord, NewSound) = ("", "");
    }
}

/// <summary>Edit a word: works on a copy, so Cancel changes nothing.</summary>
internal sealed class EditWordViewModel : Observable
{
    private readonly Word _word;
    private readonly IYourWords _lists;
    private string _text, _sounds;

    public EditWordViewModel(Word word, IYourWords lists)
    {
        (_word, _lists) = (word, lists);
        (Title, _text, _sounds) = (word.Text, word.Text, word.Sounds);
        Kind = new Choice(WordRow.Kinds, word.Kind);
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

    public Task<string?> SaveAsync() => _lists.ChangeAsync(_word.Text, _word with { Text = Text.Trim(), Sounds = Sounds.Trim(), Kind = Kind.Selected.Name });
}
