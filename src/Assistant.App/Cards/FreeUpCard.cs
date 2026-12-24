using System.Windows;
using System.Windows.Threading;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.ViewModels;

namespace Assistant.App.Cards;

/// <summary>Card 10: what the app has on this PC, how large each part is, and a button for what can go. It changes while something is removed.</summary>
internal sealed class FreeUpCard : CardViewModel
{
    private static readonly ModelOf[] Longer = [ModelOf.LongerRequests, ModelOf.LongerRequestsSmaller];

    private readonly IModels _models;
    private readonly IActivity _activity;
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;

    public FreeUpCard(IModels models, IActivity activity) : base("Free up space", $"Remove a part you don’t use. {(models.CanDownload ? "You can add it back later." : ModelWords.ComesBack(models))}")
    {
        (_models, _activity) = (models, activity);
        Width = 520;
        Main = new CardButton("Done", () => { });
        models.Changed += Look;
        activity.Changed += Look;
        Rows = Now();
    }

    /// <summary>The card is closed.</summary>
    public override void Closed()
    {
        _models.Changed -= Look;
        _activity.Changed -= Look;
    }

    private void Look() => _window.BeginInvoke(() => Rows = Now());

    private List<CardRow> Now()
    {
        var rows = new List<CardRow>();
        foreach (var model in (ModelOf[])[.. Longer, ModelOf.FaceAndHands]) if (_models.Of(model) is { IsHere: true, Getting: null } here) rows.Add(Part(model, here));
        // Half downloads, and a second version of longer requests.
        if (_models.CanFreeUp is > 0 and var unused) rows.Add(new("Downloads that aren’t used", FeaturesViewModel.Size(unused), new("Delete", () => _ = BusyAsync(_models.FreeUpAsync), Stays: true)));
        if (_activity.Bytes is > 0 and var list) rows.Add(new("Activity", FeaturesViewModel.Size(list), new("Delete", DeleteActivity, Stays: true)));
        if (_models.Of(ModelOf.Talking) is { IsHere: true, Bytes: var talking }) rows.Add(new("Talking and typing", FeaturesViewModel.Size(talking), Note: "Needed"));
        return rows;
    }

    private CardRow Part(ModelOf model, ModelNow here) => new(ModelWords.Name(model), FeaturesViewModel.Size(here.Bytes),
        here.IsOurs ? new("Remove", () => Remove(model, here), Stays: true) : null, here.IsOurs ? "" : here.IsPartOfApp ? "Comes with the app" : "Added by hand");

    private void Remove(ModelOf model, ModelNow here)
    {
        if (!Asks($"Remove {ModelWords.Name(model).ToLowerInvariant()}?", $"This frees {FeaturesViewModel.Size(here.Bytes)}. {ModelWords.ComesBack(_models)}", "Remove")) return;
        _ = BusyAsync(async () => Says = await _models.RemoveAsync(model) ?? "");
    }

    private void DeleteActivity()
    {
        if (Asks("Delete all of it?", ActivityViewModel.DeleteWords, "Delete")) _activity.DeleteAll();
    }

    private bool Asks(string question, string words, string yes) => Inside() is not { } from || AskView.Ask(from, question, words, yes);

    private async Task BusyAsync(Func<Task> work)
    {
        (IsBusy, Says) = (true, "");
        try
        {
            await work();
        }
        finally
        {
            IsBusy = false;
            Look();
        }
    }
}
