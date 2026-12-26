using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

[JsonSerializable(typeof(RawResult<long?, string>))]
internal sealed partial class RawResultJsonContext : JsonSerializerContext;

/// <summary>An <c>[InboundPort]</c> port carries a <c>Result</c>: docs/decisions/0012 (#419).</summary>
public class InboundPortResultTests
{
    private const string Domain = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Domain;

        [TypeAlias<int>("Positive IDs only.")]
        public readonly partial record struct ItemId { public static bool IsValid(int v) => v > 0; }

        public enum Why { Missing = 1, Late = 2 }

        public sealed record Square(int Side)
        {
            [Invariant("A side is positive.")]
            public bool Positive => Side > 0;
        }

        public sealed record Envelope(Result<ItemId, Why> Outcome, ImmutableList<Result<Square, string>> Items);

        public static class Engine
        {
            [InboundPort]
            public static Result<long, string> Echo(Result<long, string> r) => r;

            [InboundPort]
            public static Result<Square, string> Shape(Result<Square, string> r) => r;

            [InboundPort]
            public static Result<ItemId, Why> Id(Result<ItemId, Why> r) => r;

            [InboundPort]
            public static Result<string?, int?> Maybe(Result<string?, int?> r) => r;

            [InboundPort]
            public static Result<int, string>? Optional(Result<int, string>? r) => r;

            [InboundPort]
            public static ImmutableDictionary<int, Result<int, string>> Map(ImmutableDictionary<int, Result<int, string>> map) => map;

            [InboundPort]
            public static Envelope Wrap(Envelope e) => e;

            [InboundPort]
            public static Result<Result<int, string>, ImmutableList<ItemId>> Nest(Result<Result<int, string>, ImmutableList<ItemId>> r) => r;

            [InboundPort]
            public static int Guarded(Result<int, string> r)
            {
                Spec.Requires(!r.IsSuccess || r.Value < 10, "Small values only.");
                return 0;
            }
        }
        """;

    private const string OneResult = """
        using Verifiable.Contracts;

        namespace Domain;

