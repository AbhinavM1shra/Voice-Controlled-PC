using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

public enum ControlUse { Required, Forbidden, Optional }

/// <summary>What one intent action allows, gathered from every command in commands.yaml that uses it.</summary>
/// <param name="FixedArgs">The args a command for this action carries (e.g. {"direction":"up"}); {} if none.</param>
/// <param name="TakesAmount">Some pattern has a &lt;number&gt; slot: args.amount is allowed.</param>
/// <param name="TakesApp">Every pattern has an &lt;app&gt; slot: args.app is required.</param>
/// <param name="Target">Where a command without a control acts (focused window, focused field, none).</param>
public sealed record ActionSpec(
    IntentAction Action,
    string Wire,
    ControlUse Control,
    ControlPattern? RequiredPattern,
    IReadOnlyList<JsonObject> FixedArgs,
    bool TakesAmount,
    bool TakesApp,
    CommandTarget Target,
    IReadOnlyList<CommandDef> Commands,
    IReadOnlyList<string> Phrases)
{
    public bool IsValidIn(ListState state) => Commands.Any(c => c.IsValidIn(state));

    /// <summary>Switches or opens an app: later steps act on a window that is not on screen yet.</summary>
    public bool ChangesApp => Action is IntentAction.SwitchApp or IntentAction.OpenApp;
}

/// <summary>
/// The actions the SLM may use: every action of a command that is live in normal mode, built
/// from commands.yaml so the prompt, the output schema and the validator can never drift apart.
/// </summary>
public sealed class ActionCatalog
{
    private readonly Dictionary<string, ActionSpec> _byWire;

    public ActionCatalog(CommandCatalog commands)
    {
        _byWire = commands.Commands
            .Where(c => c.OnlyIn == RouterMode.Normal && c.Action is not (IntentAction.AskUser or IntentAction.None or IntentAction.TypeText))
            .GroupBy(c => c.Action)
            .Select(Spec)
            .ToDictionary(s => s.Wire, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<ActionSpec> All => _byWire.Values;

    public ActionSpec? Find(string wire) => _byWire.GetValueOrDefault(wire);

    private static ActionSpec Spec(IGrouping<IntentAction, CommandDef> group)
    {
        var patterns = group.SelectMany(c => c.Patterns).ToList();
        var withControl = patterns.Count(p => p.Slot == SlotKind.Control);
        var control = withControl == patterns.Count ? ControlUse.Required
            : withControl == 0 ? ControlUse.Forbidden
            : ControlUse.Optional;
        var fixedArgs = group.Select(c => c.Args).DistinctBy(a => a.ToJsonString()).ToList();
        var target = patterns.Any(p => p.Slot == SlotKind.This) ? CommandTarget.FocusedWindow
            : group.Select(c => c.Target).FirstOrDefault(t => t != CommandTarget.None);
        return new ActionSpec(
            group.Key,
            ContractEnum.ToWire(group.Key),
            control,
            group.Key switch
            {
                IntentAction.Invoke => ControlPattern.Invoke,
                IntentAction.Toggle => ControlPattern.Toggle,
                IntentAction.Expand or IntentAction.Collapse => ControlPattern.ExpandCollapse,
                _ => null,
            },
            fixedArgs,
            patterns.Any(p => p.Slot == SlotKind.Number),
            patterns.All(p => p.Slot == SlotKind.App),
            target,
            group.ToList(),
            patterns.Select(p => p.Text).Distinct().ToList());
    }

    /// <summary>One line per action, for the fixed prompt.</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        foreach (var s in _byWire.Values.OrderBy(s => s.Wire, StringComparer.Ordinal))
        {
            sb.Append("- ").Append(s.Wire).Append(": ");
            sb.Append(s.Control switch
            {
                ControlUse.Required => "needs a control_id" + (s.RequiredPattern is { } p ? $" whose patterns include {ContractEnum.ToWire(p)}" : ""),
                ControlUse.Optional => "control_id optional",
                _ => "control_id null",
            });
            var args = s.FixedArgs.Where(a => a.Count > 0).Select(a => a.ToJsonString()).ToList();
            if (s.TakesApp) sb.Append("; args {\"app\": \"<app name>\"}");
            else if (args.Count > 0) sb.Append("; args one of ").Append(string.Join(" or ", args));
            else sb.Append("; args {}");
            if (s.TakesAmount) sb.Append(", optional \"amount\" (a number)");
            sb.Append(". Said like: ").Append(string.Join(", ", s.Phrases.Take(4).Select(p => $"\"{p}\""))).AppendLine();
        }
        return sb.ToString();
    }
}
