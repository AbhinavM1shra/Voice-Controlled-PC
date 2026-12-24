using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Assistant.Theme;

namespace Assistant.Bar;

/// <summary>What was pressed on a card with a question.</summary>
public enum CardAnswer
{
    Yes,
    No,

    /// <summary>Type the words and don't do them.</summary>
    TypeIt,
}

/// <summary>A question, with the time that is left to answer. It asks nobody itself: <see cref="Answered"/> says what was pressed, once.</summary>
public partial class QuestionCard : UserControl
{
    private bool _answered;
    private bool _noTypesIt;

    public QuestionCard() => InitializeComponent();

    /// <summary>Raised once: a second click finds the question answered.</summary>
    public event Action<CardAnswer>? Answered;

    /// <param name="thumbs">A thumb up or down answers it, too.</param>
    /// <param name="hasTime">False: it waits as long as it takes.</param>
    public void Show(QuestionWords words, bool thumbs = false, bool hasTime = true)
    {
        (TitleText.Text, Text.Text, NoteText.Text, Hint.Text, Say.Text) = (words.Title, words.Text, words.Note, words.Hint, words.Say);
        (No.Content, Yes.Content) = (words.No, words.Yes);
        _noTypesIt = words.NoTypesIt;
        Note.Visibility = Shown(words.Note.Length > 0);
        Hint.Visibility = Shown(words.Hint.Length > 0);
        StepsScroll.Visibility = Shown(words.Steps.Count > 0);
        Steps.Children.Clear();
        for (var i = 0; i < words.Steps.Count; i++)
        {
            var step = new NumberedLine { Number = $"{i + 1}", Text = words.Steps[i] };
            AutomationProperties.SetName(step, $"Step {i + 1}: {words.Steps[i]}");
            Steps.Children.Add(step);
        }
        Time.Visibility = Shown(hasTime);
        // A thumb down is a no, and there the left button is not one: it types the words.
        thumbs = thumbs && !words.NoTypesIt;
        (Say.Visibility, Thumbs.Visibility) = (Shown(!thumbs), Shown(thumbs));
        AutomationProperties.SetName(this, $"{words.Title} {words.Text}");
    }

    /// <summary>How much of the time is left.</summary>
    public void ShowTime(TimeSpan left, TimeSpan whole)
    {
        Left.Value = Math.Clamp(left / whole, 0, 1);
        var seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
        Closes.Text = $"Closes in {seconds} second{(seconds == 1 ? "" : "s")}";
    }

    private void OnYes(object sender, RoutedEventArgs e) => Answer(CardAnswer.Yes);

    private void OnNo(object sender, RoutedEventArgs e) => Answer(_noTypesIt ? CardAnswer.TypeIt : CardAnswer.No);

    private void Answer(CardAnswer answer)
    {
        if (_answered) return;
        _answered = true;
        (No.IsEnabled, Yes.IsEnabled) = (false, false);
        Answered?.Invoke(answer);
    }

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
}
