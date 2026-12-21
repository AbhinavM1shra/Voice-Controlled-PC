using System.Diagnostics;
using OpenVinoSharp;

namespace Assistant.Vision;

/// <summary>A model that loads on none of the devices (or whose file is missing).</summary>
public sealed class VisionModelException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The lane's MediaPipe models on OpenVINO, in this process (Step 3): each .tflite file (OpenVINO reads TensorFlow
/// Lite directly) is compiled for the first device of gesture.models.devices that compiles it and runs it once,
/// with the compiled model cached in gesture.models.cache_folder so later starts are quick. Loaded only with a camera
/// flag (--gesture, --gesture=all), when the camera first goes on.
/// </summary>
public sealed class VisionModels : IDisposable
{
    private readonly Core _core;
    private readonly List<OvModel> _models = [];

    private VisionModels(Core core) => _core = core;

    public required IVisionModel FaceDetector { get; init; }
    /// <summary>Null with --gesture=hands (the face detector alone runs there).</summary>
    public IVisionModel? FaceMesh { get; init; }
    public IVisionModel? Blendshapes { get; init; }
    public IVisionModel? PalmDetector { get; init; }
    public IVisionModel? HandLandmarks { get; init; }
    public IVisionModel? Embedder { get; init; }
    public IVisionModel? Classifier { get; init; }

    /// <summary>The devices OpenVINO offers on this PC (CPU, GPU, NPU).</summary>
    public IReadOnlyList<string> Available { get; private init; } = [];

    /// <summary>Each model's name and the device it runs on, for vision.session.</summary>
    public IReadOnlyDictionary<string, string> Devices => _models.ToDictionary(m => m.Name, m => m.Device);

    /// <summary>How long loading took, ms.</summary>
    public long LoadMs { get; private init; }

    /// <param name="folder">Where scripts/get-vision-models.ps1 put the .tflite files.</param>
    /// <param name="hands">Load the hand models too (--gesture=all, --gesture=hands).</param>
    /// <param name="faceMesh">Load the face mesh and blendshapes (--gesture, --gesture=all); without, the face detector only.</param>
    public static VisionModels Load(string folder, IReadOnlyList<string> devices, string cacheFolder, bool hands, bool faceMesh = true)
    {
        var started = Stopwatch.GetTimestamp();
        foreach (var name in Names(hands, faceMesh))
        {
            if (!File.Exists(Path.Combine(folder, name + ".tflite")))
                throw new VisionModelException($"The vision models are not in {folder}: run powershell -ExecutionPolicy Bypass -File scripts\\get-vision-models.ps1");
        }
        Directory.CreateDirectory(cacheFolder);
        var core = new Core();
        var available = core.get_available_devices();
        var loaded = new List<OvModel>();
        try
        {
            OvModel Make(string name)
            {
                var model = OvModel.Compile(core, Path.Combine(folder, name + ".tflite"), name, devices.Where(available.Contains).ToList(), cacheFolder);
                loaded.Add(model);
                return model;
            }
            var models = new VisionModels(core)
            {
                FaceDetector = Make("face_detector"),
                FaceMesh = faceMesh ? Make("face_landmarks_detector") : null,
                Blendshapes = faceMesh ? Make("face_blendshapes") : null,
                PalmDetector = hands ? Make("hand_detector") : null,
                HandLandmarks = hands ? Make("hand_landmarks_detector") : null,
                Embedder = hands ? Make("gesture_embedder") : null,
                Classifier = hands ? Make("canned_gesture_classifier") : null,
                Available = available,
                LoadMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            };
            models._models.AddRange(loaded);
            return models;
        }
        catch
        {
            foreach (var model in loaded) model.Dispose();
            core.Dispose();
            throw;
        }
    }

    /// <summary>One model on one device in <see cref="Bench"/>: its median ms, or why it did not run there.</summary>
    public sealed record BenchResult(string Device, string Model, double? MedianMs, double? P95Ms, string? Error);

    /// <summary>
    /// Step 9: every model on each device, compiled there alone (cached), run <paramref name="runs"/> times on blank
    /// input after five warm-up runs; the median and p95 ms. The lane's own models keep running meanwhile.
    /// </summary>
    public static List<BenchResult> Bench(string folder, string cacheFolder, IReadOnlyList<string> devices, bool hands, int runs = 100)
    {
        var results = new List<BenchResult>();
        using var core = new Core();
        var available = core.get_available_devices();
        foreach (var device in devices)
        {
            foreach (var name in Names(hands))
            {
                if (!available.Contains(device))
                {
                    results.Add(new BenchResult(device, name, null, null, "not on this PC"));
                    continue;
                }
                try
                {
                    using var model = OvModel.Compile(core, Path.Combine(folder, name + ".tflite"), name, [device], cacheFolder);
                    var inputs = model.BlankInputs();
                    for (var i = 0; i < 5; i++) model.Run(inputs);
                    var times = new List<double>(runs);
                    for (var i = 0; i < runs; i++)
                    {
                        var started = Stopwatch.GetTimestamp();
                        model.Run(inputs);
                        times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    }
                    times.Sort();
                    results.Add(new BenchResult(device, name, Math.Round(times[times.Count / 2], 2), Math.Round(times[(int)Math.Ceiling(0.95 * times.Count) - 1], 2), null));
                }
                catch (VisionModelException e)
                {
                    results.Add(new BenchResult(device, name, null, null, e.Message.Split('\n')[0]));
                }
            }
        }
        return results;
    }

