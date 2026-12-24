using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.Theme;

namespace Assistant.Bar;

/// <summary>Which dictations are on the panel.</summary>
internal enum PanelFilter
{
    /// <summary>The last few.</summary>
    Recent,

    All,

    /// <summary>Those with a word that it was unsure about.</summary>
    Unsure,
}

/// <summary>What the user wants with the chosen word.</summary>
internal enum WordAct
{
    Fix,
    Remove,
    Right,
}

/// <summary>The panel with what was dictated. Nothing in it can have the keyboard.</summary>
public partial class WordsCard : UserControl
{
    /// <summary>So many are "Recent".</summary>
    internal const int Few = 5;

    private readonly RadioButton[] _filters;
    private PanelFacts _facts = new([], true, true);
    private PanelFilter _filter;
    private (int Id, int Index)? _chosen;
    private string _told = "";

    public WordsCard()
    {
        InitializeComponent();
        _filters = [Choice("Recent", PanelFilter.Recent), Choice("All", PanelFilter.All), Choice("Unsure only", PanelFilter.Unsure)];
        List.Make = item => item is PanelText text ? Row(text, isLast: ReferenceEquals(text, List.Items[^1])) : (UIElement)item;
        foreach (var filter in _filters) Filter.Items.Add(filter);
        _filters[0].IsChecked = true;
        Key.Children.Add(new WordView("Unsure", Unsure.Yes, isOnly: true));
        Key.Children.Add(new WordView("Very unsure", Unsure.Very, isOnly: true));

        RadioButton Choice(string name, PanelFilter filter)
        {
            var button = new RadioButton { Content = name, Focusable = false, GroupName = "" };
            button.SetResourceReference(StyleProperty, "ChoiceButton");
            button.Checked += (_, _) =>
            {
                _filter = filter;
                List.Scroll?.ScrollToTop();
                Fill();
            };
            return button;
        }
    }

    public event Action? CloseAsked;

    internal event Action<int, int, WordAct>? Asked;

    /// <summary>Its top, to drag it with.</summary>
    internal FrameworkElement Handle => Head;

    internal (int Id, int Index)? Chosen => _chosen;

    /// <summary>The list may be this high; a longer one scrolls.</summary>
    internal double Room
    {
        set => List.MaxHeight = Math.Max(80, value);
    }

    internal void Show(PanelFacts facts)
    {
        if (ReferenceEquals(facts, _facts)) return;
        _facts = facts;
        // Without marks nothing is unsure.
        _filters[2].Visibility = facts.Marks ? Visibility.Visible : Visibility.Collapsed;
        if (!facts.Marks && _filter == PanelFilter.Unsure) _filters[0].IsChecked = true;
        Key.Visibility = facts.Marks ? Visibility.Visible : Visibility.Collapsed;
        Fill();
    }

    /// <summary>A word was clicked, or (null) none is chosen any more.</summary>
    internal void Choose(int id, int index) => Choose((id, index));

    private void Choose((int, int)? word)
    {
        (_chosen, _told) = (word, "");
        Fill();
        ChosenChanged?.Invoke();
    }

    /// <summary>Another word is chosen now, or none.</summary>
    internal event Action? ChosenChanged;

    /// <summary>What became of what was asked for the chosen word.</summary>
    internal void Tell(int id, int index, PanelAnswer answer)
    {
        if (_chosen != (id, index)) return;
        if (answer == PanelAnswer.Done)
        {
            Choose(null);
            return;
        }
        var app = _facts.Texts.FirstOrDefault(t => t.Id == id)?.App is { Length: > 0 } name ? name : "the app";
        _told = answer switch
        {
            PanelAnswer.Moved => "The text there is different now, so nothing was changed.",
            PanelAnswer.Gone => TooLate,
            PanelAnswer.NotInFront => $"Click into your text in {app} first, and then try again.",
            PanelAnswer.NotNow => "Not now: it’s paused, or it waits for your answer.",
            _ => $"That didn’t work. Please change it in {app}.",
        };
        Fill();
    }