        public static class Engine
        {
            [InboundPort]
            public static Result<int, string> Read(Result<int, string> r) => r;
        }
        """;

    private static readonly Lazy<Assembly> Built = new(static () => Build(Domain));

    private static Assembly Build(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "PortResult_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions, path: "Domain.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver
            .Create([new TypeAliasGenerator().AsSourceGenerator(), new InboundPortGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        var diagnostics = generatorDiagnostics.AddRange(output.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning && !string.Equals(d.Id, "CS1701", StringComparison.Ordinal)));
        Assert.True(diagnostics.IsEmpty, string.Join('\n', diagnostics));
        using var stream = new MemoryStream();
        var emitted = output.Emit(stream);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        return new AssemblyLoadContext(name: null, isCollectible: true).LoadFromStream(stream);
    }

    private static MethodInfo Port(string name) => Built.Value.GetType("Domain.EnginePort")!.GetMethod(name)!;

    /// <summary>Calls the port with its raw argument read from JSON, as a shell would.</summary>
    private static dynamic Call(string method, string json)
    {
        var port = Port(method);
        var raw = JsonSerializer.Deserialize(json, port.GetParameters()[0].ParameterType);
        return port.Invoke(null, [raw])!;
    }

    private static string[] Fields(dynamic result) =>
        ((ImmutableArray<ContractViolation>)result.Violations).Select(v => v.Field).ToArray();

    private static object Ok(dynamic result)
    {
        Assert.True((bool)result.IsValid, string.Join(';', (ImmutableArray<ContractViolation>)result.Violations));
        return (object)result.Value;
    }

    [Fact]
    public void OneResultParameter_KeepsTheCallersValue()
    {
        var port = Build(OneResult).GetType("Domain.EnginePort")!.GetMethod("Read")!;
        var raw = JsonSerializer.Deserialize("""{"IsSuccess":true,"Value":7}""", port.GetParameters()[0].ParameterType);
        Assert.Equal(Result<int, string>.Ok(7), (Result<int, string>)Ok(port.Invoke(null, [raw])!));
    }

    [Fact]
    public void SuccessValueAndError_PassThrough()
    {
        var success = (Result<long, string>)Ok(Call("Echo", """{"IsSuccess":true,"Value":7}"""));
        Assert.Equal(Result<long, string>.Ok(7), success);
        var failure = (Result<long, string>)Ok(Call("Echo", """{"IsSuccess":false,"Error":"no"}"""));
        Assert.Equal(Result<long, string>.Fail("no"), failure);
    }

    [Theory]
    [InlineData("null", new[] { "r" })]
    [InlineData("{}", new[] { "r.IsSuccess" })]
    [InlineData("""{"Value":7}""", new[] { "r.IsSuccess" })]
    [InlineData("""{"Error":"no"}""", new[] { "r.IsSuccess" })]
    [InlineData("""{"IsSuccess":true}""", new[] { "r.Value" })]
    [InlineData("""{"IsSuccess":false}""", new[] { "r.Error" })]
    [InlineData("""{"IsSuccess":true,"Value":7,"Error":"no"}""", new[] { "r.Error" })]
    [InlineData("""{"IsSuccess":false,"Value":7,"Error":"no"}""", new[] { "r.Value" })]
    [InlineData("""{"IsSuccess":true,"Error":"no"}""", new[] { "r.Error", "r.Value" })]
    [InlineData("""{"IsSuccess":false,"Value":7}""", new[] { "r.Value", "r.Error" })]
    public void ARawFormTheDomainCannotSay_IsAViolation(string json, string[] fields)
    {
        dynamic result = Call("Echo", json);
        Assert.False((bool)result.IsValid);
        Assert.Equal(fields, (string[])Fields(result));
    }

    [Theory]
    [InlineData("Shape", """{"IsSuccess":true,"Value":{"Side":0}}""", "r.Value")]
    [InlineData("Shape", """{"IsSuccess":false,"Error":null}""", "r.Error")]
    [InlineData("Id", """{"IsSuccess":true,"Value":0}""", "r.Value")]
    [InlineData("Id", """{"IsSuccess":false,"Error":9}""", "r.Error")]
    [InlineData("Optional", """{"IsSuccess":true}""", "r.Value")]
    [InlineData("Guarded", """{"IsSuccess":true,"Value":11}""", "requires")]
    public void ThePayloadThatIsPresent_IsChecked(string method, string json, string field)
    {
        dynamic result = Call(method, json);
        Assert.False((bool)result.IsValid);
        Assert.Contains(field, (string[])Fields(result), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("Shape", """{"IsSuccess":true,"Value":{"Side":2}}""")]
    [InlineData("Shape", """{"IsSuccess":false,"Error":"bad"}""")]
    [InlineData("Id", """{"IsSuccess":true,"Value":3}""")]
    [InlineData("Id", """{"IsSuccess":false,"Error":2}""")]
    [InlineData("Maybe", """{"IsSuccess":true}""")]
    [InlineData("Maybe", """{"IsSuccess":true,"Value":"x"}""")]
    [InlineData("Maybe", """{"IsSuccess":false}""")]
    [InlineData("Maybe", """{"IsSuccess":false,"Error":4}""")]
    [InlineData("Optional", "null")]
    [InlineData("Optional", """{"IsSuccess":true,"Value":1}""")]
    [InlineData("Guarded", """{"IsSuccess":false,"Error":"e"}""")]
    [InlineData("Nest", """{"IsSuccess":true,"Value":{"IsSuccess":false,"Error":"e"}}""")]
    [InlineData("Nest", """{"IsSuccess":false,"Error":[1,2]}""")]
    public void AGoodRawForm_IsAccepted(string method, string json) => Ok(Call(method, json));

    [Fact]
    public void ANullResultOfARequiredParameter_IsNeverADefaultStruct()
    {
        // default(Result) is a failure with no error. No raw form makes one where the error is required: a missing
        // result, or an empty one, is a violation.
        Assert.False((bool)Call("Shape", "null").IsValid);
        Assert.False((bool)Call("Shape", "{}").IsValid);
        Assert.Null(Ok(Call("Optional", "null")) as object);
    }

    [Fact]
    public void ResultsInsideARecordACollectionAndAnotherResult_AreChecked()
    {
        Ok(Call("Map", """{"1":{"IsSuccess":true,"Value":5},"2":{"IsSuccess":false,"Error":"e"}}"""));
        Assert.Equal(["map[1].Value"], (string[])Fields(Call("Map", """{"1":{"IsSuccess":true}}""")));
        Assert.Equal(["map[1]"], (string[])Fields(Call("Map", """{"1":null}""")));
        dynamic envelope = Ok(Call("Wrap", """{"Outcome":{"IsSuccess":true,"Value":4},"Items":[{"IsSuccess":true,"Value":{"Side":1}}]}"""));
        Assert.True((bool)envelope.Outcome.IsSuccess);
        Assert.Single(((IEnumerable)envelope.Items).Cast<object>());
        Assert.Equal(
            ["e.Outcome.Value", "e.Items[0].Value"],
            (string[])Fields(Call("Wrap", """{"Outcome":{"IsSuccess":true,"Value":-1},"Items":[{"IsSuccess":true,"Value":{"Side":0}}]}""")));
        Assert.Equal(["e.Outcome"], (string[])Fields(Call("Wrap", """{"Items":[]}""")));
        Assert.Equal(["r.Value.Value"], (string[])Fields(Call("Nest", """{"IsSuccess":true,"Value":{"IsSuccess":true}}""")));
        Assert.Equal(["r.Error[0]"], (string[])Fields(Call("Nest", """{"IsSuccess":false,"Error":[0]}""")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RawResult_RoundTripsThroughJson_ReflectionAndSourceGenerated(bool sourceGenerated)
    {
        foreach (var raw in new[]
        {
            new RawResult<long?, string> { IsSuccess = true, Value = 7 },
            new RawResult<long?, string> { IsSuccess = false, Error = "no" },
        })
        {
            var back = sourceGenerated
                ? JsonSerializer.Deserialize(
                    JsonSerializer.Serialize(raw, RawResultJsonContext.Default.RawResultNullableInt64String),
                    RawResultJsonContext.Default.RawResultNullableInt64String)!
                : JsonSerializer.Deserialize<RawResult<long?, string>>(JsonSerializer.Serialize(raw))!;
            Assert.Equal((raw.IsSuccess, raw.Value, raw.Error), (back.IsSuccess, back.Value, back.Error));
            dynamic result = Port("Echo").Invoke(null, [back])!;
            var carried = (Result<long, string>)Ok(result);
            Assert.Equal((raw.IsSuccess, raw.Value ?? 0L, raw.Error), (carried.IsSuccess, carried.Value, carried.Error));
        }
    }
}
