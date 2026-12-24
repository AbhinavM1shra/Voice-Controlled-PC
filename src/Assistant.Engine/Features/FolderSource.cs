using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Assistant.Voice;

/// <summary>
/// Models from a folder of the user's, for example on a USB stick (24 Dec 2026). It stands in for the place that they are downloaded from, so that
/// progress, pausing, the sizes and the SHA-256 are the same. The folder is only read.
/// </summary>
public static class FolderSource
{
    /// <summary>In the folder of an unfinished version: where it comes from.</summary>
    internal const string Mark = ".from-folder";

    /// <summary>What the user reads when it is gone in the middle.</summary>
    internal const string Gone = "The folder can’t be read any more";

    /// <summary>
    /// The folder that a version's files are in, as <see cref="FeatureList"/> names them: the one that was picked, "models" in it, one with the
    /// version's name, or one above it, when somebody has picked the model's own folder.
    /// </summary>
    /// <returns>That folder; or why not, for the user, in one short sentence with the name of the file.</returns>
    public static (string? Folder, string? WhyNot) Find(string picked, FeatureVersion version)
    {
        try
        {
            picked = Path.GetFullPath(picked);
            var above = new List<string>();
            for (var folder = Path.GetDirectoryName(picked); folder is not null && above.Count < 3; folder = Path.GetDirectoryName(folder)) above.Add(folder);
            var places = ((string[])[picked, Path.Combine(picked, AppFolders.ModelsName), Path.Combine(picked, version.Id), Path.Combine(picked, AppFolders.ModelsName, version.Id), .. above])
                .Select(folder => (Folder: folder, Files: version.Files.Count(f => File.Exists(Downloaded.Inside(folder, f.Name))))).ToList();
            var best = places.MaxBy(p => p.Files); // the first one of those with the most
            if (best.Files == 0) return (null, $"“{Short(version.Files[0])}” isn’t in that folder.");
            foreach (var file in version.Files)
            {
                if (new FileInfo(Downloaded.Inside(best.Folder, file.Name)) is not { Exists: true } there) return (null, $"“{Short(file)}” is missing in that folder.");
                if (there.Length != file.Bytes) return (null, $"“{Short(file)}” is not the right file.");
            }
            return (best.Folder, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, "That folder can’t be read.");
        }
    }

    internal static string Short(FeatureFile file) => Path.GetFileName(file.Name);

    /// <summary>Answers like a server that has the folder's files.</summary>
    internal sealed class Handler(string folder) : HttpMessageHandler
    {
        /// <summary>It stands for the folder. Nothing is ever asked there.</summary>
        public static Uri Place { get; } = new("http://folder.invalid/");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var path = Downloaded.Inside(folder, Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.TrimStart('/')));
            // It can only be read, and others can read it meanwhile.
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var from = request.Headers.Range?.Ranges.FirstOrDefault()?.From is { } start && start < file.Length ? start : 0;
            file.Position = from;
            var answer = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(file) };
            answer.Content.Headers.ContentLength = file.Length - from;
            if (from > 0) answer.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, file.Length - 1, file.Length);
            return Task.FromResult(answer);
        }
    }
}
