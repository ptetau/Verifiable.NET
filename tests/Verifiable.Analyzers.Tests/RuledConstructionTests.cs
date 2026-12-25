using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The construction check (#366): a type with an <c>[Invariant]</c> whose constructor ends with
/// <c>VerifiableEntry.Built(this)</c> is checked there in every build, and the prover demands its rules where
/// <c>new</c> calls that constructor. <c>Built</c> is generated code the prover skips, so these tests hold it to what it
/// claims: each stored part one level down, then each rule.
/// </summary>
public class RuledConstructionTests
{
    private const string Account = """
        using Verifiable.Contracts;
        [TypeAlias<int>("An id is positive.")]
        public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; }

        [Verifiable]
        public readonly partial record struct Account
        {
            public Account(Id id, int balance) { Key = id; Balance = balance; VerifiableEntry.Built(this); }
            public Id Key { get; }
            public int Balance { get; }
            [Invariant("A balance is never negative.")] public bool Funded => Balance >= 0;
        }
        """;

    private static async Task<string> Errors(string source, IReadOnlyDictionary<string, string>? properties = null)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            source, properties, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer()).ConfigureAwait(false);
        return string.Join('\n', diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + " " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Runs <c>Probe.Run</c> of <paramref name="source"/>, built as a project with no option set.</summary>
    private static object? Run(string source) => RunWith(source, properties: null);

    private static object? RunWith(string source, IReadOnlyDictionary<string, string>? properties)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "Built",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Built.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions(properties));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        using var image = new MemoryStream();
        var emit = updated.Emit(image);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        var context = new AssemblyLoadContext("built-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        image.Position = 0;
        var probe = context.LoadFromStream(image).GetType("Probe", throwOnError: true)!.GetMethod("Run")!;
        try
        {
            return probe.Invoke(obj: null, parameters: null);
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException;
        }
        finally
        {
            GC.KeepAlive(context);
        }
    }

    private static string Probe(string body) => "public static class Probe { public static object? Run() { " + body + " } }";

    private static void AssertRefused(object? outcome, string rule, string message)
    {
        var error = Assert.IsType<ArgumentOutOfRangeException>(outcome);
        Assert.Equal(rule, error.Data["Verifiable.Rule"]);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("return new Account(Id.From(1), -1);", "Funded", "Invariant 'Funded' failed on Account: A balance is never negative.")]
    [InlineData("return new Account(default, 1);", "Key", "`Account.Key` meets `Id.IsValid`")]
    public void AnInvalidValueBuiltInUnprovedCode_Throws(string body, string rule, string message) =>
        AssertRefused(Run(Account + Probe(body)), rule, message);

    [Fact]
    public async Task AValidValue_IsBuiltAndAccepted()
    {
        var source = Account + Probe("return new Account(Id.From(1), 1).Balance;");
        Assert.Equal("", await Errors(source));
        Assert.Equal(1, Run(source));
    }

    /// <summary>Each kind of stored part, and each shape of type: what <c>Built</c> refuses, it claims to check.</summary>
    [Theory]
    [InlineData("public sealed partial record Box", "string", "null!", "`Box.Part` is not null")]
    [InlineData("public partial class Box", "string", "null!", "`Box.Part` is not null")]
    [InlineData("public partial struct Box", "string", "null!", "`Box.Part` is not null")]
    [InlineData("public partial record struct Box", "Color", "(Color)7", "`Box.Part` is a declared member of `Color`")]
    [InlineData("public partial record struct Box", "Color?", "(Color)7", "`Box.Part` is a declared member of `Color`")]
    [InlineData("public partial record struct Box", "System.Collections.Immutable.ImmutableArray<int>", "default", "`Box.Part` is not a default ImmutableArray")]
    [InlineData("public partial record struct Box", "Inner", "default", "`Box.Part` ")]
    public void EachStoredPart_IsChecked(string declaration, string part, string bad, string message)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public enum Color { Red = 1 }
            [Verifiable]
            public readonly partial record struct Inner
            {
                public Inner(int n) { N = n; VerifiableEntry.Built(this); }
                public int N { get; }
                [Invariant("Positive.")] public bool Positive => N > 0;
            }
            [Verifiable]
            {{declaration}}
            {
                public Box({{part}} part) { Part = part; VerifiableEntry.Built(this); }
                public {{part}} Part { get; }
                [Invariant("Always.")] public bool Ruled => {{(string.Equals(part, "Inner", StringComparison.Ordinal) ? "Part.N > 0" : "true")}};
            }
            """ + Probe($"return new Box({bad});");
        var properties = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["build_property.VerifiableClosedEnums"] = "true",
            ["build_property.VerifiableNonDefaultImmutableArrays"] = "true",
        };
        var error = Assert.IsType<ArgumentOutOfRangeException>(RunWith(source, properties));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AGenericTypeAndANestedOne_AreChecked()
    {
        const string source = """
            using Verifiable.Contracts;
            public static partial class Outer
            {
                [Verifiable]
                public partial class Range<T>
                {
                    public Range(T tag, int low) { Tag = tag; Low = low; VerifiableEntry.Built(this); }
                    public T Tag { get; }
                    public int Low { get; }
                    [Invariant("Low is not negative.")] private bool NotNegative() => Low >= 0;
                }
            }
            """;
        AssertRefused(Run(source + Probe("return new Outer.Range<string>(\"a\", -1);")), "NotNegative", "Low is not negative.");
    }

    [Fact]
    public void ARuleThatThrows_DoesNotHold()
    {
        var source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed partial record Text
            {
                public Text(string? value) { Value = value; VerifiableEntry.Built(this); }
                public string? Value { get; }
                [Invariant("Not empty.")] public bool NotEmpty => Value!.Length > 0;
            }
            """ + Probe("return new Text(null);");
        var error = Assert.IsType<ArgumentOutOfRangeException>(Run(source));
        Assert.IsType<NullReferenceException>(error.InnerException);
    }

    [Theory]
    [InlineData("public static int Make() { var a = new Account(Id.From(1), -1); return 1; }")]
    [InlineData("public static int Make(int b) { var a = new Account(Id.From(1), b); return 1; }")]
    [InlineData("public static int Make(Account a, int b) { var c = new Account(a.Key, b); return 1; }")]
    public async Task AProvedCallerThatCannotShowTheRule_IsVer102(string member)
    {
        var errors = await Errors(Account + "[Verifiable] public static class Maker { " + member + " }");
        Assert.Contains("VER102", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public static int Make() { Spec.Ensures<int>(r => r == 1); var a = new Account(Id.From(1), 1); return a.Balance; }")]
    [InlineData("public static int Make(Account a, int b) { Spec.Requires(b >= 0); Spec.Ensures<int>(r => r >= 0); var c = new Account(a.Key, b); return c.Balance; }")]
    public async Task AProvedCallerThatShowsTheRule_HasIt(string member) =>
        Assert.Equal("", await Errors(Account + "[Verifiable] public static class Maker { " + member + " }"));

    /// <summary>A constructor that chains is not followed where it is called, so proved code cannot use it to skip the goal.</summary>
    [Fact]
    public async Task AChainIntoACheckedConstructor_IsNotFollowed()
    {
        var source = Account.Replace("public Id Key { get; }", "public Account(Id id) : this(id, -1) { } public Id Key { get; }", StringComparison.Ordinal);
        var errors = await Errors(source + "[Verifiable] public static class Maker { public static int Make() { var a = new Account(Id.From(1)); return 1; } }");
        Assert.Contains("VER101", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public Account(int b) { Balance = b; VerifiableEntry.Built(this); Balance = -1; }")]
    [InlineData("public Account(int b) { Balance = -1; if (b > 0) return; VerifiableEntry.Built(this); }")]
    [InlineData("public Account(int b) { Balance = b; if (b > 0) { VerifiableEntry.Built(this); } }")]
    [InlineData("public Account(int b) { Balance = b; } public void Again() { VerifiableEntry.Built(this); }")]
    [InlineData("public Account(int b) { Balance = -1; var other = default(Account); VerifiableEntry.Built(other); }")]
    public async Task ACheckAnywhereElse_IsRefused(string members)
    {
        var errors = await Errors($$"""
            using Verifiable.Contracts;
            [Verifiable]
            public partial class Account
            {
                {{members}}
                public int Balance { get; private set; }
                [Invariant("Not negative.")] public bool Funded => Balance >= 0;
            }
            """);
        Assert.Contains("VER009", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithTheRunTimeChecksOn_TheCheckStaysAndNeedsNoGuard()
    {
        var source = "#nullable enable\n" + Account.Replace("{ Key = id;", "{ VerifiableEntry.Constructor(id, balance); Key = id;", StringComparison.Ordinal);
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: ["VERIFIABLE_RUNTIME_CHECKS"]);
        var compilation = CSharpCompilation.Create(
            "Built",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Built.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        var diagnostics = await updated.WithAnalyzers(
            [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer()],
            new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(AnalyzerTestHarness.CheckedBuild))).GetAllDiagnosticsAsync();
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("\"{\\\"Key\\\":1,\\\"Balance\\\":-1}\"")]
    public void SystemTextJson_Throws(string json)
    {
        var source = Account.Replace("public Account(Id id, int balance)", "[System.Text.Json.Serialization.JsonConstructor] public Account(Id key, int balance)", StringComparison.Ordinal)
            .Replace("Key = id;", "Key = key;", StringComparison.Ordinal);
        AssertRefused(Run(source + Probe($"return System.Text.Json.JsonSerializer.Deserialize<Account>({json});")), "Funded", "never negative");
    }

    [Theory]
    [InlineData("new RawAccount { Id = 1, Balance = -1 }", "Funded")]
    [InlineData("new RawAccount { Id = 1, Balance = 1 }", "")]
    public void AGate_ReportsTheRefusalAsAViolation(string raw, string rule)
    {
        var source = Account + "public static class Service { [InboundPort] public static Account Accept(Account account) => account; }\n" +
            Probe($"var result = ServicePort.Accept({raw}); return result.IsValid ? \"\" : string.Join(',', System.Linq.Enumerable.Select(result.Violations, v => v.Predicate + \": \" + v.Message));");
        var outcome = Assert.IsType<string>(Run(source));
        Assert.StartsWith(rule, outcome, StringComparison.Ordinal);
        Assert.Equal(rule.Length == 0, outcome.Length == 0);
    }

    /// <summary>
    /// The row of <c>GeneratedCodeExemptions.Replayed</c> (#337): the generated check is skipped by the prover, so
    /// <see cref="EachStoredPart_IsChecked"/> and <see cref="AnInvalidValueBuiltInUnprovedCode_Throws"/> compare what it does with
    /// what it claims, and another row needs tests of its own.
    /// </summary>
    [Fact]
    public void TheReplayedList_IsTheTestedOne() =>
        Assert.Equal([".EntryGuard.g.cs"], Verifiable.Shared.GeneratedCodeExemptions.Replayed.Select(r => r.HintSuffix), StringComparer.Ordinal);
}
