using System.Globalization;
using System.Text.Json.Nodes;

namespace Assistant.Act.Capabilities;

/// <summary>What a capability's value is: a percent (0-100), on/off, one of a few actions, or words that are only read ("73%, charging").</summary>
public enum CapabilityKind { Percent, OnOff, Action, Words }

/// <summary>safe: runs like any command; confirm: Block 9 asks first.</summary>
public enum CapabilityRisk { Safe, Confirm }

/// <summary>
/// A capability described the way an MCP tool is (Phase 2, 10 Dec 2026): name, one line, example
/// phrasings, the shape of its value (kind and choices: its input schema), and its risk.
/// </summary>
public sealed record CapabilityInfo(
    string Name,
    string Description,
    IReadOnlyList<string> Examples,
    CapabilityKind Kind,
    CapabilityRisk Risk = CapabilityRisk.Safe,
    IReadOnlyList<string>? Choices = null)
{
    /// <summary>The input schema of system_set for this property, as JSON Schema.</summary>
    public JsonObject InputSchema() => Kind switch
    {
        CapabilityKind.Percent => new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 100 },
        CapabilityKind.OnOff => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("on", "off", "toggle") },
        _ => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. (Choices ?? []).Select(c => (JsonNode)c)]) },
    };
}

/// <summary>A value of a capability: a percent, on/off, an action's name, or words.</summary>
public sealed record SystemValue(int? Percent = null, bool? On = null, string? Choice = null)
{
    public static SystemValue Of(int percent) => new(Percent: Math.Clamp(percent, 0, 100));

    public static SystemValue Of(bool on) => new(On: on);

    /// <summary>For the spoken result: "50%", "on", "next".</summary>
    public override string ToString() =>
        Percent is { } p ? p.ToString(CultureInfo.InvariantCulture) + "%" : On is { } o ? (o ? "on" : "off") : Choice ?? "";
}

/// <summary>One thing on the computer that can be read and set without the UI: volume, brightness, dark mode.</summary>
public interface ISystemCapability
{
    CapabilityInfo Info { get; }

    /// <summary>The value now; null when it cannot be read (no such device, an action).</summary>
    SystemValue? Read();

    void Set(SystemValue value);

    /// <summary>Set by a change downwards ("-10", "quieter"), not to a value named: the volume then stays muted if it is (22 Dec 2026).</summary>
    void Lower(SystemValue value) => Set(value);
}

/// <summary>What a set did: the value before, the value asked for, the value read back, and whether they agree.</summary>
public sealed record CapabilityResult(string Property, SystemValue? Before, SystemValue Target, SystemValue? After, bool Verified, string? Problem = null);

