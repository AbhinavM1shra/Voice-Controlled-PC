namespace Assistant.Understand.Assist;

/// <summary>
/// What Block 6b asked the server since the start, counted from the answers' usage part: how many requests, how
/// long their prompts were, and how much of them the server's prompt cache already held. Counts only, no words.
/// </summary>
public sealed class SlmUsage
{
    private readonly object _gate = new();
    private SlmUsageTotals _totals;

    public SlmUsageTotals Totals
    {
        get { lock (_gate) return _totals; }
    }

    /// <summary>One answered request. Tokens are null when the server did not say (an answer cut short).</summary>
    public void Count(int? promptTokens, int? reusedTokens)
    {
        lock (_gate)
        {
            _totals = new(_totals.Requests + 1, _totals.PromptTokens + (promptTokens ?? 0),
                _totals.ReusedTokens + (reusedTokens ?? 0), Math.Max(_totals.LargestPrompt, promptTokens ?? 0));
        }
    }
}

public readonly record struct SlmUsageTotals(long Requests, long PromptTokens, long ReusedTokens, int LargestPrompt);
