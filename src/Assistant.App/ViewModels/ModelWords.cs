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
    public static string Says(Getting now) => now.State switch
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

    /// <summary>The user's yes to a large download; a small one needs none.</summary>
    public static bool MayGet(DependencyObject from, long bytes) =>
        bytes <= AskFrom || AskView.Ask(from, $"Download {FeaturesViewModel.Size(bytes)}?", "You can pause it, and use everything else meanwhile. It only downloads once.", "Download");

    /// <summary>What is still missing of a model.</summary>
    public static long Missing(ModelNow model) => model.IsHere ? 0 : model.Getting is { } getting ? getting.Total - getting.Done : model.Bytes;
}
