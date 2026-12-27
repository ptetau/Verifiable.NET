using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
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

public class InboundPortGeneratorTests
{
    private static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics, string Generated) Compile(params string[] sources)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = sources.Select((s, i) => CSharpSyntaxTree.ParseText(s, parseOptions, path: $"Source{i}.cs")).ToArray();
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "InboundPortGenTest_" + Guid.NewGuid().ToString("N"),
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new TypeAliasGenerator().AsSourceGenerator(), new InboundPortGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiags);

        var generated = string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));
        var allDiags = genDiags.AddRange(output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Id != "CS1701"));
        return (output, allDiags, generated);
    }

    private static Assembly Load(params string[] sources)
    {
        var (output, diags, generated) = Compile(sources);
        Assert.True(diags.IsEmpty, string.Join("\n", diags) + "\n" + generated);
        using var ms = new MemoryStream();
        var emit = output.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        ms.Position = 0;
        return new AssemblyLoadContext(null, isCollectible: true).LoadFromStream(ms);
    }

    [Fact]
    public void NonNullableAndNonDefaultCollections_RejectExplicitNull_WhileNullableAllowsNull()
    {
        var asm = Load("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;

            namespace Domain;

            public sealed record Batch(
                ImmutableList<int> RequiredList,
                [property: NonDefault] ImmutableArray<string> RequiredArray,
                ImmutableList<int>? OptionalList,
                ImmutableArray<int>? OptionalArray);

            public static class BatchEngine
            {
                [InboundPort]
                public static Batch Accept(Batch batch) => batch;
            }
            """);

        var rawType = asm.GetType("Domain.RawBatch")!;
        var portType = asm.GetType("Domain.BatchEnginePort")!;
        var accept = portType.GetMethod("Accept")!;

        // Default-constructed RawBatch uses `= new();` for required collections and null for optional ones.
        var defaultRaw = Activator.CreateInstance(rawType)!;
        dynamic okDefault = accept.Invoke(null, [defaultRaw])!;
        Assert.True((bool)okDefault.IsValid);
        Assert.Null(okDefault.Value.OptionalList);
        Assert.Null(okDefault.Value.OptionalArray);
        Assert.Empty((IEnumerable<int>)okDefault.Value.RequiredList);
        Assert.False(((ImmutableArray<string>)okDefault.Value.RequiredArray).IsDefault);

        // Explicit null on required list and [NonDefault] array is rejected with ContractViolations.
        var nullRaw = Activator.CreateInstance(rawType)!;
        rawType.GetProperty("RequiredList")!.SetValue(nullRaw, null);
        rawType.GetProperty("RequiredArray")!.SetValue(nullRaw, null);
        dynamic bad = accept.Invoke(null, [nullRaw])!;
        Assert.False((bool)bad.IsValid);
        var violations = (ImmutableArray<ContractViolation>)bad.Violations;
        Assert.Contains(violations, v => v.Field == "batch.RequiredList" && v.Predicate == "!= null");
        Assert.Contains(violations, v => v.Field == "batch.RequiredArray" && v.Predicate == "!= null");
    }

    private static readonly Lazy<Assembly> Guarded = new(static () => Load("""
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Domain;

        public enum Color { Red = 1, Green = 2 }

        public static class Guards
        {
            [InboundPort]
            public static int Order(int quantity)
            {
                Spec.Requires(quantity >= 1, "At least one.");
                return quantity;
            }

            [InboundPort]
            public static Color Paint(Color color) => color;

            [InboundPort]
            public static int Tag([NonDefault] ImmutableList<int>? tags) => 1;
        }
        """));

    /// <summary>The port is run, not read: it refuses what breaks the method's contract, and lets the close good input through.</summary>
    [Theory]
    [InlineData("Order", 0, 1, "quantity >= 1")]
    [InlineData("Paint", 7, 2, "Enum.IsDefined")]
    [InlineData("Tag", null, 1, "!= null")]
    public void APort_RefusesAnInputThatBreaksTheContract(string port, int? bad, int good, string predicate)
    {
        var method = Guarded.Value.GetType("Domain.GuardsPort")!.GetMethod(port)!;
        var parameter = method.GetParameters()[0].ParameterType;
        object? Raw(int? value) => value switch
        {
            null => null,
            { } number when parameter.IsEnum => Enum.ToObject(parameter, number),
            { } number when parameter == typeof(int) => number,
            { } number => new List<int> { number },
        };

        dynamic refused = method.Invoke(null, [Raw(bad)])!;
        dynamic accepted = method.Invoke(null, [Raw(good)])!;

        Assert.False((bool)refused.IsValid);
        Assert.Equal(predicate, Assert.Single((ImmutableArray<ContractViolation>)refused.Violations).Predicate);
        Assert.True((bool)accepted.IsValid);
    }

    [Fact]
    public void NullableComposite_ExpandedCollections_AndReadOnlyMemory_MarshalCorrectly()
    {
        var asm = Load("""
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using Verifiable.Contracts;

            namespace Domain;

            [TypeAlias<int>("Positive IDs only.")]
            public readonly partial record struct ItemId { public static bool IsValid(int v) => v > 0; }

            public sealed record Note(string Text);

            public sealed record WarehouseEnvelope(
                Note? OptionalNote,
                ImmutableSortedSet<ItemId> SortedIds,
                ImmutableSortedDictionary<ItemId, int> SortedMap,
                ImmutableStack<int> Stack,
                ImmutableQueue<int> Queue,
                IImmutableList<int> ImmList,
                IReadOnlyList<int> ReadOnlyList,
                ReadOnlyMemory<char> Label,
                ReadOnlyMemory<int> Measurements,
                ReadOnlyMemory<char>? OptionalTag);

            public static class WarehouseEngine
            {
                [InboundPort]
                public static WarehouseEnvelope Echo(WarehouseEnvelope env) => env;
            }
            """);

        var envRawType = asm.GetType("Domain.RawWarehouseEnvelope")!;
        var noteRawType = asm.GetType("Domain.RawNote")!;
        var portType = asm.GetType("Domain.WarehouseEnginePort")!;
        var echo = portType.GetMethod("Echo")!;

        var raw = Activator.CreateInstance(envRawType)!;
        envRawType.GetProperty("OptionalNote")!.SetValue(raw, null);
        envRawType.GetProperty("SortedIds")!.SetValue(raw, new List<int> { 5, 2, 5 });
        envRawType.GetProperty("SortedMap")!.SetValue(raw, new Dictionary<int, int> { [2] = 20, [1] = 10 });
        envRawType.GetProperty("Stack")!.SetValue(raw, new List<int> { 10, 20, 30 });
        envRawType.GetProperty("Queue")!.SetValue(raw, new List<int> { 100, 200 });
        envRawType.GetProperty("ImmList")!.SetValue(raw, new List<int> { 7, 8 });
        envRawType.GetProperty("ReadOnlyList")!.SetValue(raw, new List<int> { 9 });
        envRawType.GetProperty("Label")!.SetValue(raw, "ABC");
        envRawType.GetProperty("Measurements")!.SetValue(raw, new List<int> { 1, 2, 3 });
        envRawType.GetProperty("OptionalTag")!.SetValue(raw, null);

        dynamic ok = echo.Invoke(null, [raw])!;
        Assert.True((bool)ok.IsValid);
        Assert.Null(ok.Value.OptionalNote);
        Assert.Null(ok.Value.OptionalTag);
        Assert.Equal("ABC", ((ReadOnlyMemory<char>)ok.Value.Label).ToString());
        Assert.Equal(new[] { 1, 2, 3 }, ((ReadOnlyMemory<int>)ok.Value.Measurements).ToArray());
        // Stack preserves top-first order (10 on top).
        Assert.Equal(10, ((ImmutableStack<int>)ok.Value.Stack).Peek());
        Assert.Equal(100, ((ImmutableQueue<int>)ok.Value.Queue).Peek());
        Assert.Equal(2, ((IImmutableList<int>)ok.Value.ImmList).Count);
        Assert.Single((IReadOnlyList<int>)ok.Value.ReadOnlyList);

        // Non-null OptionalNote validates recursively, and null Label is rejected.
        var noteRaw = Activator.CreateInstance(noteRawType)!;
        noteRawType.GetProperty("Text")!.SetValue(noteRaw, null);
        envRawType.GetProperty("OptionalNote")!.SetValue(raw, noteRaw);
        envRawType.GetProperty("Label")!.SetValue(raw, null);
        dynamic bad = echo.Invoke(null, [raw])!;
        Assert.False((bool)bad.IsValid);
        var violations = (ImmutableArray<ContractViolation>)bad.Violations;
        Assert.Contains(violations, v => v.Field == "env.OptionalNote.Text");
        Assert.Contains(violations, v => v.Field == "env.Label");
    }

    [Fact]
    public void ClosedRecordUnion_MarshalsCases_AndValidatesKindAndInvariants()
    {
        var asm = Load("""
            using Verifiable.Contracts;

            namespace Billing;

            [TypeAlias<string>("Last 4 digits required.")]
            public readonly partial record struct Last4 { public static bool IsValid(string v) => v is { Length: 4 }; }

            public abstract record PaymentMethod
            {
                private PaymentMethod() { }
                public sealed record Card(Last4 Digits) : PaymentMethod;
                public sealed record Cash() : PaymentMethod;
            }

            public static class CheckoutEngine
            {
                [InboundPort]
                public static PaymentMethod Accept(PaymentMethod method) => method;
            }
            """);

        var rawUnionType = asm.GetType("Billing.RawPaymentMethod")!;
        var rawCardType = asm.GetType("Billing.RawPaymentMethod_Card")!;
        var rawCashType = asm.GetType("Billing.RawPaymentMethod_Cash")!;
        var portType = asm.GetType("Billing.CheckoutEnginePort")!;
        var accept = portType.GetMethod("Accept")!;

        var rawCard = Activator.CreateInstance(rawCardType)!;
        rawCardType.GetProperty("Digits")!.SetValue(rawCard, "4242");
        var unionCard = Activator.CreateInstance(rawUnionType)!;
        rawUnionType.GetProperty("Kind")!.SetValue(unionCard, "Card");
        rawUnionType.GetProperty("Card")!.SetValue(unionCard, rawCard);
        dynamic okCard = accept.Invoke(null, [unionCard])!;
        Assert.True((bool)okCard.IsValid);
        Assert.Equal("Card", okCard.Value.GetType().Name);

        var unionCash = Activator.CreateInstance(rawUnionType)!;
        rawUnionType.GetProperty("Kind")!.SetValue(unionCash, "cash");
        rawUnionType.GetProperty("Cash")!.SetValue(unionCash, Activator.CreateInstance(rawCashType)!);
        dynamic okCash = accept.Invoke(null, [unionCash])!;
        Assert.True((bool)okCash.IsValid);
        Assert.Equal("Cash", okCash.Value.GetType().Name);

        // Unknown Kind produces a clear violation.
        var badKind = Activator.CreateInstance(rawUnionType)!;
        rawUnionType.GetProperty("Kind")!.SetValue(badKind, "Crypto");
        dynamic fail = accept.Invoke(null, [badKind])!;
        Assert.False((bool)fail.IsValid);
        var violations = (ImmutableArray<ContractViolation>)fail.Violations;
        Assert.Contains(violations, v => v.Field == "method.Kind" && v.Message.Contains("Crypto"));
    }

    [Fact]
    public void MarshalResult_ToValidationErrorsAndValidationProblem_FormatRfc7807()
    {
        var failed = MarshalResult<int>.Fail(
            new ContractViolation("amount", "> 0", "Must be positive."),
            new ContractViolation("amount", "> 0", "Must be positive."),
            new ContractViolation("amount", "<= 100", "Exceeds limit."),
            new ContractViolation(string.Empty, "false", "Payload invalid."));

        var errors = failed.ToValidationErrors();
        Assert.Equal(["Must be positive.", "Exceeds limit."], errors["amount"]);
        Assert.Equal(["Payload invalid."], errors["$"]);

        var problem = failed.ToValidationProblem(title: "Bad request");
        Assert.Equal(400, problem.Status);
        Assert.Equal("Bad request", problem.Title);
        var json = JsonSerializer.Serialize(problem);
        Assert.Contains("\"amount\"", json);
        Assert.Contains("\"$\"", json);
    }

    [Fact]
    public void IncrementalPipeline_CachesUnchangedGatesAndPorts_WhenUnrelatedSourceChanges()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        const string portSource = """
            using Verifiable.Contracts;
            namespace IncTest;
            public sealed record Order(int Quantity);
            public static class OrderEngine
            {
                [InboundPort]
                public static Order Submit(Order order) => order;
            }
            """;

        var tree1 = CSharpSyntaxTree.ParseText(portSource, parseOptions, path: "Orders.cs");
        var helper1 = CSharpSyntaxTree.ParseText("namespace IncTest; public static class Helper { public static int X() => 1; }", parseOptions, path: "Helper.cs");

        var comp1 = CSharpCompilation.Create("IncAsm", [tree1, helper1], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new InboundPortGenerator().AsSourceGenerator()],
            parseOptions: parseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(comp1);

        var helper2 = CSharpSyntaxTree.ParseText("namespace IncTest; public static class Helper { public static int X() => 2; }", parseOptions, path: "Helper.cs");
        var comp2 = comp1.ReplaceSyntaxTree(helper1, helper2);
        driver = driver.RunGenerators(comp2);

        var runResult = driver.GetRunResult().Results.Single();
        Assert.NotEmpty(runResult.GeneratedSources);
        Assert.All(runResult.TrackedOutputSteps.Values.SelectMany(s => s), step =>
            Assert.All(step.Outputs, o =>
                Assert.True(o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, $"Expected Cached/Unchanged, got {o.Reason}")));
    }
}
