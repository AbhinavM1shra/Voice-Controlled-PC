using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Assistant.Voice.Tests;

/// <summary>
/// Stage 2, step 7 (23 Dec 2026): the console runs without Windows' regional settings (InvariantGlobalization in
/// Directory.Build.props), the new app with them. Everywhere in the engine, numbers, dates, capital letters and the order of
/// words must come out the same. So no code of ours may leave that to the current culture, and this test reads the compiled
/// code to see that: what runs in a test with a German PC's settings would show only what that test happens to do.
/// </summary>
public class CultureTests
{
    /// <summary>What is written differently from country to country: "1.5" or "1,5", "23/12" or "12/23".</summary>
    private static readonly HashSet<string> Written = ["Double", "Single", "Decimal", "Half", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly"];

    [Fact]
    public void Nothing_in_the_engine_depends_on_the_regional_settings()
    {
        var folder = Path.GetDirectoryName(typeof(VoiceEngine).Assembly.Location)!;
        var own = Directory.GetFiles(folder, "Assistant.*.dll").Where(f => !f.EndsWith(".Tests.dll", StringComparison.Ordinal)).ToList();
        Assert.True(own.Count >= 9, string.Join(", ", own));
        var found = own.SelectMany(Places).Order(StringComparer.Ordinal).ToList();
        Assert.True(found.Count == 0, $"{found.Count} place(s) follow Windows' regional settings. Name the culture (CultureInfo.InvariantCulture, string.Create, " +
            $"ToLowerInvariant) or the comparison (StringComparison.Ordinal, StringComparer.Ordinal):\n{string.Join('\n', found)}");
    }

    /// <summary>The check itself: it finds each kind of place in the examples below, and leaves the right ones alone.</summary>
    [Fact]
    public void The_check_finds_each_kind_of_place()
    {
        var found = Places(typeof(CultureTests).Assembly.Location).Where(p => p.Contains("CultureTests.Wrong.", StringComparison.Ordinal)).ToList();
        Assert.All(typeof(Wrong).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public),
            m => Assert.Contains(found, f => f.Contains($"Wrong.{m.Name}:", StringComparison.Ordinal)));
        Assert.DoesNotContain(Places(typeof(CultureTests).Assembly.Location), p => p.Contains("CultureTests.Right.", StringComparison.Ordinal));
    }

    /// <summary>"Assembly: Type.Method: what it calls", for every call that follows the current culture.</summary>
    internal static IEnumerable<string> Places(string file)
    {
        using var reader = new PEReader(File.OpenRead(file));
        var data = reader.GetMetadataReader();
        var names = new Names(data);
        foreach (var handle in data.MethodDefinitions)
        {
            var method = data.GetMethodDefinition(handle);
            // What a debugger shows (a record's own ToString, CsWin32's error codes) is never read or shown by us.
            if (method.RelativeVirtualAddress == 0 || data.GetString(method.Name) is "PrintMembers" or "get_DebuggerDisplay") continue;
            var type = data.GetTypeDefinition(method.GetDeclaringType());
            var name = $"{Path.GetFileNameWithoutExtension(file)}: {names.Of(type)}.{data.GetString(method.Name)}";
            // For each text being put together: was a culture named?
            var texts = new Stack<bool>();
            foreach (var (code, token) in Calls(reader.GetMethodBody(method.RelativeVirtualAddress).GetILReader()))
            {
                if (names.Call(token) is not var (on, called, takes, of)) continue;
                if (on is "DefaultInterpolatedStringHandler" or "AppendInterpolatedStringHandler" && called == ".ctor") texts.Push(takes.Contains("IFormatProvider"));
                else if (called is "ToStringAndClear" && texts.Count > 0) texts.Pop();
                else if (called == "AppendFormatted" && of.Any(Written.Contains) && texts.TryPeek(out var named) && !named) yield return $"{name}: a text with a {of[0]} in it";
                else if (Follows(on, called, takes, of) is { } what) yield return $"{name}: {what}";
            }
        }
    }

