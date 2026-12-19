using Assistant.Bench;

// Phase 0 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026). From the repository root:
//   dotnet run --project src/Assistant.Bench -c Release -- planner [--repeat 5] [--only <category>]
//   dotnet run --project src/Assistant.Bench -c Release -- desktop [--repeat 1]
//   dotnet run --project src/Assistant.Bench -c Release -- goals   [--repeat 3]
// Options for every mode:
//   --label <name>        names the run (reports go to logs/bench/<mode>-<label>.md and .jsonl)
//   --only <category>     one category of the bench file
//   --repeat <n>          each case n times (consistency); planner default 5, desktop 1, goals 3
//   --set <key>=<value>   an understand.yaml key for this run only (repeatable), e.g.
//                         --set slm.plan_cache=true --set slm.sampling.temperature=0.7
// The model server must be running (scripts\ovms-gpu.ps1). desktop and goals act on the real
// desktop: they open their own Notepad, Calculator and File Explorer windows, change and then put
// back volume, brightness and dark mode, and never touch a window that was open before they started.

var options = BenchOptions.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("usage: Assistant.Bench planner|desktop|goals [--label name] [--only category] [--repeat n] [--set key=value]...");
    return 64;
}
Directory.CreateDirectory(options.OutDir);
var data = Overrides.Load(options.Sets, out _);
return options.Mode switch
{
    "planner" => await PlannerBench.RunAsync(data, options),
    "desktop" => await DesktopBench.RunAsync(data, options, "desktop-bench.yaml"),
    "goals" => await DesktopBench.RunAsync(data, options, "goal-bench.yaml"),
    _ => 64,
};

namespace Assistant.Bench
{
    public sealed record BenchOptions(string Mode, string? Label, string? Only, int Repeat, IReadOnlyList<string> Sets, string Root)
    {
        public string OutDir => Path.Combine(Root, "logs", "bench");

        public string FileSuffix => Label is null ? "" : "-" + Label;

        public string Title => Label is null ? "" : $" ({Label})";

        public static BenchOptions? Parse(string[] args)
        {
            if (args.Length == 0 || args[0] is not ("planner" or "desktop" or "goals")) return null;
            string? label = null, only = null;
            int? repeat = null;
            var sets = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                var value = i + 1 < args.Length ? args[i + 1] : null;
                switch (args[i])
                {
                    case "--label" when value is not null: label = value; i++; break;
                    case "--only" when value is not null: only = value; i++; break;
                    case "--repeat" when int.TryParse(value, out var n) && n > 0: repeat = n; i++; break;
                    case "--set" when value is not null: sets.Add(value); i++; break;
                    default: return null;
                }
            }
            return new BenchOptions(args[0], label, only, repeat ?? (args[0] switch { "planner" => 5, "goals" => 3, _ => 1 }), sets, FindRoot());
        }

        private static string FindRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) dir = dir.Parent;
            return dir?.FullName ?? Directory.GetCurrentDirectory();
        }
    }
}
