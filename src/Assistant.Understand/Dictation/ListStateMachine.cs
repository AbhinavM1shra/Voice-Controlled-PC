using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Dictation;

/// <summary>
/// Lists: none -> bullet | numbered -> none. Works out the args for list commands: which marker
/// to type ("1. " / "* ") and the list_state Part 3 should report afterwards. Since 2026-12-09
/// (review issue 4) it also keeps the list in <see cref="PipelineState"/> across utterances, and
/// tells Block 10 what it cannot see: whether the item to end is still empty (list_end
/// args.item_empty, and args.erase_chars: what plain text typed to start it), and the level
/// (indent / outdent args.level, args.indent: the spaces plain text adds or removes per level,
/// args.already for an outdent at the top level).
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
                var marker = Marker(type, 1);
                state.TrackList(screen, type);
                state.ListItemHasText = false;
                state.ListItemTyped = marker;
                return Args(type, marker, type);
            }
            case IntentAction.ListNext:
            {
                state.ListItem = Math.Max(state.ListItem, 1) + 1;
                // Rich-text editors continue a list on Enter by themselves; elsewhere type the marker
                // (indented to the item's level).
                var rich = screen.FocusedField?.Kind == FieldKind.RichText;
                var marker = rich ? "" : Indent(current, state.ListLevel) + Marker(current, state.ListItem);
                state.ListItemHasText = false;
                state.ListItemTyped = marker;
                var args = Args(current, marker, current);
                args["item_number"] = state.ListItem;
                return args;
            }
            case IntentAction.ListEnd:
            {
                var args = Args(current, "", ListState.None);
                args["item_empty"] = !state.ListItemHasText;
                args["erase_chars"] = state.ListItemHasText ? 0 : state.ListItemTyped.Length;
                state.ListItem = 0;
                state.TrackList(screen, ListState.None);
                return args;
            }
            case IntentAction.Indent:
            {
                var indent = Indent(current, 1);
                state.ListLevel++;
                if (!state.ListItemHasText) state.ListItemTyped = indent + state.ListItemTyped;
                var args = Args(current, "", current);
                args["level"] = state.ListLevel;
                args["indent"] = indent;
                return args;
            }
            case IntentAction.Outdent:
            {
                var indent = Indent(current, 1);
                var args = Args(current, "", current);
                if (state.ListLevel == 0)
                {
                    args["level"] = 0;
                    args["indent"] = indent;
                    args["already"] = true;
                    return args;
                }
                state.ListLevel--;
                if (!state.ListItemHasText && state.ListItemTyped.StartsWith(indent, StringComparison.Ordinal)) state.ListItemTyped = state.ListItemTyped[indent.Length..];
                args["level"] = state.ListLevel;
                args["indent"] = indent;
                return args;
            }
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

    /// <summary>Plain text (Markdown) nests an item under its parent's text: two spaces under "* ", three under "1. ".</summary>
    private string Indent(ListState type, int levels) =>
        new(' ', levels * (type == ListState.Numbered ? config.NumberedMarker.Length : config.BulletMarker.Length));

    private static JsonObject Args(ListState type, string marker, ListState next) => new()
    {
        ["list_type"] = ContractEnum.ToWire(type),
        ["marker"] = marker,
        ["new_list_state"] = ContractEnum.ToWire(next),
    };

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumber();
}