/// <summary>
/// The capabilities by name (Phase 2, 10 Dec 2026). system_get reads one, system_set parses the
/// value or change (<see cref="SystemRequest"/>), sets it, then reads it back to verify.
/// </summary>
public sealed class CapabilityRegistry(IEnumerable<ISystemCapability> capabilities)
{
    private readonly Dictionary<string, ISystemCapability> _byName =
        capabilities.ToDictionary(c => c.Info.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a set may take to show in the read-back (brightness fades in).</summary>
    public TimeSpan VerifyWait { get; init; } = TimeSpan.FromMilliseconds(1500);

    public TimeSpan VerifyPoll { get; init; } = TimeSpan.FromMilliseconds(100);

    public IReadOnlyList<CapabilityInfo> All => [.. _byName.Values.Select(c => c.Info).OrderBy(i => i.Name, StringComparer.Ordinal)];

    public ISystemCapability? Find(string? name) =>
        name is null ? null : _byName.GetValueOrDefault(name.Trim().Replace(' ', '_').Replace('-', '_'));

    public static readonly CapabilityRegistry Empty = new([]);

    /// <summary>Reads <paramref name="name"/>; null when there is no such capability or it cannot be read.</summary>
    public SystemValue? Get(string name) => Find(name)?.Read();

    public async Task<CapabilityResult> SetAsync(string name, JsonNode? value, JsonNode? change, CancellationToken cancel = default)
    {
        if (Find(name) is not { } capability) return new CapabilityResult(name, null, new SystemValue(), null, false, $"no capability {name}");
        var before = capability.Read();
        if (SystemRequest.Target(capability.Info, value, change, before, out var problem) is not { } target)
            return new CapabilityResult(capability.Info.Name, before, new SystemValue(), before, false, problem);
        if (value is null && target.Percent < before?.Percent) capability.Lower(target);
        else capability.Set(target);
        if (capability.Info.Kind == CapabilityKind.Action) return new CapabilityResult(capability.Info.Name, before, target, null, true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var after = capability.Read();
        while (!SystemRequest.Agrees(target, after) && watch.Elapsed < VerifyWait)
        {
            await Task.Delay(VerifyPoll, cancel).ConfigureAwait(false);
            after = capability.Read();
        }
        return new CapabilityResult(capability.Info.Name, before, target, after, SystemRequest.Agrees(target, after));
    }
}

/// <summary>
/// system_set's value or change as a target value. A value is absolute: 50, "50%", "fifty",
/// "half", "max", "on", "off". A change is relative: 10, -10, "+10", "up", "down", "a bit more",
/// "toggle". Percents are clamped to 0-100.
/// </summary>
public static class SystemRequest
{
    /// <summary>A change with no number ("up", "louder") moves this far.</summary>
    public const int Step = 10;

    public static SystemValue? Target(CapabilityInfo info, JsonNode? value, JsonNode? change, SystemValue? current, out string? problem)
    {
        problem = null;
        var v = Text(value);
        var c = Text(change);
        switch (info.Kind)
        {
            case CapabilityKind.Percent:
                if (v is not null && Percent(v) is { } absolute) return SystemValue.Of(absolute);
                if (c is not null && Change(c) is { } delta)
                {
                    if (current?.Percent is not { } now)
                    {
                        problem = $"{info.Name} cannot be read, so it cannot change by {delta}";
                        return null;
                    }
                    return SystemValue.Of(now + delta);
                }
                problem = $"{info.Name}: a value from 0 to 100 or a change, not \"{v ?? c ?? ""}\"";
                return null;
            case CapabilityKind.OnOff:
                var said = v ?? c;
                if (said is not null && OnOff(said) is { } on) return SystemValue.Of(on);
                if (said is not null && Plain(said) is "toggle" or "switch" or "flip")
                {
                    if (current?.On is { } state) return SystemValue.Of(!state);
                    problem = $"{info.Name} cannot be read, so it cannot be toggled";
                    return null;
                }
                problem = $"{info.Name}: on, off or toggle, not \"{said ?? ""}\"";
                return null;
            case CapabilityKind.Words:
                problem = $"{info.Name} can only be read";
                return null;
            default:
                var choice = (v ?? c) is { } x ? Plain(x).Replace(' ', '_') : null;
                if (choice is not null && (info.Choices ?? []).Contains(choice, StringComparer.Ordinal)) return new SystemValue(Choice: choice);
                problem = $"{info.Name}: one of {string.Join(", ", info.Choices ?? [])}, not \"{v ?? c ?? ""}\"";
                return null;
        }
    }

    /// <summary>The read-back agrees with the target: a percent within 2, the same on/off.</summary>
    public static bool Agrees(SystemValue target, SystemValue? after) =>
        after is not null && (target.Percent is { } p ? after.Percent is { } a && Math.Abs(a - p) <= 2
            : target.On is { } on ? after.On == on
            : true);

    /// <summary>"50", "50%", "50 percent", "fifty", "half", "max", "minimum": 0-100, or null.</summary>
    public static int? Percent(string text)
    {
        var s = Plain(text).Replace("percent", "").Replace("per cent", "").Trim();
        switch (s)
        {
            case "max" or "maximum" or "full" or "highest" or "all the way up" or "hundred" or "one hundred": return 100;
            case "min" or "minimum" or "lowest" or "zero" or "none" or "all the way down": return 0;
            case "half" or "halfway" or "half way": return 50;
        }
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return (int)Math.Round(Math.Clamp(number <= 1 && s.Contains('.') ? number * 100 : number, 0, 100));
        return Words(s) is { } n and >= 0 and <= 100 ? n : null;
    }

    /// <summary>"+10", "-10", 10, "up", "down", "a bit more", "a lot less": a signed change, or null.</summary>
    public static int? Change(string text)
    {
        var s = Plain(text);
        if (int.TryParse(s.Replace(" ", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return n;
        var down = s.Split(' ').Any(w => w is "down" or "less" or "lower" or "decrease" or "quieter" or "softer" or "dimmer" or "darker" or "minus" or "reduce");
        var up = s.Split(' ').Any(w => w is "up" or "more" or "higher" or "increase" or "louder" or "brighter" or "plus" or "raise");
        if (!up && !down) return null;
        var amount = s.Split(' ').Select(w => Percent(w)).OfType<int>().FirstOrDefault(x => x > 0);
        if (amount == 0) amount = s.Contains("lot", StringComparison.Ordinal) ? 30 : s.Contains("bit", StringComparison.Ordinal) || s.Contains("little", StringComparison.Ordinal) ? 5 : Step;
        return down ? -amount : amount;
    }

    /// <summary>"on", "off", "true", "dark", "enable": true or false, or null.</summary>
    public static bool? OnOff(string text) => Plain(text) switch
    {
        "on" or "true" or "yes" or "enable" or "enabled" or "1" => true,
        "off" or "false" or "no" or "disable" or "disabled" or "0" => false,
        _ => null,
    };

    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var s) => s,
        JsonValue value when value.TryGetValue<bool>(out var b) => b ? "on" : "off",
        JsonValue value when value.TryGetValue<double>(out var d) => d.ToString(CultureInfo.InvariantCulture),
        _ => node.ToJsonString(),
    };

    private static string Plain(string s) =>
        string.Join(' ', new string([.. s.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '+' or '-' ? ch : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static readonly Dictionary<string, int> Units = new(StringComparer.Ordinal)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14,
        ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
    };

    private static readonly Dictionary<string, int> Tens = new(StringComparer.Ordinal)
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };

    /// <summary>"fifty five", "seventy-five", "a hundred": the number, or null.</summary>
    private static int? Words(string s)
    {
        var words = s.Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w is not ("a" or "and")).ToList();
        if (words.Count == 0) return null;
        if (words is ["hundred"] or ["one", "hundred"]) return 100;
        var total = 0;
        foreach (var w in words)
        {
            if (Tens.TryGetValue(w, out var t)) total += t;
            else if (Units.TryGetValue(w, out var u)) total += u;
            else return null;
        }
        return total;
    }
}
