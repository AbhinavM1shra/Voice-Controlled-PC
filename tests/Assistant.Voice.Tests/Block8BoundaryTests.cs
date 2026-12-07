using System.Reflection;
using Assistant.Act.Execution;
using Assistant.Contracts;

namespace Assistant.Voice.Tests;

/// <summary>Block 9 reads only from Block 8: the voice session holds the intent bus, never the executor.</summary>
public class Block8BoundaryTests
{
    [Fact]
    public void The_voice_session_reaches_Block_9_only_through_Block_8()
    {
        var parameters = typeof(VoiceSession).GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType).ToList();
        var fields = typeof(VoiceSession).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Select(f => f.FieldType).ToList();

        Assert.Contains(typeof(IntentBus), parameters);
        Assert.DoesNotContain(typeof(Executor), parameters);
        Assert.DoesNotContain(typeof(Executor), fields);
        Assert.DoesNotContain(typeof(IIntentRunner), fields);
    }
}
