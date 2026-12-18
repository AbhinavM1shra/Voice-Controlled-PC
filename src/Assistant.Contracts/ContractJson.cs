using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Assistant.Contracts;

/// <summary>
/// The one place that knows how contract records map to JSON: snake_case keys, enums as
/// lowercase strings, nulls written (never left out), unknown keys rejected.
/// </summary>
public static class ContractJson
{
    public static JsonSerializerOptions Options { get; } = Create(indented: false);

    public static JsonSerializerOptions Pretty { get; } = Create(indented: true);

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            WriteIndented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        options.MakeReadOnly();
        return options;
    }

    public static string Serialize(IContractMessage message, bool indented = false) =>
        JsonSerializer.Serialize(message, message.GetType(), indented ? Pretty : Options);

    public static JsonObject ToNode(IContractMessage message) =>
        JsonSerializer.SerializeToNode(message, message.GetType(), Options)?.AsObject()
        ?? throw new InvalidOperationException("Message serialised to null.");

    public static IContractMessage Deserialize(string json) =>
        Deserialize(JsonNode.Parse(json) ?? throw new JsonException("Empty JSON."));

    /// <summary>Reads any contract message, choosing the record type from its "type" field.</summary>
    public static IContractMessage Deserialize(JsonNode node)
    {
        var typeText = node["type"]?.GetValue<string>() ?? throw new JsonException("Message has no 'type'.");
        var type = ContractEnum.Parse<MessageType>(typeText);
        return (IContractMessage)(JsonSerializer.Deserialize(node, ClrType(type), Options)
            ?? throw new JsonException($"Could not read a {typeText} message."));
    }

    public static T Deserialize<T>(JsonNode node) where T : IContractMessage =>
        JsonSerializer.Deserialize<T>(node, Options) ?? throw new JsonException($"Could not read a {typeof(T).Name}.");

    public static Type ClrType(MessageType type) => type switch
    {
        MessageType.AudioChunk => typeof(AudioChunk),
        MessageType.ActivationStart => typeof(ActivationStart),
        MessageType.VadScore => typeof(VadScore),
        MessageType.UtteranceEnd => typeof(UtteranceEnd),
        MessageType.SpeechPartial => typeof(SpeechPartial),
        MessageType.SpeechFinal => typeof(SpeechResult),
        MessageType.SpeechNoSpeech => typeof(SpeechNoSpeech),
        MessageType.ScreenSnapshot => typeof(ScreenSnapshot),
        MessageType.ModeDecision => typeof(ModeDecision),
        MessageType.Intent => typeof(Intent),
        MessageType.ActionResult => typeof(ActionResult),
        MessageType.FeedbackSession => typeof(FeedbackSession),
        MessageType.FeedbackUtterance => typeof(FeedbackUtterance),
        MessageType.FeedbackAction => typeof(FeedbackAction),
        MessageType.VisionSession => typeof(VisionSession),
        MessageType.VisionStats => typeof(VisionStats),
        MessageType.VisionGesture => typeof(VisionGesture),
        MessageType.VisionDeixis => typeof(VisionDeixis),
        MessageType.VisionFrame => typeof(VisionFrame),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };
}

/// <summary>Converts enums to and from their exact contract strings.</summary>
public static class ContractEnum
{
    public static string ToWire<T>(T value) where T : struct, Enum =>
        JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(value, ContractJson.Options))!;

    public static T Parse<T>(string wire) where T : struct, Enum =>
        TryParse<T>(wire, out var value)
            ? value
            : throw new JsonException($"'{wire}' is not a valid {typeof(T).Name}.");

    public static bool TryParse<T>(string wire, out T value) where T : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (string.Equals(ToWire(candidate), wire, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }
        value = default;
        return false;
    }
}