    /// <summary>What the call does with the current culture, or null.</summary>
    private static string? Follows(string on, string called, IReadOnlyList<string> takes, IReadOnlyList<string> of) => (on, called) switch
    {
        ("CultureInfo", "get_CurrentCulture" or "get_CurrentUICulture") => called,
        (_, "ToString") when Written.Contains(on) && !takes.Contains("IFormatProvider") => $"{on}.ToString",
        ("TimeSpan", "ToString") when takes.Count > 0 && !takes.Contains("IFormatProvider") => "TimeSpan.ToString",
        (_, "Parse" or "TryParse" or "ParseExact" or "TryParseExact") when (Written.Contains(on) || on == "TimeSpan") && !takes.Contains("IFormatProvider") => $"{on}.{called}",
        ("String", "Format") when !takes.Contains("IFormatProvider") => "string.Format",
        ("StringBuilder", "AppendFormat") when !takes.Contains("IFormatProvider") => "StringBuilder.AppendFormat",
        ("StringBuilder" or "TextWriter" or "StringWriter" or "StreamWriter", "Append" or "Write" or "WriteLine") when takes.Any(Written.Contains) => $"{on}.{called} of a {takes[0]}",
        ("String", "Join" or "Concat") when of.Any(Written.Contains) => $"string.{called} of a {of[0]}",
        ("Convert", _) when !takes.Contains("IFormatProvider") && (called == "ToString" && takes.Any(Written.Contains) || Written.Contains(called[2..]) && takes[0] is "String" or "Object") => $"Convert.{called}",
        ("String", "ToLower" or "ToUpper") when takes.Count == 0 => $"string.{called}",
        ("Char", "ToLower" or "ToUpper") when takes.Count == 1 => $"char.{called}",
        ("String", "StartsWith" or "EndsWith") when takes is ["String"] => $"string.{called}",
        ("String", "IndexOf" or "LastIndexOf") when takes[0] == "String" && !takes.Contains("StringComparison") => $"string.{called}",
        ("String", "Compare") when !takes.Contains("StringComparison") => "string.Compare",
        ("String", "CompareTo") => "string.CompareTo",
        ("Comparer`1" or "StringComparer", "get_Default" or "get_CurrentCulture" or "get_CurrentCultureIgnoreCase") when on == "StringComparer" || of.Contains("String") => $"{on}.{called}",
        ("Enumerable", "Order" or "OrderDescending" or "Min" or "Max") when of is ["String"] && !takes.Contains("IComparer`1") => $"{called} of words",
        ("Enumerable", "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending" or "MinBy" or "MaxBy") when of.Count == 2 && Sorted(of[1]) && !takes.Contains("IComparer`1") => $"{called} by a word",
        ("List`1", "Sort") when of is ["String"] && takes.Count == 0 => "List.Sort of words",
        ("Array", "Sort") when of.Contains("String") && !takes.Contains("IComparer`1") && !takes.Contains("Comparison`1") => "Array.Sort of words",
        ("SortedSet`1" or "SortedDictionary`2" or "SortedList`2", ".ctor") when of[0] == "String" && !takes.Contains("IComparer`1") => $"{on} of words",
        _ => null,
    };

    /// <summary>A word, or a tuple with one in it.</summary>
    private static bool Sorted(string by) => by == "String" || by.StartsWith("ValueTuple`", StringComparison.Ordinal) && by.Contains("String", StringComparison.Ordinal);

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields().Select(f => (OpCode)f.GetValue(null)!).ToDictionary(c => c.Value);

    private static IEnumerable<(OpCode Code, EntityHandle Token)> Calls(BlobReader body)
    {
        var calls = new List<(OpCode, EntityHandle)>();
        while (body.RemainingBytes > 0)
        {
            short value = body.ReadByte();
            if (value == 0xFE) value = unchecked((short)(0xFE00 | body.ReadByte()));
            var code = Codes[value];
            switch (code.OperandType)
            {
                case OperandType.InlineMethod: calls.Add((code, MetadataTokens.EntityHandle(body.ReadInt32()))); break;
                case OperandType.InlineSwitch: var n = body.ReadInt32(); body.Offset += n * 4; break;
                case OperandType.InlineI8 or OperandType.InlineR: body.Offset += 8; break;
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar: body.Offset += 1; break;
                case OperandType.InlineVar: body.Offset += 2; break;
                default: body.Offset += 4; break;
            }
        }
        return calls;
    }

    /// <summary>Short names of types and called methods. A value that may be missing (double?) counts as the value.</summary>
    private sealed class Names(MetadataReader data) : ISignatureTypeProvider<string, object?>
    {
        public string Of(TypeDefinition type) =>
            (type.GetDeclaringType() is { IsNil: false } outer ? Of(data.GetTypeDefinition(outer)) + "." : "") + data.GetString(type.Name);

