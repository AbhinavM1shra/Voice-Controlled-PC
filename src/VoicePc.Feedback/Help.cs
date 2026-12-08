namespace VoicePc.Feedback;

/// <summary>One line of the "what can I say" panel: a phrase as the user says it, and what it does.</summary>
/// <param name="Phrase">"open &lt;app&gt;  ·  launch &lt;app&gt;" (see <see cref="PhraseDisplay"/>).</param>
/// <param name="Note">What it does, when the phrase alone does not say.</param>
public sealed record HelpItem(string Phrase, string? Note = null);

/// <summary>A group of lines in the "what can I say" panel ("Apps and windows", "Tips").</summary>
public sealed record HelpSection(string Title, IReadOnlyList<HelpItem> Items);
