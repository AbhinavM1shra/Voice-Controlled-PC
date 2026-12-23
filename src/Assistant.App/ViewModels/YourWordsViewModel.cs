using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>Your words: its four tabs, and the lists in them.</summary>
internal sealed class YourWordsViewModel : Observable
{
    private readonly IYourWords _lists;
    private int _tab;
    private string _newWord = "", _newSound = "", _whyNot = "", _copySays = "", _importSays = "";

    public YourWordsViewModel(IYourWords lists)
    {
        _lists = lists;
        Add = new RelayCommand(AddNewWord);
        RemoveWord = new RelayCommand<WordRow>(w => lists.Remove(w.Item));
        AddSuggestion = new RelayCommand<CorrectionRow>(c => lists.Learn(c.Item));
        IgnoreSuggestion = new RelayCommand<CorrectionRow>(c => lists.Forget(c.Item));
        if (!lists.IsPretend)
        {
            Import = new RelayCommand<DependencyObject>(ImportList);
            SaveCopy = new RelayCommand<DependencyObject>(SaveList);
        }
        if (!lists.IsPretend)
        {
            AddApp = new RelayCommand<DependencyObject>(from => OpenAppName(from, null));
            EditApp = new RelayCommand<Button>(from => OpenAppName(from, ((AppRow)from.DataContext).Item));
        }
        RemoveApp = new RelayCommand<AppRow>(a => lists.Remove(a.Item));
        RemoveFix = new RelayCommand<CorrectionRow>(f => lists.Undo(f.Item));
        AlwaysDoThis = lists.IsPretend ? null : new RelayCommand<CorrectionRow>(c => lists.Learn(c.Item));
        StopLearning = new RelayCommand<CorrectionRow>(c => lists.Forget(c.Item));
        RemovePhrase = new RelayCommand<PhraseRow>(p => lists.Remove(p.Item));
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

    /// <summary>What is only drawn is there, too: the switches that turn a fix off.</summary>
    public bool IsPretend => _lists.IsPretend;

    // Words

    public string NewWord
    {
        get => _newWord;
        set
        {
            if (Set(ref _newWord, value)) WhyNot = "";
        }
    }

    public string NewSound
    {
        get => _newSound;
        set
        {
            if (Set(ref _newSound, value)) WhyNot = "";
        }
    }

    /// <summary>Why the last word was not added, until something is typed.</summary>
    public string WhyNot
    {
        get => _whyNot;
        private set => Set(ref _whyNot, value);
    }

    /// <summary>What is wrong with the user's own file, for the top of the page; usually nothing.</summary>
    public string Problem => _lists.Now.Problem ?? "";

    public ICommand Add { get; }

    public ObservableCollection<WordRow> Words { get; } = [];

    public ICommand RemoveWord { get; }

    /// <summary>What was corrected once: it could become a word.</summary>
    public ObservableCollection<CorrectionRow> Suggestions { get; } = [];

    public ICommand AddSuggestion { get; }

    public ICommand IgnoreSuggestion { get; }

    /// <summary>Brings in a list from a file; null with pretend data.</summary>
    public ICommand? Import { get; }

    /// <summary>How the last list went, in place of the row's small text.</summary>
    public string ImportSays
    {
        get => _importSays;
        private set => Set(ref _importSays, value);
    }

    /// <summary>Writes the words into a file; null with pretend data.</summary>
    public ICommand? SaveCopy { get; }

    public string CopySays
    {
        get => _copySays;
        private set => Set(ref _copySays, value);
    }

    // Apps, fixes and phrases

    public ObservableCollection<AppRow> Apps { get; } = [];

    /// <summary>Above the list. In the design the short name alone opens the app.</summary>
    public string AppsHelp => IsPretend ? "Say the short name to open the app." : "Say “open” or “switch to” and the short name.";

    /// <summary>Opens the window to give an app a name; null with pretend data.</summary>
    public ICommand? AddApp { get; }

    /// <summary>The same for a name that is there, from the button in its row.</summary>
    public ICommand? EditApp { get; }

    public ICommand RemoveApp { get; }

    /// <summary>What it changes by itself.</summary>
    public ObservableCollection<CorrectionRow> Fixes { get; } = [];

    public ICommand RemoveFix { get; }

    /// <summary>What it would do from the next time on.</summary>
    public ObservableCollection<CorrectionRow> Learning { get; } = [];

    /// <summary>Learns it now; null with pretend data.</summary>
    public ICommand? AlwaysDoThis { get; }

    public ICommand StopLearning { get; }

    public ObservableCollection<PhraseRow> Phrases { get; } = [];

    public ICommand RemovePhrase { get; }

    /// <summary>To edit a word in a window of its own.</summary>
    public EditWordViewModel EditorOf(WordRow word) => new(word.Item, _lists);

    private void Follow()
    {
        Words.Follow(_lists.Now.Words, w => w.Text, w => new WordRow(w));
        Suggestions.Follow(_lists.Now.Corrections, Key, c => new CorrectionRow(c));
        Fixes.Follow(_lists.Now.Fixes, Key, c => new CorrectionRow(c));
        Learning.Follow(_lists.Now.Learning, Key, c => new CorrectionRow(c));
        Phrases.Follow(_lists.Now.Phrases, p => p.Say, p => new PhraseRow(p));
        Apps.Follow(_lists.Now.Apps, a => a.Say, a => new AppRow(a, IsPretend));
        Changed(nameof(Problem));

        static string Key(Correction c) => c.Wrong + "=" + c.Right;
    }

    private async void AddNewWord()
    {
        var text = NewWord.Trim();
        if (text.Length == 0) return;
        // Nobody said yet what kind of word it is. "Edit" can change that.
        var whyNot = await _lists.AddAsync(new Word(text, NewSound.Trim(), Kind: _lists.IsPretend ? "Other" : ""));
        if (whyNot is null) (NewWord, NewSound) = ("", "");
        WhyNot = whyNot ?? "";
    }

    private void OpenAppName(DependencyObject from, AppName? app) =>
        DialogWindow.Show(from, "app-name", new AppNameView { DataContext = new AppNameViewModel(_lists, app) }, AppNameView.Size);

    private async void ImportList(DependencyObject from)
    {
        if (Files.Open("Bring in a list", "Lists of words|*.csv;*.txt;*.hexwords|All files|*.*") is not { } path) return;
        var list = await _lists.ReadAsync(path);
        ImportSays = list.Problem ?? "";
        if (list.Problem is not null) return;
        var window = new ImportViewModel(list);
        DialogWindow.Show(from, "bring-in-a-list", new ImportView { DataContext = window }, ImportView.Size);
        if (!window.IsWanted) return;
        _lists.Add(list.New);
        ImportSays = $"{ImportViewModel.Count(list.New.Count)} added";
    }

    private async void SaveList(DependencyObject from)
    {
        if (Files.Save("Save a copy", "My words", "CSV file, for Excel|*.csv|Hex words|*.hexwords") is not { } path) return;
        var whyNot = await _lists.SaveCopyAsync(path);
        CopySays = whyNot ?? $"Saved as {Path.GetFileName(path)}";
    }
}

/// <summary>Edit a word: works on a copy, so Cancel changes nothing.</summary>
internal sealed class EditWordViewModel : Observable
{
    private readonly Word _word;
    private readonly IYourWords _lists;
    private string _text, _sounds, _whyNot = "";