        /// <summary>Type, method, what it takes, and what its generic types are here; null when it is not a library's method.</summary>
        public (string On, string Called, IReadOnlyList<string> Takes, IReadOnlyList<string> Of)? Call(EntityHandle token)
        {
            IReadOnlyList<string> of = [];
            if (token.Kind == HandleKind.MethodSpecification)
            {
                var spec = data.GetMethodSpecification((MethodSpecificationHandle)token);
                of = spec.DecodeSignature(this, null);
                token = spec.Method;
            }
            if (token.Kind != HandleKind.MemberReference) return null;
            var member = data.GetMemberReference((MemberReferenceHandle)token);
            if (member.GetKind() != MemberReferenceKind.Method) return null;
            string on;
            switch (member.Parent.Kind)
            {
                case HandleKind.TypeReference: on = data.GetString(data.GetTypeReference((TypeReferenceHandle)member.Parent).Name); break;
                case HandleKind.TypeSpecification:
                    var full = data.GetTypeSpecification((TypeSpecificationHandle)member.Parent).DecodeSignature(this, null);
                    var open = full.IndexOf('<', StringComparison.Ordinal);
                    on = open < 0 ? full : full[..open];
                    if (open >= 0 && of.Count == 0) of = full[(open + 1)..^1].Split(',');
                    break;
                default: return null;
            }
            return (on, data.GetString(member.Name), member.DecodeMethodSignature(this, null).ParameterTypes, of);
        }

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeReference(handle).Name);
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, context);
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            genericType == "Nullable`1" ? typeArguments[0] : genericType is "IComparer`1" or "Comparison`1" or "IEnumerable`1" or "Func`2" ? genericType : $"{genericType}<{string.Join(',', typeArguments)}>";
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[,]";
        public string GetByReferenceType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPinnedType(string elementType) => elementType;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "method";
        public string GetGenericMethodParameter(object? context, int index) => $"!!{index}";
        public string GetGenericTypeParameter(object? context, int index) => $"!{index}";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
    }

#pragma warning disable CA1304, CA1305, CA1310, CA1311 // wrong on purpose
    /// <summary>One of each, for the check to find.</summary>
    public static class Wrong
    {
        public static string Number(double x) => $"{x:0.0} s";
        public static string MaybeNumber(double? x) => $"{x} s";
        public static string Date(DateTimeOffset x) => x.ToString("d");
        public static string Added(float x) => "about " + x;
        public static string Joined(double[] x) => string.Join(", ", x);
        public static double Read(string x) => double.Parse(x);
        public static bool TryRead(string x) => double.TryParse(x, out _);
        public static string Small(string x) => x.ToLower();
        public static char Capital(char x) => char.ToUpper(x);
        public static bool Begins(string x) => x.StartsWith("ab");
        public static int Where(string x) => x.IndexOf("ab");
        public static int Before(string x, string y) => string.Compare(x, y);
        public static List<string> InOrder(IEnumerable<string> x) => [.. x.Order()];
        public static List<int> ByWord(IEnumerable<int> x, Func<int, string> word) => [.. x.OrderBy(n => n).ThenBy(word)];
        public static void Sort(List<string> x) => x.Sort();
        public static string Formatted(object x) => string.Format("{0}", x);
        public static string Nested(double x, string y) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x} {y}") + $"{y} {x}";
    }

    /// <summary>The same things done right, and what is the same everywhere.</summary>
    public static class Right
    {
        public static string Number(double x) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x:0.0} s");
        public static string Whole(int x, string y) => $"{x} of {y}";
        public static double Read(string x) => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture);
        public static string Small(string x) => x.ToLowerInvariant();
        public static bool Begins(string x) => x.StartsWith('a') || x.StartsWith("ab", StringComparison.Ordinal);
        public static bool Has(string x) => x.Contains("ab");
        public static List<string> InOrder(IEnumerable<string> x) => [.. x.Order(StringComparer.Ordinal)];
        public static List<string> ByLength(IEnumerable<string> x) => [.. x.OrderBy(w => w.Length)];
    }
#pragma warning restore CA1304, CA1305, CA1310, CA1311
}
