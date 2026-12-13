using VoicePc.Routing.Grammar;

namespace VoicePc.Tests;

/// <summary>The grammar the router tests use: TestData/commands.yaml (a copy of Part 2's data/commands.yaml plus test-only commands).</summary>
internal static class TestGrammar
{
    public static readonly string Path = System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", "commands.yaml");

    public static PhraseGrammar Create(bool spelling = false) => CommandsYaml.CreateGrammar(Path, spelling: spelling);
}
