using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

/// <summary>
/// A port never drops part of its input without a message: a parameter type it cannot carry is VER210 at the parameter
/// (docs/decisions/0012, #363).
/// </summary>
public class InboundPortRefusalTests
{
    private static (Compilation Output, ImmutableArray<Diagnostic> Generator, Diagnostic[] Errors) Compile(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "PortRefusal_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "Domain.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));
        CSharpGeneratorDriver
            .Create([new TypeAliasGenerator().AsSourceGenerator(), new InboundPortGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return (output, diagnostics, output.GetDiagnostics().Where(static d => d.Severity is DiagnosticSeverity.Error).ToArray());
    }

    private static string Program(string parameterType, string declarations = "", string modifier = "") => $$"""
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Domain;

        {{declarations}}

        public static unsafe class Engine
        {
            [InboundPort]
            public static int Read({{modifier}}{{parameterType}} p) => {{(modifier == "out " ? "p = default" : "0")}};
        }
        """;

    private static Assembly Load(Compilation output)
    {
        using var stream = new MemoryStream();
        var emitted = output.Emit(stream);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        return new AssemblyLoadContext(name: null, isCollectible: true).LoadFromStream(stream);
    }

    private static void AssertRefused(string parameterType, string declarations, string modifier, params string[] mentions)
    {
        var (output, diagnostics, errors) = Compile(Program(parameterType, declarations, modifier));
        var refusal = Assert.Single(diagnostics);
        Assert.Equal("VER210", refusal.Id);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Equal("p", refusal.Location.SourceTree!.GetText().ToString(refusal.Location.SourceSpan));
        var message = refusal.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Fix:", message, StringComparison.Ordinal);
        Assert.All(mentions, m => Assert.Contains(m, message, StringComparison.Ordinal));
        Assert.Empty(errors);
        Assert.Null(output.GetTypeByMetadataName("Domain.EnginePort"));
    }

    [Theory]
    [InlineData("int[]", "", "ImmutableArray<")]
    [InlineData("List<int>", "", "ImmutableList<")]
    [InlineData("Dictionary<string, int>", "", "ImmutableDictionary<")]
    [InlineData("HashSet<int>", "", "ImmutableHashSet<")]
    [InlineData("IEnumerable<int>", "", "ImmutableList<")]
    [InlineData("IReadOnlyDictionary<int, int>", "", "ImmutableDictionary<")]
    [InlineData("System.Collections.IEnumerable", "", "ImmutableList<")]
    [InlineData("object", "", "concrete type")]
    [InlineData("dynamic", "", "concrete type")]
    [InlineData("System.Array", "", "ImmutableArray<")]
    [InlineData("System.Uri", "", "record")]
    [InlineData("System.Version", "", "record")]
    [InlineData("System.Numerics.BigInteger", "", "record")]
    [InlineData("(int A, string B)", "", "record")]
    [InlineData("System.Action", "", "record")]
    [InlineData("IThing", "public interface IThing { }", "record")]
    [InlineData("Base", "public abstract class Base { }", "record")]
    [InlineData("Hidden", "public sealed class Hidden { private Hidden() { } }", "constructor")]
    [InlineData("Money", "public sealed class Money { public decimal Amount { get; private set; } }", "constructor")]
    [InlineData("Box", "public sealed class Box { public int Count; }", "Count")]
    [InlineData("Cart", "public sealed class Cart { public int Id { get; init; } public List<int> Items { get; } = new(); }", "Cart.Items")]
    [InlineData("Outer", "public sealed record Outer(ImmutableList<int[]> Rows);", "p.Rows[]")]
    [InlineData("ImmutableList<object>", "", "p[]")]
    [InlineData("ImmutableDictionary<int, List<int>>", "", "p.Value")]
    [InlineData("Result<List<int>, string>", "", "p.Value")]
    [InlineData("Result<int, Exception>", "", "p.Error")]
    [InlineData("int[]?", "", "ImmutableArray<")]
    [InlineData("Shape", "public abstract record Shape { public sealed record Odd(int[] Sides) : Shape; }", "p.Odd.Sides")]
    public void AParameterAPortCannotCarry_IsVER210AtTheParameter(string type, string declarations, string mention) =>
        AssertRefused(type, declarations, "", mention);

    [Theory]
    [InlineData("ref ")]
    [InlineData("out ")]
    public void AByReferenceParameter_IsRefused(string modifier) => AssertRefused("int", "", modifier, "by value");

    [Fact]
    public void APointerParameter_IsRefused() => AssertRefused("int*", "", "", "concrete type");

    [Fact]
    public void OtherPortsOfTheClass_AreStillWritten()
    {
        var (output, diagnostics, errors) = Compile("""
            using Verifiable.Contracts;
            public static class Engine
            {
                [InboundPort] public static int Bad(int[] rows) => 0;
                [InboundPort] public static int Good(int x) => x;
            }
            """);
        Assert.Equal("VER210", Assert.Single(diagnostics).Id);
        Assert.Empty(errors);
        Assert.Equal(["Good"], output.GetTypeByMetadataName("EnginePort")!.GetMembers().OfType<IMethodSymbol>().Select(m => m.Name), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("Child", "public record Parent { public string Name { get; init; } = \"\"; } public sealed record Child : Parent { public int Age { get; init; } }", """{"Name":"Ann","Age":3}""")]
    [InlineData("Shape", "public abstract record Shape { public string Name { get; init; } = \"\"; public sealed record Dot(int Age) : Shape; }", """{"Kind":"Dot","Dot":{"Name":"Ann","Age":3}}""")]
    public void InheritedProperties_AreCarried(string type, string declarations, string json)
    {
        var (output, diagnostics, errors) = Compile(Program(type, declarations)
            .Replace("public static int Read(", $"public static Domain.{type} Read(", StringComparison.Ordinal)
            .Replace(" p) => 0;", " p) => p;", StringComparison.Ordinal));
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        dynamic result = port.Invoke(null, [JsonSerializer.Deserialize(json, port.GetParameters()[0].ParameterType)])!;
        Assert.True((bool)result.IsValid);
        Assert.Equal("Ann", (string)result.Value.Name);
    }

    // ---- every kind of parameter type is carried or refused ----

    /// <summary>A parameter type for each wire type of the generator's table, with a raw JSON form of it that is good.</summary>
    private static readonly Dictionary<string, (string Type, string Json)> WireSamples = new(StringComparer.Ordinal)
    {
        ["System.Guid"] = ("System.Guid", "\"0f8fad5b-d9cb-469f-a165-70867728950e\""),
        ["System.DateTimeOffset"] = ("System.DateTimeOffset", "\"2026-01-02T03:04:05+00:00\""),
        ["System.DateOnly"] = ("System.DateOnly", "\"2026-01-02\""),
        ["System.TimeOnly"] = ("System.TimeOnly", "\"03:04:05\""),
        ["System.TimeSpan"] = ("System.TimeSpan", "\"01:02:03\""),
        ["System.Half"] = ("System.Half", "1"),
        ["System.Int128"] = ("System.Int128", "1"),
        ["System.UInt128"] = ("System.UInt128", "1"),
        ["System.Index"] = ("System.Index", ""),
        ["System.Range"] = ("System.Range", ""),
        ["System.ReadOnlyMemory<T>"] = ("ReadOnlyMemory<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableList<T>"] = ("ImmutableList<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableArray<T>"] = ("ImmutableArray<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableHashSet<T>"] = ("ImmutableHashSet<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableSortedSet<T>"] = ("ImmutableSortedSet<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableStack<T>"] = ("ImmutableStack<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableQueue<T>"] = ("ImmutableQueue<int>", "[1]"),
        ["System.Collections.Immutable.IImmutableList<T>"] = ("IImmutableList<int>", "[1]"),
        ["System.Collections.Generic.IReadOnlyList<T>"] = ("IReadOnlyList<int>", "[1]"),
        ["System.Collections.Immutable.ImmutableDictionary<TKey, TValue>"] = ("ImmutableDictionary<string, int>", """{"a":1}"""),
        ["System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>"] = ("ImmutableSortedDictionary<string, int>", """{"a":1}"""),
        ["System.Collections.Generic.KeyValuePair<TKey, TValue>"] = ("KeyValuePair<string, int>", """{"Key":"a","Value":1}"""),
    };

    /// <summary>A parameter type for each way the generator carries one.</summary>
    private static readonly Dictionary<string, (string Type, string Declarations, string Json)> KindSamples = new(StringComparer.Ordinal)
    {
        ["ScalarOrKnownBcl"] = ("int", "", "1"),
        ["String"] = ("string", "", "\"a\""),
        ["Enum"] = ("E", "public enum E { A, B }", "1"),
        ["Constrained"] = ("Id", "[TypeAlias<int>(\"Positive.\")] public readonly partial record struct Id { public static bool IsValid(int v) => v > 0; }", "1"),
        ["NullableValue"] = ("int?", "", "1"),
        ["NullableReference"] = ("string?", "", "\"a\""),
        ["Collection"] = ("ImmutableList<int>", "", "[1]"),
        ["ReadOnlyMemory"] = ("ReadOnlyMemory<char>", "", "\"a\""),
        ["Composite"] = ("R", "public sealed record R(int X);", """{"X":1}"""),
        ["ClosedUnion"] = ("U", "public abstract record U { public sealed record A(int X) : U; }", """{"Kind":"A","A":{"X":1}}"""),
        ["Result"] = ("Result<int, string>", "", """{"IsSuccess":true,"Value":1}"""),
    };

    private static void AssertCarried(string type, string declarations, string json)
    {
        var (output, diagnostics, errors) = Compile(Program(type, declarations));
        Assert.Empty(diagnostics);
        Assert.Empty(errors);
        var port = Load(output).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        var rawType = port.GetParameters()[0].ParameterType;
        // Index and Range have no JSON form of their own: their default is passed.
        var raw = json.Length == 0 ? Activator.CreateInstance(rawType) : JsonSerializer.Deserialize(json, rawType);
        dynamic result = port.Invoke(null, [raw])!;
        Assert.True((bool)result.IsValid, type);
    }

    [Fact]
    public void EveryWireTypeOfTheGenerator_IsCarried()
    {
        var table = (IDictionary)typeof(InboundPortGenerator).Assembly.GetType("Verifiable.Generators.TypeRefHelper")!
            .GetField("WireTypes", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        foreach (string name in table.Keys)
        {
            Assert.True(WireSamples.ContainsKey(name), "No sample for the wire type " + name);
            AssertCarried(WireSamples[name].Type, "", WireSamples[name].Json);
        }
    }

    [Fact]
    public void EveryShapeKindOfTheGenerator_HasASampleThatIsCarried()
    {
        var kinds = typeof(InboundPortGenerator).GetNestedType("TypeShapeKind", BindingFlags.NonPublic)!;
        foreach (var kind in Enum.GetNames(kinds))
        {
            Assert.True(KindSamples.ContainsKey(kind), "No sample for the shape kind " + kind);
            var (type, declarations, json) = KindSamples[kind];
            AssertCarried(type, declarations, json);
        }
    }

    /// <summary>Every type the compiler knows by name, which the generator once passed through as it was.</summary>
    [Fact]
    public void EverySpecialType_IsCarriedOrRefused()
    {
        var probe = CSharpCompilation.Create("probe", references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var seen = 0;
        foreach (var special in Enum.GetValues<SpecialType>().Distinct().Where(s => s != SpecialType.None))
        {
            var symbol = probe.GetSpecialType(special);
            if (symbol.TypeKind == TypeKind.Error)
            {
                continue;
            }

            var arguments = symbol.Arity == 0 ? string.Empty : "<" + string.Join(", ", Enumerable.Repeat("int", symbol.Arity)) + ">";
            var type = "global::" + symbol.ContainingNamespace.ToDisplayString() + "." + symbol.Name + arguments;
            var source = Program(type);
            if (Compile(source.Replace("[InboundPort]", string.Empty, StringComparison.Ordinal)).Errors.Length > 0)
            {
                continue; // Not a type a parameter can have (void, a static class, an internal type).
            }

            seen++;
            var (output, diagnostics, errors) = Compile(source);
            Assert.True(errors.Length == 0, type + ": " + string.Join('\n', errors.Select(e => e.ToString())));
            var carried = output.GetTypeByMetadataName("Domain.EnginePort") is not null;
            Assert.True(carried ? diagnostics.IsEmpty : diagnostics is [{ Id: "VER210" }], type + ": " + string.Join('\n', diagnostics));
        }

        Assert.True(seen > 30, seen.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
