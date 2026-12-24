using Assistant.App.Engine;

namespace Assistant.App.Pretend;

/// <summary>Nothing is there and nothing can be got: the pages with pretend data have texts of their own.</summary>
internal sealed class PretendModels : IModels
{
    public bool CanDownload => false;

    public bool IsMetered => false;

    public ModelNow Of(ModelOf model) => new(false, false, 0, null);

    public string Folder => "";

    public long CanFreeUp => 0;

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public void Get(ModelOf model, bool alsoMetered = false)
    {
    }

    public Task<string?> GetFromFolderAsync(ModelOf model, string folder) => Task.FromResult<string?>(null);

    public void Pause(ModelOf model)
    {
    }

    public void SwitchTo(ModelOf model, bool alsoMetered = false)
    {
    }

    public Task<string?> RemoveAsync(ModelOf model) => Task.FromResult<string?>(null);

    public Task<string?> MoveAsync(string folder) => Task.FromResult<string?>(null);

    public Task FreeUpAsync() => Task.CompletedTask;
}
