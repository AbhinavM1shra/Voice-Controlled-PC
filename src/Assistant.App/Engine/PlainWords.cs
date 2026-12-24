using Assistant.Understand.Files;

namespace Assistant.App.Engine;

/// <summary>Errors in the words of the user.</summary>
internal static class PlainWords
{
    /// <summary>Why a file could not be read or written.</summary>
    public static string Why(Exception error) => UserFile.Why(error);
}
