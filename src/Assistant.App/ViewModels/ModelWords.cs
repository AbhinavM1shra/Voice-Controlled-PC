using System.Globalization;
using System.Windows;
using Assistant.App.Dialogs;
using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>What the pages say about the models, and the question before a large download. The same words everywhere.</summary>
internal static class ModelWords
{
    /// <summary>More than this is asked first.</summary>
    internal const long AskFrom = 100_000_000;

    public static string Name(ModelOf model) => model switch
    {
        ModelOf.Talking => "Talking and typing",
        ModelOf.FaceAndHands => "Face and hands",
        _ => "Longer requests",
    };

    /// <summary>"1.2 of 3.8 GB, about 4 minutes left"</summary>
    public static string Says(Getting now) => now.Says ?? now.State switch
    {
        GetState.Running => $"{Of(now)}{Left(now.Left)}",
        GetState.Paused => $"Paused. {Of(now)}",
        GetState.NoInternet => "No internet right now. It goes on by itself",
        GetState.Metered => "It waits for internet without a limit",
        GetState.NoSpace => $"It needs {FeaturesViewModel.Size(now.Missing)} more space",
        GetState.WrongFile => "A file didn’t arrive properly",
        _ => "That didn’t work. Try again",
    };

    /// <summary>"1.2 of 3.8 GB"</summary>
    public static string Of(Getting now)
    {
        const double Gb = 1L << 30, Mb = 1L << 20;
        return now.Total >= Gb ? string.Create(CultureInfo.InvariantCulture, $"{now.Done / Gb:0.0} of {now.Total / Gb:0.0} GB") : string.Create(CultureInfo.InvariantCulture, $"{now.Done / Mb:0} of {now.Total / Mb:0} MB");
    }

    internal static string Left(TimeSpan? left) => left switch
    {
        null => "",
        { TotalMinutes: < 1 } => ", less than a minute left",
        { TotalMinutes: < 1.5 } => ", about a minute left",
        { TotalHours: < 1.5 } time => string.Create(CultureInfo.InvariantCulture, $", about {time.TotalMinutes:0} minutes left"),
        { } time => string.Create(CultureInfo.InvariantCulture, $", about {time.TotalHours:0} hours left"),
    };

    /// <summary>
    /// The user's yes to a large download, or to any while the internet has a limit. Null: no. Else whether it may also use such internet: they have
    /// said yes to that, or don't want to be asked ("Ask before big downloads").
    /// </summary>
    public static bool? MayGet(DependencyObject from, IModels models, long bytes, Switch asks)
    {
        if (!asks.IsOn) return true;
        var isMetered = models.IsMetered;
        if (bytes <= AskFrom && !isMetered) return false;
        return AskView.Ask(from, $"Download {FeaturesViewModel.Size(bytes)}?", isMetered ? "Windows says that your internet has a limit or costs money now. You can pause it at any time."
            : "You can pause it, and use everything else meanwhile. It only downloads once.", "Download") ? isMetered : null;
    }

    /// <summary>As long as there is no place to download from, a model that is missing can come from a folder.</summary>
    public const string FromFolder = "Get from a folder";

    /// <summary>What stands next to that button.</summary>
    public const string DownloadsLater = "Downloading it comes later";

    /// <summary>What a removed model needs to come back.</summary>
    public static string ComesBack(IModels models) => models.CanDownload ? "You can get it again at any time." : "To get it back you need the folder or USB stick with it.";

    /// <summary>It is missing, nothing is on its way, and only a folder can have it.</summary>
    public static bool NeedsFolder(IModels models, ModelOf model) => !models.CanDownload && models.Of(model) is { IsHere: false } now && now.Getting is null or { State: GetState.Failed or GetState.WrongFile };

    /// <summary>Asks for the folder and looks for these models there. Empty: something has begun, or the user has changed their mind; or why not.</summary>
    public static async Task<string> GetFromFolderAsync(IModels models, IReadOnlyList<ModelOf> missing)
    {
        if (Files.Folder("The folder with the models, for example on a USB stick") is not { } folder) return "";
        var whys = new List<(ModelOf Model, string Why)>();
        foreach (var model in missing) if (await models.GetFromFolderAsync(model, folder) is { } why) whys.Add((model, why));
        // Somebody who only has the speech model in the folder wants no word about the others. Without the speech model nothing works.
        return whys.Count == 0 || whys.Count < missing.Count && whys[0].Model != ModelOf.Talking ? "" : whys[0].Why;
    }

    /// <summary>What is still missing of a model.</summary>
    public static long Missing(ModelNow model) => model.IsHere ? 0 : model.Getting is { } getting ? getting.Total - getting.Done : model.Bytes;
}
