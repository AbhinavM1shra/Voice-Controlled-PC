using System.Runtime.InteropServices;
using System.Windows;

namespace Assistant.App;

/// <summary>Windows' clipboard. The tests put something else here, so that the user's own stays as it is.</summary>
internal static class Clip
{
    /// <summary>Puts a text there. False: another program holds the clipboard.</summary>
    public static Func<string, bool> Put { get; set; } = text =>
    {
        try
        {
            // It tries ten times itself, for a second.
            Clipboard.SetDataObject(text, copy: true);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    };
}
