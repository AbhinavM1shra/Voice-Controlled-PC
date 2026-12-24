using Assistant.App.Engine;
using Assistant.App.Screens;

namespace Assistant.App;

/// <summary>The start options. Without any, the app opens its main window.</summary>
/// <param name="Screen">--screen: open this one screen.</param>
/// <param name="Pictures">--screens: draw all screens into this folder and stop.</param>
/// <param name="Only">--only: of these, those whose names begin with one of these words, with a comma between.</param>
/// <param name="Percent">--scale: how large to draw them.</param>
/// <param name="Pretend">--pretend: the main window with pretend data and without the engine. The screens and pictures always are.</param>
/// <param name="NoAct">--no-act: it understands and shows what it would do, and does nothing.</param>
/// <param name="NoModelServer">--no-slm-start: don't start the model server for longer requests.</param>
/// <param name="Settings">--settings: keep the settings in this file, and not in the user's own.</param>
/// <param name="UserFolder">--user-folder: keep the settings, words and all other files of the user in this folder.</param>
/// <param name="SkipSetUp">--skip-set-up: don't open set-up, also when it is not finished. For tests.</param>
/// <param name="InBackground">--in-background: Windows has started it, so it opens no window: it is near the clock.</param>
/// <param name="Beside">--beside: also while another copy runs. For tests, so only with --no-act and --user-folder.</param>
/// <param name="ModelsFrom">--models-from: an address on this PC to download models from, to try it with a server of one's own.</param>
/// <param name="UpdatesFrom">--updates-from: a folder on this PC to take new versions from, to try that. Only an installed copy can.</param>
/// <param name="Play">--play: these recordings instead of the microphone. Only in a Debug build.</param>
/// <param name="PlayRound">--play-round: after the last recording, begin again.</param>
/// <param name="PlayNew">--play-new: --play names a folder, and it hears what comes into it from now on.</param>
/// <param name="OnlyIn">--only-in: it really clicks and types, but only in the windows of this process, and ends when another window comes to the front or somebody uses the PC. For tests, only in a Debug build, with --play and --user-folder.</param>
/// <param name="Error">What is wrong with the options; nothing is opened then.</param>
internal sealed record Options(Screen? Screen = null, string? Pictures = null, string? Only = null, int Percent = 100, bool Pretend = false, bool NoAct = false, bool NoModelServer = false, string? Settings = null, string? UserFolder = null, bool SkipSetUp = false, bool InBackground = false, bool Beside = false, string? ModelsFrom = null, string? UpdatesFrom = null, string? Play = null, bool PlayRound = false, bool PlayNew = false, string? OnlyIn = null, string? Error = null)
{
    public const string Help = """
        Assistant.App                              the app: voice control and its main window
                      --no-act                     it shows what it would do, and does nothing
                      --no-slm-start               don't start the model server for longer requests
                      --skip-set-up                don't open set-up by itself
                      --beside                     also while another copy runs; for tests, with --no-act and --user-folder
                      --models-from <address>      download models from this address, which has to be on this PC; for tests
                      --updates-from <folder>      take new versions from this folder on this PC; for tests, in an installed copy
                      --in-background              no window, only the icon near the clock
                      --settings <file>            keep the settings in this file
                      --user-folder <folder>       keep the settings, words and all other files of the user in this folder
        Assistant.App --pretend                    the main window with pretend data, without voice control
        Assistant.App --screen settings/04-general one screen, by its file name in design/ui-v8
        Assistant.App --screens <folder>           pictures of every screen, light and dark, next to the design
                      --scale 150                  with --screens: at 150%
                      --only dictation/            with --screens: only those whose names begin like this, or like one of several with a comma between
        """;

    public static Options Parse(IReadOnlyList<string> args)
    {
        var options = new Options();
        for (var i = 0; i < args.Count; i++)
        {
            var option = args[i];
            switch (option)
            {
                case "--pretend":
                    options = options with { Pretend = true };
                    continue;
                case "--no-act":
                    options = options with { NoAct = true };
                    continue;
#if DEBUG
                case "--play-round":
                    options = options with { PlayRound = true };
                    continue;
                case "--play-new":
                    options = options with { PlayNew = true };
                    continue;
#endif
                case "--beside":
                    options = options with { Beside = true };
                    continue;
                case "--in-background":
                    options = options with { InBackground = true };
                    continue;
                case "--skip-set-up":
                    options = options with { SkipSetUp = true };
                    continue;
                case "--no-slm-start":
                    options = options with { NoModelServer = true };
                    continue;
            }
            // The others have a value after them.
            var value = ++i < args.Count ? args[i] : null;
            switch (option)
            {
                case "--screen" when value is not null:
                    var screen = Screens.ScreenList.Find(value);
                    if (screen is null) return new Options(Error: $"There is no screen \"{value}\". Use a file name in design/ui-v8, such as settings/04-general.");
                    if (!screen.IsBuilt) return new Options(Error: $"The screen \"{screen.Name}\" is not built yet.");
                    options = options with { Screen = screen };
                    break;
                case "--screens" when value is not null:
                    options = options with { Pictures = value };
                    break;
                case "--settings" when value is not null:
                    options = options with { Settings = value };
                    break;
                case "--user-folder" when value is not null:
                    options = options with { UserFolder = value };
                    break;
                case "--models-from" when Uri.TryCreate(value, UriKind.Absolute, out var from) && from is { IsLoopback: true, Scheme: "http" or "https" }:
                    options = options with { ModelsFrom = value };
                    break;
                case "--updates-from" when value is not null && UpdatePlace.IsFolderHere(value):
                    options = options with { UpdatesFrom = value };
                    break;
                case "--updates-from" when value is not null:
                    return new Options(Error: "--updates-from needs a folder on this PC that is there.");
#if DEBUG
                case "--play" when value is not null:
                    options = options with { Play = value };
                    break;
                case "--only-in" when value is { Length: > 0 }:
                    options = options with { OnlyIn = value };
                    break;
                case "--play" or "--only-in":
                    return new Options(Error: $"{option} needs a value.");
#endif
                case "--only" when value is not null:
                    options = options with { Only = value };
                    break;
                case "--scale" when int.TryParse(value, out var percent) && percent is >= 100 and <= 400:
                    options = options with { Percent = percent };
                    break;
                case "--screen" or "--screens" or "--only" or "--settings" or "--user-folder" or "--models-from" or "--updates-from":
                    return new Options(Error: $"{option} needs a value.");
                case "--scale":
                    return new Options(Error: "--scale needs a number from 100 to 400.");
                default:
                    return new Options(Error: $"Unknown option \"{option}\".");
            }
        }
        // It must not hear the room, and not write to the user's own words.
        if (options is { OnlyIn: not null } and not { Play: not null, UserFolder: not null }) return new Options(Error: "--only-in needs --play and --user-folder.");
        if (options is { PlayNew: true, Play: null } or { PlayNew: true, PlayRound: true }) return new Options(Error: "--play-new needs --play with a folder, and not --play-round.");
        // Two copies that act, or that write the same files, would get in each other's way.
        return options is { Beside: true } and not { NoAct: true, UserFolder: not null } ? new Options(Error: "--beside needs --no-act and --user-folder.") : options;
    }
}
