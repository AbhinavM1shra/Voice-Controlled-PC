using VoicePc.Recognition;
using VoicePc.Recognition.Models;
using VoicePc.Recognition.Sherpa;
using VoicePc.Routing.Grammar;

namespace VoicePc.Listen;

/// <summary>Finds the models folder and loads Layer 3's recognisers for the harness.</summary>
internal static class ModelSetup
{
    /// <summary>The loaded speech models (any may be missing).</summary>
    internal sealed record Speech(ISegmentRecognizer? Final, IStreamingRecognizer? Live, IHotwordSource? Hotwords, List<string> Notes) : IDisposable
    {
        public IEnumerable<string> Describe()
        {
            foreach (string note in Notes)
            {
                yield return note;
            }
        }

        public void Dispose()
        {
            Final?.Dispose();
            Live?.Dispose();
        }
    }

    /// <summary>--models, then $VOICEPC_MODELS, then the folder of --model, then models/ searched upwards from the app and the current folder.</summary>
    public static string ResolveModelsDir(string? explicitDir, string? sileroPath)
    {
        if (explicitDir is not null)
        {
            return Path.GetFullPath(explicitDir);
        }
        string? fromEnv = Environment.GetEnvironmentVariable("VOICEPC_MODELS");
        if (fromEnv is not null && Directory.Exists(fromEnv))
        {
            return Path.GetFullPath(fromEnv);
        }
        if (sileroPath is not null)
        {
            return Path.GetDirectoryName(Path.GetFullPath(sileroPath))!;
        }
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "models");
                if (File.Exists(Path.Combine(candidate, "silero_vad.onnx")))
                {
                    return candidate;
                }
            }
        }
        return Path.GetFullPath("models");
    }

    /// <param name="appNames">Installed app names (Start menu), biasing recognition in every mode as the architecture doc's hotwords do.</param>
    /// <param name="modePhrases">Phrases to bias towards per mode (see <see cref="ModePhrases"/>).</param>
    public static Speech LoadSpeech(ListenArgs opts, string modelsDir, IReadOnlyList<string> appNames,
        IReadOnlyDictionary<RecognitionMode, IReadOnlyList<string>> modePhrases)
    {
        var notes = new List<string>();
        IHotwordSource? hotwords = null;
        if (opts.Hotwords)
        {
            var sources = new List<IHotwordSource>();
            if (opts.HotwordsPath is not null)
            {
                var file = StaticHotwordSource.FromFile(opts.HotwordsPath);
                sources.Add(file);
                notes.Add($"Hotwords: {file.Count} phrase(s) from {opts.HotwordsPath}");
            }
            if (appNames.Count > 0)
            {
                sources.Add(new StaticHotwordSource(appNames));
                notes.Add($"Hotwords: {appNames.Count} app name(s)");
            }
            // Per mode, like Dragonfly's context-scoped grammars (see ModePhrases).
            sources.Add(new ModeHotwordSource(modePhrases));
            notes.Add("Hotwords per mode: " + string.Join(", ", modePhrases.Select(kv => $"{kv.Key.ToString().ToLowerInvariant()} {kv.Value.Count}")));
            hotwords = sources.Count > 0 ? new CompositeHotwordSource(sources.ToArray()) : null;
        }

        ISegmentRecognizer? final = null;
        IStreamingRecognizer? live = null;
        try
        {
            var finalSpec = opts.Asr switch
            {
                "auto" or "parakeet" => ModelCatalog.ParakeetTdtV2Int8,
                "moonshine" or "moonshine-base" => ModelCatalog.MoonshineBaseEn,
                "none" => null,
                _ => throw new ArgumentException($"--asr must be parakeet, moonshine-base or none (got '{opts.Asr}')."),
            };
            if (finalSpec is not null)
            {
                var files = Locate(finalSpec, modelsDir, required: opts.Asr != "auto", notes);
                if (files is not null)
                {
                    if (opts.VerifyModels)
                    {
                        files.VerifyHashes();
                    }
                    final = new SherpaOfflineRecognizer(new SherpaOfflineOptions
                    {
                        Model = files,
                        NumThreads = opts.AsrThreads,
                        EnableHotwords = hotwords is not null,
                        AllowSpinning = opts.OrtSpin,
                    });
                    notes.Add($"Final pass: {final.Name} ({opts.AsrThreads} thread(s){(final.SupportsHotwords ? ", hotwords on" : "")}) · sherpa-onnx {SherpaRuntime.Version} · {finalSpec.Licence}");
                }
            }

            var liveSpec = opts.Live switch
            {
                "auto" or "fastconformer" => ModelCatalog.FastConformerStreaming80ms,
                "none" => null,
                _ => throw new ArgumentException($"--live must be fastconformer or none (got '{opts.Live}')."),
            };
            if (liveSpec is not null)
            {
                var files = Locate(liveSpec, modelsDir, required: opts.Live != "auto", notes);
                if (files is not null)
                {
                    if (opts.VerifyModels)
                    {
                        files.VerifyHashes();
                    }
                    live = new SherpaStreamingRecognizer(new SherpaStreamingOptions { Model = files, AllowSpinning = opts.OrtSpin });
                    notes.Add($"Live captions: {live.Name} · {liveSpec.Licence}");
                }
            }
        }
        catch
        {
            final?.Dispose();
            live?.Dispose();
            throw;
        }
        if (final is null && live is null)
        {
            notes.Add("No speech models found: running Layers 1–2 only. Run scripts/get-models.ps1 to fetch them.");
        }
        return new Speech(final, live, hotwords, notes);
    }

    /// <summary>
    /// What each mode is biased towards, like Dragonfly's context-scoped grammars: every command
    /// phrase in Command mode; while dictating only the phrases meant for dictation (Layer 8's
    /// commands and the control phrases), so prose is not pulled towards "open …" or "click …"; the
    /// spelling alphabet and the control phrases while spelling; the wake phrases while asleep.
    /// </summary>
    public static IReadOnlyDictionary<RecognitionMode, IReadOnlyList<string>> ModePhrases(PhraseGrammar grammar) =>
        new Dictionary<RecognitionMode, IReadOnlyList<string>>
        {
            [RecognitionMode.Command] = GrammarHotwords.ForMode(grammar, RecognitionMode.Command),
            [RecognitionMode.Dictation] = GrammarHotwords.ForDictation(grammar),
            [RecognitionMode.Spelling] = [.. HotwordLists.Spelling, .. GrammarHotwords.ControlFor(grammar, RecognitionMode.Spelling)],
            [RecognitionMode.Sleep] = GrammarHotwords.ControlFor(grammar, RecognitionMode.Sleep),
        };

    private static ModelFiles? Locate(ModelSpec spec, string modelsDir, bool required, List<string> notes)
    {
        var files = ModelFiles.Locate(spec, modelsDir);
        if (files is null)
        {
            if (required)
            {
                throw new FileNotFoundException($"{spec.Name} not found in {Path.Combine(modelsDir, spec.Folder)}. Run scripts/get-models.ps1 (Windows) or scripts/get-models.sh.");
            }
            notes.Add($"{spec.Name} not found in {modelsDir} (skipped).");
            return null;
        }
        files.EnsurePresent();
        return files;
    }
}
