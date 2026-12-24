namespace Assistant.Bar;

/// <summary>How something that was heard ended, for its sign in the list.</summary>
public enum HeardKind
{
    Done,
    NotCaught,

    /// <summary>The user said no, or stopped it.</summary>
    Stopped,
    Failed,
}

/// <summary>Something that was heard.</summary>
/// <param name="Id">The utterance; 0 when it is from before the last start.</param>
/// <param name="Answer">What the user answered when it asked; empty: it didn't, or nobody did.</param>
/// <param name="Outcome">What became of it; empty: nothing to tell.</param>
public sealed record HeardLine(long Id, string Words, string Answer, string Outcome, HeardKind Kind)
{
    /// <summary>“Click send”, then “yes”.</summary>
    public string Title => Answer.Length > 0 ? $"“{Words}”, then “{Answer}”" : $"“{Words}”";
}
