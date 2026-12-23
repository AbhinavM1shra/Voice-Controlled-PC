using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>Another talk key. It works on a copy, so Cancel changes nothing.</summary>
internal sealed class TalkKeyViewModel
{
    private readonly Choice _setting;

    /// <param name="setting">The setting that Save changes.</param>
    /// <param name="offered">The keys to choose from, by the engine's names.</param>
    public TalkKeyViewModel(Choice setting, IReadOnlyList<string> offered)
    {
        _setting = setting;
        Keys = new Choice([.. TalkKeys.All.Where(k => k == setting.Selected.Id || offered.Contains(k)).Select(k => (k, TalkKeys.NameOf(k)))], setting.Selected.Id);
        foreach (var key in Keys.Options) key.Spoken = TalkKeys.SpokenNameOf(key.Id);
    }

    /// <summary>The one that is used now is always one of them.</summary>
    public Choice Keys { get; }

    public string Explanation => $"While {AppInfo.Name} is on, this key only talks.";

    public void Save() => _setting.SelectId(Keys.Selected.Id);
}
