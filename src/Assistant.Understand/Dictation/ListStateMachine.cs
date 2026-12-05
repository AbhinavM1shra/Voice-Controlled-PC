using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Dictation;

/// <summary>
/// Lists: none -> bullet | numbered -> none. Works out the args for list commands: which marker
/// to type ("1. " / "* ") and the list_state Part 3 should report afterwards.
/// </summary>
public sealed partial class ListStateMachine(UnderstandConfig config)
{
    public static bool Handles(IntentAction action) =>
        action is IntentAction.ListStart or IntentAction.ListNext or IntentAction.ListEnd
            or IntentAction.Indent or IntentAction.Outdent;

    /// <param name="commandArgs">Args from the command data (list_start carries list_type).</param>
    public JsonObject Apply(IntentAction action, JsonObject commandArgs, ScreenSnapshot screen, PipelineState state)
    {
        var current = screen.ListState;
        switch (action)
        {
            case IntentAction.ListStart:
            {
                var type = ContractEnum.Parse<ListState>(commandArgs["list_type"]?.GetValue<string>() ?? "bullet");
                state.ListItem = 1;
                return Args(type, Marker(type, 1), type);
            }
            case IntentAction.ListNext:
            {
                state.ListItem = Math.Max(state.ListItem, 1) + 1;
                // Rich-text editors continue a list on Enter by themselves; elsewhere type the marker.
                var marker = screen.FocusedField?.Kind == FieldKind.RichText ? "" : Marker(current, state.ListItem);
                var args = Args(current, marker, current);
                args["item_number"] = state.ListItem;
                return args;
            }
            case IntentAction.ListEnd:
                state.ListItem = 0;
                return Args(current, "", ListState.None);
            case IntentAction.Indent:
            case IntentAction.Outdent:
                return Args(current, "", current);
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, "Not a list action.");
        }
    }

    private string Marker(ListState type, int item) => type switch
    {
        ListState.Numbered => LeadingNumber().Replace(config.NumberedMarker, item.ToString(System.Globalization.CultureInfo.InvariantCulture), 1),
        ListState.Bullet => config.BulletMarker,
        _ => "",
    };

    private static JsonObject Args(ListState type, string marker, ListState next) => new()
    {
        ["list_type"] = ContractEnum.ToWire(type),
        ["marker"] = marker,
        ["new_list_state"] = ContractEnum.ToWire(next),
    };

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumber();
}
