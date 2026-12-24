using System.Windows;
using Assistant.Bar;
using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>
/// Joins what was dictated (<see cref="DictatedText"/>, in the engine) and the panel that shows it (Assistant.Bar), which don't know each other. The words
/// are only in memory, and nothing here is written down.
/// </summary>
internal sealed class OwnPanel
{
    private readonly DictatedText _text;
    private readonly OwnBar _bar;
    private readonly Lock _gate = new();
    private bool _panel, _marks, _showsEmpty, _learns = true;

    public OwnPanel(DictatedText text, OwnBar bar)
    {
        (_text, _bar) = (text, bar);
        _text.Changed += Show;
        _text.MarksMoved += bar.Post;
        var buttons = new PanelButtons
        {
            Suggestions = text.SuggestionsFor,
            Place = async (id, index) => await text.PlaceAsync(id, index).ConfigureAwait(false) is { } at ? new Rect(at.X, at.Y, at.Width, at.Height) : null,
            Change = async (id, index, to, misheard) => Of(await text.ChangeAsync(id, index, to, misheard).ConfigureAwait(false)),
            Right = text.SayItIsRight,
            Close = () => ClosedByUser?.Invoke(),
        };
        _bar.Change(w => w with { WordButtons = buttons });
    }

    public event Action? ClosedByUser;

    public void Use(bool panel, bool marks, bool showsEmpty)
    {
        lock (_gate) (_panel, _marks, _showsEmpty) = (panel, marks, panel && (showsEmpty || _showsEmpty));
        _text.Use(panel, marks);
        Show();
    }

    /// <summary>"Learn names you correct" is on.</summary>
    public void Learns(bool on)
    {
        lock (_gate)
        {
            if (_learns == on) return;
            _learns = on;
        }
        Show();
    }

    /// <summary>Takes the last change back.</summary>
    public async void Undo()
    {
        try
        {
            if (await _text.UndoAsync().ConfigureAwait(false) == WordResult.Done) return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The app went away in the middle of it.
        }
        _bar.Post(new Did(global::VoicePc.MonoClock.Now, 0, DidKind.Failed, "Couldn’t put it back") { Why = "The text there has changed, or its app isn’t in front" });
    }

    public void Forget() => _text.Forget();

    private void Show()
    {
        // In the lock, so that an older list never comes after a newer one. The bar takes it at once.
        lock (_gate)
        {
            var facts = !_panel ? null : new PanelFacts([.. _text.All.Select(d => new PanelText(d.Id, d.App, [.. d.Words.Select(w => new PanelWord(w.Index, w.Text, w.Unsure))], d.CanChange))], _marks, _learns, _showsEmpty);
            _bar.Change(w => w with { Words = facts });
        }
    }

    private static PanelAnswer Of(WordResult result) => result switch
    {
        WordResult.Done => PanelAnswer.Done,
        WordResult.Moved => PanelAnswer.Moved,
        WordResult.Gone => PanelAnswer.Gone,
        WordResult.NotInFront => PanelAnswer.NotInFront,
        WordResult.NotNow => PanelAnswer.NotNow,
        _ => PanelAnswer.Failed,
    };
}
