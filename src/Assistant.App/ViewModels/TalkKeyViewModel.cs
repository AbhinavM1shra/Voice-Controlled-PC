using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>Another talk key. It works on a copy, so Cancel changes nothing.</summary>
/// <param name="setting">The setting that Save changes.</param>
/// <param name="offered">The keys to choose from, by the engine's names.</param>
internal sealed class TalkKeyViewModel(Choice setting, IReadOnlyList<string> offered)
{
    /// <summary>The one that is used now is always one of them.</summary>
    public Choice Keys { get; } = new(
        [.. TalkKeys.All.Where(k => k == setting.Selected.Id || offered.Contains(k)).Select(k => (k, TalkKeys.NameOf(k)))], setting.Selected.Id);

    public string Explanation => $"While {AppInfo.Name} is on, this key only talks.";

    public void Save() => setting.SelectId(Keys.Selected.Id);
}
