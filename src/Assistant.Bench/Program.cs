using Assistant.Bench;

// Phase 0 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026). From the repository root:
//   dotnet run --project src/Assistant.Bench -c Release -- planner [--repeat 5] [--only <category>]
//   dotnet run --project src/Assistant.Bench -c Release -- desktop [--repeat 1]
//   dotnet run --project src/Assistant.Bench -c Release -- goals   [--repeat 3]
//   dotnet run --project src/Assistant.Bench -c Release -- screens --only <name>   (BenchScreens.cs: an open window saved as a test screen)
//   dotnet run --project src/Assistant.Bench -c Release -- speed   [--repeat 3]   (talk and act: how fast the model writes)
//   dotnet run --project src/Assistant.Bench -c Release -- compose [--repeat 1]   (talk and act: written text checked by rules)
//   dotnet run --project src/Assistant.Bench -c Release -- abstract [--check] [--answers file.jsonl]   (AbstractBench.cs: goals, not commands, on a pretend PC)
// Options for every mode:
//   --label <name>        names the run (reports go to logs/bench/<mode>-<label>.md and .jsonl)
//   --only <category>     one category of the bench file
//   --repeat <n>          each case n times (consistency); planner default 5, desktop 1, goals 3
//   --cases <file>        planner: another case file in data\, e.g. planner-fresh.yaml
//   --open <windows>      planner: other open windows behind every harness screen, "Excel - budget; Chrome - news (hidden)"
//   --set <key>=<value>   an understand.yaml key for this run only (repeatable), e.g.
//                         --set slm.plan_cache=true --set slm.sampling.temperature=0.7
// The model server must be running (scripts\ovms-gpu.ps1). desktop and goals act on the real
// desktop: they open their own Notepad, Calculator and File Explorer windows, change and then put
// back volume, brightness and dark mode, and never touch a window that was open before they started.

var options = BenchOptions.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("usage: Assistant.Bench planner|desktop|goals|abstract|screens|speed|compose [--label name] [--only category] [--cases file] [--repeat n] [--set key=value]...");
    return 64;
}
Directory.CreateDirectory(options.OutDir);
if (options.Mode == "screens") return BenchScreens.Capture(options);
var data = Overrides.Load(options.Sets, out _);
return options.Mode switch
{
    "planner" => await PlannerBench.RunAsync(data, options),
    "desktop" => await DesktopBench.RunAsync(data, options, "desktop-bench.yaml"),
    "goals" => await DesktopBench.RunAsync(data, options, "goal-bench.yaml"),
    "abstract" => await AbstractBench.RunAsync(data, options),
    "speed" => await ChatBench.SpeedAsync(data, options),
    "compose" => await ChatBench.ComposeAsync(data, options),
    _ => 64,
};

namespace Assistant.Bench
{
    public sealed record BenchOptions(string Mode, string? Label, string? Only, int Repeat, IReadOnlyList<string> Sets, string Root)
    {
        /// <summary>--cases: another file in data\ for the planner bench, such as planner-fresh.yaml.</summary>
        public string? Cases { get; init; }

        /// <summary>--open: windows behind the harness screens, as on a real desktop.</summary>
        public IReadOnlyList<string> Open { get; init; } = [];

        /// <summary>abstract: score each row's own plan, with no model.</summary>
        public bool Check { get; init; }

        /// <summary>abstract: score the answers in this file, with no model.</summary>
        public string? Answers { get; init; }

        public string OutDir => Path.Combine(Root, "logs", "bench");

        public string FileSuffix => Label is null ? "" : "-" + Label;

        public string Title => Label is null ? "" : $" ({Label})";

        public static BenchOptions? Parse(string[] args)
        {
            if (args.Length == 0 || args[0] is not ("planner" or "desktop" or "goals" or "abstract" or "screens" or "speed" or "compose")) return null;
            string? label = null, only = null, cases = null, open = null, answers = null;
            var check = false;
            int? repeat = null;
            var sets = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                var value = i + 1 < args.Length ? args[i + 1] : null;
                switch (args[i])
                {
                    case "--label" when value is not null: label = value; i++; break;
                    case "--only" when value is not null: only = value; i++; break;
                    case "--cases" when value is not null: cases = value; i++; break;
                    case "--check": check = true; break;
                    case "--answers" when value is not null: answers = value; i++; break;
                    case "--open" when value is not null: open = value; i++; break;
                    case "--repeat" when int.TryParse(value, out var n) && n > 0: repeat = n; i++; break;
                    case "--set" when value is not null: sets.Add(value); i++; break;
                    default: return null;
                }
            }
            return new BenchOptions(args[0], label, only, repeat ?? (args[0] switch { "planner" => 5, "goals" => 3, "speed" => 3, _ => 1 }), sets, FindRoot()) { Cases = cases, Check = check, Answers = answers, Open = open?.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [] };
        }

        private static string FindRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) dir = dir.Parent;
            return dir?.FullName ?? Directory.GetCurrentDirectory();
        }
    }
}
