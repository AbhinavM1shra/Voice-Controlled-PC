using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.App.Engine;
using Assistant.Theme;

namespace Assistant.App.Saved;

/// <summary>
/// settings.json: what the user has set, as plain text with a version number. It holds nothing that was said. Settings this
/// version doesn't know, from a newer one, stay in the file as they are.
/// </summary>
internal sealed class SettingsFile
{
    /// <summary>
    /// The version this app writes; 2 since 24 Dec 2026, with the settings about new versions of the app. A file that has a higher one keeps it. Before
    /// one with a lower one is changed, a copy of it is made, for whoever goes back to an older app: "settings.v1.json".
    /// </summary>
    public const int Version = 2;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true };

    private readonly string _path;
    private readonly JsonObject _all;
    private readonly bool _canWrite = true;
    private readonly Lock _gate = new();
    private readonly string? _startProblem;
    private string? _next;
    private string? _saveProblem;
    private int? _older;

    private SettingsFile(string path)
    {
        _path = path;
        _all = [];
        Start = new AppSettings();
        try
        {
            if (!File.Exists(path)) return;
            var text = Patiently(() => File.ReadAllText(path));
            try
            {
                _all = Parse(text);
                Start = Read(_all);
                _older = (Number(_all, "version") ?? 1) is var version && version < Version ? version : null;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
            {
                (_all, Start) = ([], new AppSettings());
                File.Move(path, BrokenPath, overwrite: true);
                _startProblem = $"Your settings could not be read, so everything is as it was at first. The old file is still there: {Path.GetFileName(BrokenPath)}.";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The file may be good, so it is not written over.
            _canWrite = false;
            _startProblem = $"Your settings could not be opened, so everything is as it was at first, and changes are not saved. {PlainWords.Why(e)}";
        }
    }

    /// <summary>Its name, next to the user's phrases and words.</summary>
    public const string Name = "settings.json";

    /// <summary>The whole path of the file.</summary>
    public string Location => _path;

    /// <summary>What was in the file.</summary>
    public AppSettings Start { get; }

    /// <summary>What went wrong, for the user to read; null: nothing. It can change after <see cref="Save"/>.</summary>
    public string? Problem => _saveProblem ?? _startProblem;

    /// <summary><see cref="Problem"/> is another one. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>Done when everything asked of <see cref="Save"/> is in the file.</summary>
    public Task Saved { get; private set; } = Task.CompletedTask;

    private string BrokenPath => Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + ".broken.json");

    public static SettingsFile Open(string path) => new(Path.GetFullPath(path));

    /// <summary>Writes the settings, away from the caller's thread. When several come at once, only the last one is written.</summary>
    public void Save(AppSettings settings)
    {
        if (!_canWrite) return;
        lock (_gate)
        {
            Write(_all, settings);
            var waits = _next is not null;
            _next = _all.ToJsonString(Readable);
            if (!waits) Saved = Saved.ContinueWith(_ => WriteFile(), TaskScheduler.Default);
        }
    }

    private void WriteFile()
    {
        string text;
        lock (_gate) (text, _next) = (_next!, null);
        string? problem = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // First a new file, whole and on the disk, and then it takes the place of the old one in one step: whenever this
            // ends, there is one whole file.
            if (_older is { } older && File.Exists(_path))
            {
                var copy = Path.Combine(Path.GetDirectoryName(_path)!, $"{Path.GetFileNameWithoutExtension(_path)}.v{older}.json");
                // The first one is the one to keep.
                if (!File.Exists(copy)) Patiently(() =>
                {
                    File.Copy(_path, copy);
                    return true;
                });
                _older = null;
            }
            var fresh = _path + ".new";
            using (var file = new FileStream(fresh, FileMode.Create, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(text));
                file.Flush(flushToDisk: true);
            }
            Patiently(() =>
            {
                File.Move(fresh, _path, overwrite: true);
                return true;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Your settings could not be saved. {PlainWords.Why(e)}";
        }
        if (problem == _saveProblem) return;
        _saveProblem = problem;
        Changed?.Invoke();
    }

    // Another program, such as one that looks for viruses or makes a backup, can have it open for a moment.
    private static T Patiently<T>(Func<T> work)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return work();
            }
            catch (Exception e) when (tries < 6 && (e is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(40);
            }
        }
    }

    private static JsonObject Parse(string text) => JsonNode.Parse(text) as JsonObject ?? throw new JsonException("There are no settings in it.");

    // A setting with a value that makes no sense keeps its own first value; the others are still good.
    private static AppSettings Read(JsonObject all)
    {
        var first = new AppSettings();
        return first with
        {
            Appearance = Text(all, "appearance") is { } name && Enum.TryParse<Appearance>(name, ignoreCase: true, out var appearance) && Enum.IsDefined(appearance) ? appearance : first.Appearance,
            Voice = new VoiceSettings(
                HandsFree: Bool(all, "handsFree", first.Voice.HandsFree),
                IgnoreOthers: Bool(all, "ignoreOtherVoices", first.Voice.IgnoreOthers),
                LongerRequests: Bool(all, "longerRequests", first.Voice.LongerRequests),
                FaceAndHands: Bool(all, "faceAndHands", first.Voice.FaceAndHands),
                IsBarShown: Bool(all, "barShown", first.Voice.IsBarShown))
            {
                Microphone = all["microphone"] is JsonObject m && Text(m, "id") is { Length: > 0 } id ? new MicrophoneChoice(id, Text(m, "name") ?? "") : null,
                TalkKey = Text(all, "talkKey") is { } key && TalkKeys.IsOne(key) ? key : first.Voice.TalkKey,
                Sounds = Bool(all, "sounds", first.Voice.Sounds),
                TidyDocuments = Bool(all, "tidyDocuments", first.Voice.TidyDocuments),
                TidyEditors = Bool(all, "tidyEditors", first.Voice.TidyEditors),
                IndianNumbers = Bool(all, "indianNumbers", first.Voice.IndianNumbers),
                LearnCorrections = Bool(all, "learnCorrections", first.Voice.LearnCorrections),
                StartsInTextBoxes = Bool(all, "startsInTextBoxes", first.Voice.StartsInTextBoxes),
                Dictation = Bool(all, "dictation", first.Voice.Dictation),
                ListsByVoice = Bool(all, "listsByVoice", first.Voice.ListsByVoice),
                ClickThis = Bool(all, "clickThis", first.Voice.ClickThis),
                PointWithHead = Bool(all, "pointWithHead", first.Voice.PointWithHead),
                FaceGestures = Bool(all, "faceGestures", first.Voice.FaceGestures),
                HandGestures = Bool(all, "handGestures", first.Voice.HandGestures),
                // A name that this version doesn't know is left out, and what is off stays off.
                Gestures = Text(all, "gestures") is { } gestures ? string.Join(' ', GestureList.All.Where(gestures.Split(' ').Contains)) : first.Voice.Gestures,
                ClickByHolding = Bool(all, "clickByHolding", first.Voice.ClickByHolding),
                Steadiness = Number(all, "steadiness") is { } steadiness and >= 0 and <= 100 ? steadiness : first.Voice.Steadiness,
                Camera = Text(all, "camera") ?? first.Voice.Camera,
                CameraOffWhenAway = Bool(all, "cameraOffWhenAway", first.Voice.CameraOffWhenAway),
            },
            Window = all["window"] is JsonObject w && Number(w, "x") is { } x && Number(w, "y") is { } y && Number(w, "width") is { } width and > 0 && Number(w, "height") is { } height and > 0
                ? new WindowPlace(x, y, width, height, Number(w, "percent") is { } percent and >= 50 and <= 1000 ? percent : 100, Bool(w, "maximised", false)) : null,
            BarAtBottom = Bool(all, "barAtBottom", first.BarAtBottom),
            ShowsWords = Bool(all, "showsWords", first.ShowsWords),
            MarksUnsure = Bool(all, "marksUnsure", first.MarksUnsure),
            KnowsTheIcon = Bool(all, "knowsTheIcon", first.KnowsTheIcon),
            Updates = new UpdateWishes(
                ByThemselves: Bool(all, "updateByItself", first.Updates.ByThemselves),
                EveryHours: Number(all, "checkForUpdatesHours") is { } hours && UpdateWishes.Choices.Contains(hours) ? hours : first.Updates.EveryHours,
                Early: Bool(all, "earlyVersions", first.Updates.Early),
                MayAsk: Bool(all, "updateChecks", first.Updates.MayAsk),
                AsksWhenMetered: Bool(all, "askBigDownloads", first.AsksBigDownloads)),
            AsksBigDownloads = Bool(all, "askBigDownloads", first.AsksBigDownloads),
            KeepsActivity = Bool(all, "keepActivity", first.KeepsActivity),
            ActivityDays = Number(all, "activityDays") is { } days && AppSettings.ActivityChoices.Contains(days) ? days : first.ActivityDays,
        };
    }

    private static void Write(JsonObject all, AppSettings settings)
    {
        if (Number(all, "version") is not > Version) all["version"] = Version;
        all["appearance"] = settings.Appearance.ToString();
        all["handsFree"] = settings.Voice.HandsFree;
        all["ignoreOtherVoices"] = settings.Voice.IgnoreOthers;
        all["longerRequests"] = settings.Voice.LongerRequests;
        all["faceAndHands"] = settings.Voice.FaceAndHands;
        all["barShown"] = settings.Voice.IsBarShown;
        all["barAtBottom"] = settings.BarAtBottom;
        all["showsWords"] = settings.ShowsWords;
        all["marksUnsure"] = settings.MarksUnsure;
        all["microphone"] = settings.Voice.Microphone is { } microphone ? new JsonObject { ["id"] = microphone.Id, ["name"] = microphone.Name } : null;
        all["talkKey"] = settings.Voice.TalkKey;
        all["sounds"] = settings.Voice.Sounds;
        all["tidyDocuments"] = settings.Voice.TidyDocuments;
        all["tidyEditors"] = settings.Voice.TidyEditors;
        all["indianNumbers"] = settings.Voice.IndianNumbers;
        all["learnCorrections"] = settings.Voice.LearnCorrections;
        all["startsInTextBoxes"] = settings.Voice.StartsInTextBoxes;
        all["dictation"] = settings.Voice.Dictation;
        all["listsByVoice"] = settings.Voice.ListsByVoice;
        all["clickThis"] = settings.Voice.ClickThis;
        all["pointWithHead"] = settings.Voice.PointWithHead;
        all["faceGestures"] = settings.Voice.FaceGestures;
        all["handGestures"] = settings.Voice.HandGestures;
        all["gestures"] = settings.Voice.Gestures;
        all["clickByHolding"] = settings.Voice.ClickByHolding;
        all["steadiness"] = settings.Voice.Steadiness;
        all["camera"] = settings.Voice.Camera;
        all["cameraOffWhenAway"] = settings.Voice.CameraOffWhenAway;
        all["knowsTheIcon"] = settings.KnowsTheIcon;
        all["updateByItself"] = settings.Updates.ByThemselves;
        all["checkForUpdatesHours"] = settings.Updates.EveryHours;
        all["earlyVersions"] = settings.Updates.Early;
        all["updateChecks"] = settings.Updates.MayAsk;
        all["askBigDownloads"] = settings.AsksBigDownloads;
        all["keepActivity"] = settings.KeepsActivity;
        all["activityDays"] = settings.ActivityDays;
        if (settings.Window is not { } window) return;
        if (all["window"] is not JsonObject place) all["window"] = place = [];
        (place["x"], place["y"], place["width"], place["height"], place["percent"], place["maximised"]) = (window.X, window.Y, window.Width, window.Height, window.Percent, window.IsMaximised);
    }

    private static bool Bool(JsonObject from, string name, bool otherwise) => from[name] is JsonValue value && value.TryGetValue<bool>(out var on) ? on : otherwise;

    private static string? Text(JsonObject from, string name) => from[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(JsonObject from, string name) => from[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
}
