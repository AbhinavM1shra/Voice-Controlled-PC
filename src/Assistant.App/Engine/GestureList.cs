using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>The engine's names for the gestures that can be on or off.</summary>
internal static class GestureList
{
    /// <summary>The design's six, as they are saved.</summary>
    public static string AtFirst => GestureNames.AtFirst;

    public static IReadOnlyList<string> All { get; } = [.. GestureNames.Face, .. GestureNames.Hands];
}
