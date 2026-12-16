using System.Runtime.InteropServices;
using Assistant.Act.Platform;

namespace Assistant.Perception;

/// <summary>
/// Picks the OCR engine (screen perception plan, Week 1, 16 Dec 2026). Today that is Windows OCR
/// (Windows.Media.Ocr), which runs unpackaged. The Windows AI TextRecognizer on the NPU is faster and
/// gives a confidence per word, but Windows serves it only to an app with package identity and the
/// systemAIModels capability (Windows 11 25H2 or later, Copilot+ PC): it comes with packaging the app.
/// </summary>
public static class ScreenTextReaders
{
    /// <summary>The best reader available and one line per engine on why it was or was not chosen.</summary>
    public static Task<(IScreenTextReader? Reader, IReadOnlyList<string> Notes)> BestAsync(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var notes = new List<string>
        {
            PackageIdentity.Has(out var name)
                ? $"NPU TextRecognizer (Windows AI): not built in yet (the app has package identity {name})"
                : "NPU TextRecognizer (Windows AI): not used, it needs package identity (the app runs unpackaged)",
        };
        var winrt = WinRtOcrReader.TryCreate(out var why);
        notes.Add(winrt is not null ? $"Windows OCR ({winrt.Language}): in use" : $"Windows OCR: not available, {why}");
        return Task.FromResult<(IScreenTextReader?, IReadOnlyList<string>)>((winrt, notes));
    }
}

/// <summary>Whether this process runs with package identity (MSIX, or a sparse package with an external location).</summary>
public static class PackageIdentity
{
    private const int AppModelErrorNoPackage = 15700;

    public static bool Has(out string? fullName)
    {
        fullName = null;
        var length = 0;
        try
        {
            var rc = GetCurrentPackageFullName(ref length, null);
            if (rc == AppModelErrorNoPackage || length == 0) return false;
            var buffer = new char[length];
            if (GetCurrentPackageFullName(ref length, buffer) != 0) return false;
            fullName = new string(buffer, 0, Math.Max(0, length - 1));
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, char[]? fullName);
}