    private const string TooLate = "This can’t be changed from here any more. Please change it in the app.";

    private void Fill()
    {
        var shown = _filter switch
        {
            PanelFilter.Recent => _facts.Texts.TakeLast(Few),
            PanelFilter.Unsure => _facts.Texts.Where(t => t.Words.Any(w => w.Unsure != Unsure.No)),
            _ => _facts.Texts,
        };
        // The newest first.
        var texts = shown.Reverse().ToList();
        if (_chosen is { } word && !texts.Any(t => t.Id == word.Id && t.Words.Any(w => w.Index == word.Index))) _chosen = null;
        var empty = Words(_facts.Texts.Count == 0 ? "What you dictate shows up here." : "No unsure words.", "Text.Body", "Brush.Text.Secondary");
        empty.Margin = new Thickness(0, 14, 0, 14);
        // Always another list: a row that is in both may have to look different, such as when one of its words is chosen now.
        List.ItemsSource = texts.Count == 0 ? (object[])[empty] : [.. texts];
        Foot.Text = "Click any word to fix it, marked or not.";
        Foot.Visibility = texts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Border Row(PanelText text, bool isLast)
    {
        var row = new Stack { Gap = 10 };
        // Each word has the design's gap to the next one and to the line below.
        var words = new WrapPanel { Margin = new Thickness(0, 0, -WordView.Gap, -WordView.Gap) };
        foreach (var word in text.Words)
        {
            var view = new WordView(word.Text, _facts.Marks ? word.Unsure : Unsure.No, _chosen == (text.Id, word.Index)) { Margin = new Thickness(0, 0, WordView.Gap, WordView.Gap) };
            if (_chosen == (text.Id, word.Index)) view.ToolTip = "Click again to leave it as it is";
            view.Click += (_, _) => Choose(_chosen == (text.Id, word.Index) ? null : (text.Id, word.Index));
            words.Children.Add(view);
        }
        row.Children.Add(words);
        if (_chosen is { } chosen && chosen.Id == text.Id)
        {
            var word = text.Words.First(w => w.Index == chosen.Index);
            var name = Bare(word.Text);
            var buttons = new Buttons();
            if (text.CanChange)
            {
                buttons.Children.Add(Button("Fix", WordAct.Fix, isMain: true));
                buttons.Children.Add(Button("Remove", WordAct.Remove));
            }
            if (_facts.Marks && word.Unsure != Unsure.No) buttons.Children.Add(Button("It’s right", WordAct.Right));
            if (buttons.Children.Count > 0) row.Children.Add(buttons);
            var told = _told.Length > 0 ? _told : text.CanChange ? "" : TooLate;
            if (told.Length > 0) row.Children.Add(Words(told, "Text.Helper", "Brush.Text.Secondary"));

            Button Button(string title, WordAct act, bool isMain = false)
            {
                var button = new Button { Content = title, Focusable = false };
                button.SetResourceReference(StyleProperty, isMain ? "Button.PrimarySmall" : "Button.SecondarySmall");
                AutomationProperties.SetName(button, act switch { WordAct.Fix => $"Fix “{name}”", WordAct.Remove => $"Remove “{name}”", _ => $"“{name}” is right" });
                button.Click += (_, _) => Asked?.Invoke(text.Id, word.Index, act);
                return button;
            }
        }
        var border = new Border { Padding = new Thickness(0, 14, 0, 14), BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1), Child = row };
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
        return border;
    }

    /// <summary>A word without the punctuation around it.</summary>
    internal static string Bare(string word) => word.TrimStart('"', '\'', '(', '[', '{', '“', '‘').TrimEnd('.', ',', ';', ':', '!', '?', '…', '"', '\'', ')', ']', '}', '”', '’') is { Length: > 0 } bare ? bare : word;

    private static TextBlock Words(string text, string style, string color)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(StyleProperty, style);
        block.SetResourceReference(TextBlock.ForegroundProperty, color);
        return block;
    }

    private void OnClose(object sender, RoutedEventArgs e) => CloseAsked?.Invoke();
}
