using System.Globalization;
using VoicePc.Listen;

namespace VoicePc.Bar;

/// <summary>vpc-bar's options: its own, plus every vpc-listen option for audio, models and routing.</summary>
internal sealed class BarOptions
{
    public const string Usage = """
        vpc-bar — voice control with the status bar (Layers 1–4 and 9)

        Bar
          --classic-bar            Draw the status as the classic strip instead of the Voice Island
          --float                  With --classic-bar: start floating near the top instead of docked
          --island                 The Voice Island (the default; kept so older scripts still work)
          --no-earcons             No sounds for listening on/off, errors and questions
          --no-announce            No screen-reader announcements (UI Automation notifications)
          --preview-step <ms>      How long a previewed command shows as running (default 700)

        Everything vpc-listen accepts also works here, for example:
          --talk-key <key>         Talk key (default RightShift)
          --hands-free             Start with hands-free listening on
          --mode <m>               Start in command | dictation | sleep
          --manual-mode            Do not follow focus between command and dictation mode
          --models <dir>           Models folder
          --wav <file>             Replay a recording into the bar (at real speed) instead of the microphone
          --trace <file.jsonl>     Write a trace, now including plans, steps and notices

        Run vpc-listen --help for the full list.
        """;

    public required ListenArgs Listen { get; init; }

    public bool Float { get; private set; }

    /// <summary>The classic strip instead of the Voice Island (the default).</summary>
    public bool ClassicBar { get; private set; }

    public bool Earcons { get; private set; } = true;

    public bool Announce { get; private set; } = true;

    public TimeSpan PreviewStep { get; private set; } = TimeSpan.FromMilliseconds(700);

    public bool Help { get; private set; }

    public static BarOptions Parse(string[] args)
    {
        var rest = new List<string>();
        bool help = false;
        bool floating = false;
        bool classic = false;
        bool earcons = true;
        bool announce = true;
        int previewMs = 700;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "-h" or "--help" or "/?":
                    help = true;
                    break;
                case "--float":
                    floating = true;
                    break;
                case "--classic-bar":
                    classic = true;
                    break;
                case "--island":
                    classic = false; // the island is the default now
                    break;
                case "--no-earcons":
                    earcons = false;
                    break;
                case "--no-announce":
                    announce = false;
                    break;
                case "--preview-step":
                    previewMs = i + 1 < args.Length
                        ? Math.Max(0, int.Parse(args[++i], CultureInfo.InvariantCulture))
                        : throw new ArgumentException("--preview-step needs a value.");
                    break;
                default:
                    rest.Add(arg);
                    break;
            }
        }
        // A replay is for watching the bar: play it at the speed it was spoken.
        if (rest.Any(a => a.Equals("--wav", StringComparison.OrdinalIgnoreCase)) && !rest.Any(a => a.Equals("--realtime", StringComparison.OrdinalIgnoreCase)))
        {
            rest.Add("--realtime");
        }
        return new BarOptions
        {
            Listen = ListenArgs.Parse(rest.ToArray()),
            Help = help,
            Float = floating,
            ClassicBar = classic,
            Earcons = earcons,
            Announce = announce,
            PreviewStep = TimeSpan.FromMilliseconds(previewMs),
        };
    }
}