    public EditWordViewModel(Word word, IYourWords lists)
    {
        (_word, _lists) = (word, lists);
        (Title, _text, _sounds) = (word.Text, word.Text, word.Sounds);
        Kind = new Choice(WordRow.Kinds, word.Kind.Length > 0 ? word.Kind : WordRow.Kinds[^1]);
    }

    /// <summary>What it is, and "Say it to test", are only drawn: nothing uses them yet.</summary>
    public bool IsPretend => _lists.IsPretend;

    public string Title { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            Changed(nameof(CanSave));
            WhyNot = "";
        }
    }

    /// <summary>With commas between them when there are several.</summary>
    public string Sounds
    {
        get => _sounds;
        set
        {
            if (Set(ref _sounds, value)) WhyNot = "";
        }
    }

    /// <summary>Why it was not saved, until something is changed.</summary>
    public string WhyNot
    {
        get => _whyNot;
        private set => Set(ref _whyNot, value);
    }

    public Choice Kind { get; }

    /// <summary>What it typed when the word was last said to test it.</summary>
    public string Result => $"It typed “{Title}”";

    /// <summary>A word can't be empty.</summary>
    public bool CanSave => Text.Trim().Length > 0;

    /// <summary>False: <see cref="WhyNot"/> says why not.</summary>
    public async Task<bool> SaveAsync()
    {
        var whyNot = await _lists.ChangeAsync(_word.Text, _word with { Text = Text.Trim(), Sounds = Sounds.Trim(), Kind = IsPretend ? Kind.Selected.Name : "" });
        WhyNot = whyNot ?? "";
        return whyNot is null;
    }
}
