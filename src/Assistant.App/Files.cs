using Microsoft.Win32;

namespace Assistant.App;

/// <summary>Asks for a file with Windows' own window. The tests put something else here, so that no window appears.</summary>
internal static class Files
{
    /// <summary>One that is there: a title and Windows' filter ("Text|*.txt"). Null: the user has changed their mind.</summary>
    public static Func<string, string, string?> Open { get; set; } = (title, filter) =>
    {
        var window = new OpenFileDialog { Title = title, Filter = filter };
        return window.ShowDialog() == true ? window.FileName : null;
    };

    /// <summary>A folder, which the window can also make. Null: the user has changed their mind.</summary>
    public static Func<string, string?> Folder { get; set; } = title =>
    {
        var window = new OpenFolderDialog { Title = title };
        return window.ShowDialog() == true ? window.FolderName : null;
    };

    /// <summary>One to write: a title, a name to start with and the filter. Windows asks before it takes the place of another.</summary>
    public static Func<string, string, string, string?> Save { get; set; } = (title, name, filter) =>
    {
        var window = new SaveFileDialog { Title = title, FileName = name, Filter = filter, AddExtension = true };
        return window.ShowDialog() == true ? window.FileName : null;
    };
}