    /// <summary>The models a mode loads: the face detector always; the face mesh and blendshapes with the head; the hand models with hands.</summary>
    public static IEnumerable<string> Names(bool hands, bool faceMesh = true) =>
        new[] { "face_detector" }
            .Concat(faceMesh ? ["face_landmarks_detector", "face_blendshapes"] : [])
            .Concat(hands ? ["hand_detector", "hand_landmarks_detector", "gesture_embedder", "canned_gesture_classifier"] : []);

    /// <summary>Each model's mean inference time since the last call, ms (models not run since are left out).</summary>
    public Dictionary<string, double> TakeMsPerModel() =>
        _models.Select(m => (m.Name, Ms: m.TakeMeanMs())).Where(m => m.Ms is not null).ToDictionary(m => m.Name, m => Math.Round(m.Ms!.Value, 2));

    public void Dispose()
    {
        foreach (var model in _models) model.Dispose();
        _core.Dispose();
    }
}

/// <summary>One compiled model and its inference request. Used from one thread (the lane's frame thread).</summary>
internal sealed class OvModel : IVisionModel, IDisposable
{
    private readonly CompiledModel _compiled;
    private readonly InferRequest _request;
    private readonly Tensor[] _inputs;
    private readonly Tensor[] _outputs;
    private readonly int[] _outputSizes;
    private readonly Lock _timing = new();
    private double _totalMs;
    private int _runs;

    private OvModel(string name, string device, CompiledModel compiled)
    {
        Name = name;
        Device = device;
        _compiled = compiled;
        _request = compiled.create_infer_request();
        _inputs = Enumerable.Range(0, (int)compiled.get_inputs_size()).Select(i => _request.get_input_tensor((ulong)i)).ToArray();
        _outputs = Enumerable.Range(0, (int)compiled.get_outputs_size()).Select(i => _request.get_output_tensor((ulong)i)).ToArray();
        _outputSizes = _outputs.Select(t => (int)t.get_size()).ToArray();
    }

    public string Name { get; }

    public string Device { get; }

    /// <summary>Zeros of each input's size (Step 9's bench).</summary>
    public float[][] BlankInputs() => [.. _inputs.Select(t => new float[(int)t.get_size()])];

    /// <summary>The first device that compiles the model and runs it once; every device's error when none does.</summary>
    public static OvModel Compile(Core core, string path, string name, IReadOnlyList<string> devices, string cacheFolder)
    {
        var errors = new List<string>();
        foreach (var device in devices)
        {
            Model? model = null;
            CompiledModel? compiled = null;
            try
            {
                model = core.read_model(path);
                FixBatch(model);
                compiled = core.compile_model(model, device, new Dictionary<string, string> { ["CACHE_DIR"] = cacheFolder });
                var ov = new OvModel(name, device, compiled);
                try
                {
                    ov.Run([.. ov._inputs.Select(t => new float[(int)t.get_size()])]);
                    ov.TakeMeanMs();
                    return ov;
                }
                catch
                {
                    ov.Dispose();
                    compiled = null;
                    throw;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                compiled?.Dispose();
                errors.Add($"{device}: {Brief(e)}");
            }
            finally
            {
                model?.Dispose();
            }
        }
        throw new VisionModelException($"{name} runs on none of {string.Join(", ", devices)}: {string.Join("; ", errors)}");
    }

    /// <summary>Open dimensions (the batch of the face mesh and the classifier) become 1: the NPU and the CPU need fixed shapes.</summary>
    /// <summary>An OpenVINO error's first lines that say something (its first line is often only where it was thrown).</summary>
    private static string Brief(Exception e)
    {
        var lines = e.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith("Exception from src", StringComparison.Ordinal) || !l.EndsWith(':')).Take(2);
        var text = string.Join(" ", lines);
        return text.Length == 0 ? e.GetType().Name : text.Length > 240 ? text[..240] + "..." : text;
    }

    private static void FixBatch(Model model)
    {
        var shapes = new Dictionary<ulong, PartialShape>();
        for (ulong i = 0; i < model.get_inputs_size(); i++)
        {
            var input = model.input(i);
            var partial = input.get_partial_shape();
            if (!partial.is_dynamic()) continue;
            var dims = partial.get_dimensions().Select(d => d.is_dynamic() ? 1L : d.get_min()).ToArray();
            shapes[i] = new PartialShape(new Shape(dims));
        }
        if (shapes.Count > 0) model.reshape(shapes);
    }

    public float[][] Run(params float[][] inputs)
    {
        if (inputs.Length != _inputs.Length) throw new ArgumentException($"{Name} takes {_inputs.Length} inputs, not {inputs.Length}.", nameof(inputs));
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < inputs.Length; i++) _inputs[i].set_data(inputs[i]);
        _request.infer();
        var outputs = new float[_outputs.Length][];
        for (var i = 0; i < _outputs.Length; i++) outputs[i] = _outputs[i].get_data<float>(_outputSizes[i]);
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        lock (_timing)
        {
            _totalMs += ms;
            _runs++;
        }
        return outputs;
    }

    public double? TakeMeanMs()
    {
        lock (_timing)
        {
            if (_runs == 0) return null;
            var mean = _totalMs / _runs;
            _totalMs = 0;
            _runs = 0;
            return mean;
        }
    }

    public void Dispose()
    {
        foreach (var t in _inputs) t.Dispose();
        foreach (var t in _outputs) t.Dispose();
        _request.Dispose();
        _compiled.Dispose();
    }
}
