namespace Assistant.Voice;

/// <summary>
/// The package of the version that runs, kept while a newer one is tried (24 Dec 2026): when the new one doesn't start, this one is put back. The
/// installer deletes its own copy as soon as the new version has started once.
/// </summary>
public static class KeptPackage
{
    /// <summary>In the cache of an installed copy.</summary>
    public const string FolderName = "version-before";

    /// <summary>Copies the package there, and takes others away. The copy's path; null: it could not be kept.</summary>
    public static string? Keep(string package, string cache)
    {
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(cache, FolderName)).FullName;
            var to = Path.Combine(folder, Path.GetFileName(package));
            if (new FileInfo(to) is not { Exists: true } there || there.Length != new FileInfo(package).Length)
            {
                File.Copy(package, to + ".part", overwrite: true);
                File.Move(to + ".part", to, overwrite: true);
            }
            foreach (var other in Directory.EnumerateFiles(folder)) if (!other.Equals(to, StringComparison.OrdinalIgnoreCase)) File.Delete(other);
            return to;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
