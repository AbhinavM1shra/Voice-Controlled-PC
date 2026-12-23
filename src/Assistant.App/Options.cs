using Assistant.App.Screens;

namespace Assistant.App;

/// <summary>The start options. Without any, the app opens its main window.</summary>
/// <param name="Screen">--screen: open this one screen.</param>
/// <param name="Pictures">--screens: draw all screens into this folder and stop.</param>
/// <param name="Percent">--scale: how large to draw them.</param>
/// <param name="Error">What is wrong with the options; nothing is opened then.</param>
internal sealed record Options(Screen? Screen = null, string? Pictures = null, int Percent = 100, string? Error = null)
{
    public const string Help = """
        Assistant.App                              the main window
        Assistant.App --screen settings/04-general one screen, by its file name in design/ui-v8
        Assistant.App --screens <folder>           pictures of every screen, light and dark, next to the design
                      --scale 150                  with --screens: at 150%
        """;

    public static Options Parse(IReadOnlyList<string> args)
    {
        var options = new Options();
        for (var i = 0; i < args.Count; i += 2)
        {
            var value = i + 1 < args.Count ? args[i + 1] : null;
            switch (args[i])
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
                case "--scale" when int.TryParse(value, out var percent) && percent is >= 100 and <= 400:
                    options = options with { Percent = percent };
                    break;
                case "--screen" or "--screens":
                    return new Options(Error: $"{args[i]} needs a value.");
                case "--scale":
                    return new Options(Error: "--scale needs a number from 100 to 400.");
                default:
                    return new Options(Error: $"Unknown option \"{args[i]}\".");
            }
        }
        return options;
    }
}
