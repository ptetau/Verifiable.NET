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
using Verifiable.Shared;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The construction check (#366): a type with an <c>[Invariant]</c> whose constructor ends with
/// <c>VerifiableEntry.Built(this)</c> is checked there in every build, and the prover demands its rules where
/// <c>new</c> calls that constructor. <c>Built</c> is generated code the prover skips, so these tests hold it to what it
/// claims: each stored part one level down, then each rule.
/// </summary>
public partial class RuledConstructionTests
{
    private const string Account = """
        using Verifiable.Contracts;
        [TypeAlias<int>("An id is positive.")]
        public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; }

        [Verifiable]
        public readonly partial record struct Account
        {
            [System.Text.Json.Serialization.JsonConstructor] public Account(Id id, int balance) { Key = id; Balance = balance; VerifiableEntry.Built(this); }
            public Id Key { get; }
            public int Balance { get; }
            [Invariant("A balance is never negative.")] public bool Funded => Balance >= 0;
        }
        """;

    /// <summary>Every analyzer of a real build, so that one that reads the generated files (VER108) is in these tests.</summary>
    private static DiagnosticAnalyzer[] WholeBuild() =>
        [.. typeof(VerifiableSmtAnalyzer).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)];

    /// <summary>The errors of <paramref name="source"/> built as a library's build is, with the libraries it uses.</summary>
    private static async Task<(string Errors, Compilation Compilation)> Check(
        string source, IReadOnlyDictionary<string, string>? properties = null, string assembly = "App", params MetadataReference[] libraries)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            assembly,
            [CSharpSyntaxTree.ParseText(source, parse, path: assembly + ".cs")],
            AnalyzerTestHarness.CollectDefaultReferences(libraries),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateLibraryGenerators(), parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions(properties));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generation);
        var diagnostics = await updated.WithAnalyzers([.. WholeBuild()], new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(properties ?? AnalyzerTestHarness.CheckedBuild)))
            .LocatedDiagnosticsAsync().ConfigureAwait(false);
        return (string.Join('\n', diagnostics.Concat(generation).Where(d => d.Severity == DiagnosticSeverity.Error || string.Equals(d.Id, "CS8785", StringComparison.Ordinal))
            .Select(d => d.Id + " " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))), updated);
    }

    private static async Task<string> Errors(string source, IReadOnlyDictionary<string, string>? properties = null) =>
        (await Check(source, properties).ConfigureAwait(false)).Errors;

    /// <summary>Runs <c>Probe.Run</c> of <paramref name="source"/>, built as a project with no option set.</summary>
    private static object? Run(string source) => RunWith(source, properties: null);

    private static object? RunWith(string source, IReadOnlyDictionary<string, string>? properties, params string[] symbols)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: symbols);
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

    /// <summary>
    /// Each kind of stored part and each shape of type, one list for both sides (#366): what <c>Built</c> refuses at run
    /// time is what the prover asks of a proved <c>new</c>, and a string is neither (#268).
    /// </summary>
    [Theory]
    [InlineData("public sealed partial record Box", "Name", "null!", "`Box.Part` is not null")]
    [InlineData("public partial class Box", "Name", "null!", "`Box.Part` is not null")]
    [InlineData("public partial struct Box", "Name", "null!", "`Box.Part` is not null")]
    [InlineData("public readonly partial record struct Box", "Name?", "null", null)]
    [InlineData("public readonly partial record struct Box", "string", "null!", null)]
    [InlineData("public readonly partial record struct Box", "Color", "(Color)7", "`Box.Part` is a declared member of `Color`")]
    [InlineData("public readonly partial record struct Box", "Color?", "(Color)7", "`Box.Part` is a declared member of `Color`")]
    [InlineData("public readonly partial record struct Box", "Color?", "null", null)]
    [InlineData("public readonly partial record struct Box", "System.Collections.Immutable.ImmutableArray<int>", "default", "`Box.Part` is not a default ImmutableArray")]
    [InlineData("public readonly partial record struct Box", "Id", "default", "`Box.Part` meets `Id.IsValid`")]
    [InlineData("public readonly partial record struct Box", "Inner", "default", "`Box.Part` keeps the `[Invariant]` rules of `Inner`")]
    [InlineData("public readonly partial record struct Box", "Inner?", "default(Inner)", "`Box.Part` keeps the `[Invariant]` rules of `Inner`")]
    [InlineData("public readonly partial record struct Box", "Inner?", "null", null)]
    [InlineData("public readonly partial record struct Box", "Old", "new Old(-1)", "Invariant 'Positive' failed on Old")]
    [InlineData("public readonly partial record struct Box", "Old", "new Old(1)", null)]
    public async Task TheRunTimeCheckAndTheProverRefuseTheSameParts(string declaration, string part, string value, string? refused)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public enum Color { Red = 1 }
            [TypeAlias<int>("An id is positive.")]
            public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; }
            [Verifiable] public sealed record Name(int Length);
            [Verifiable] public readonly partial record struct Inner { [System.Text.Json.Serialization.JsonConstructor] public Inner(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } [Invariant("Positive.")] public bool Positive => N > 0; }
            [Verifiable] public sealed partial record Old { public Old(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } [Invariant("Positive.")] public bool Positive => N > 0; }
            [Verifiable]
            {{declaration}}
            {
                [System.Text.Json.Serialization.JsonConstructor] public Box({{part}} part) { Part = part; VerifiableEntry.Built(this); }
                public {{part}} Part { get; }
                [Invariant("Always.")] public bool Ruled => true;
            }
            """;
        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal)
        {
            ["build_property.VerifiableClosedEnums"] = "true",
            ["build_property.VerifiableNonDefaultImmutableArrays"] = "true",
        };

        var thrown = RunWith(source + Probe($"return new Box({value});"), properties);
        var errors = await Errors(source + $"[Verifiable] public static class Maker {{ public static int Make() {{ var made = new Box({value}); return 1; }} }}", properties);

        if (refused is null)
        {
            Assert.IsNotType<ArgumentOutOfRangeException>(thrown);
            Assert.Equal("", errors);
        }
        else
        {
            Assert.Contains(refused, Assert.IsType<ArgumentOutOfRangeException>(thrown).Message, StringComparison.Ordinal);
            Assert.Contains("VER102", errors, StringComparison.Ordinal);
        }
    }

    /// <summary>A chain that runs a check on a value the outer constructor has not finished is refused (#366).</summary>
    [Theory]
    [InlineData("public Derived(int o) { Other = o; }")]
    [InlineData("public Derived(int o) : base() { Other = o; }")]
    [InlineData("public Derived(int o) { Other = o; VerifiableEntry.Built(this); }")]
    public async Task AConstructionThatChainsIntoACheck_IsRefused(string constructor)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public partial record Base
            {
                public Base() { VerifiableEntry.Built(this); }
                public int Low { get; }
                [Invariant("Low is positive.")] public bool Positive() => Low > 0;
            }
            [Verifiable] public sealed partial record Derived : Base
            {
                public int Other { get; }
                {{constructor}}
            }
            """;
        Assert.IsType<ArgumentOutOfRangeException>(Run(source + Probe("return new Derived(3);")));
        var errors = await Errors(source + "[Verifiable] public static class Maker { public static int Make() { var made = new Derived(3); return 1; } }");
        Assert.Contains("VER101 Maker.Make", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public static readonly Account Empty = new Account(Id.From(1), 0);", "")]
    [InlineData("public static readonly Account Bad = new Account(Id.From(1), -1);", "VER102")]
    public async Task AStaticInitializer_IsHeldToTheRule(string field, string expected)
    {
        var errors = await Errors(Account + "[Verifiable] public static class Holder { " + field + " }");
        Assert.Equal(expected, errors.Length < 6 ? errors : errors.Substring(0, 6));
    }

    /// <summary>A type that does not call <c>Built</c> gets no code from this, whatever it declares.</summary>
    [Theory]
    [InlineData("public sealed partial record T(int N) { [Invariant(\"x\")] public bool Ok() => true; public int VerifiableEntry => N; }")]
    [InlineData("file partial record T(int N) { [Invariant(\"x\")] public bool Ok() => true; }")]
    public async Task ATypeThatDoesNotAsk_GetsNoCode(string type)
    {
        var (errors, compilation) = await Check("using Verifiable.Contracts;\n" + type);
        Assert.DoesNotContain(compilation.SyntaxTrees, t => t.FilePath.EndsWith("EntryGuard.g.cs", StringComparison.Ordinal));
        Assert.DoesNotContain("CS8785", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("file sealed partial record T { public T() { VerifiableEntry.Built(this); } [Invariant(\"x\")] public bool Ok() => true; }", "is file-local")]
    [InlineData("public sealed partial record T { public T() { VerifiableEntry.Built(this); } public int VerifiableEntry => 1; [Invariant(\"x\")] public bool Ok() => true; }", "has its own member named")]
    public async Task ATypeThatCannotHoldItsCheck_IsToldWhy(string type, string why) =>
        Assert.Contains(why, await Errors("using Verifiable.Contracts;\n" + type), StringComparison.Ordinal);

    [Theory]
    [InlineData("[Obsolete(\"old\")] [Invariant(\"x\")] public bool Ok() => true;")]
    [InlineData("[Obsolete(\"old\", true)] [Invariant(\"x\")] public bool Ok() => true;")]
    public async Task AnObsoleteRule_IsStillChecked(string rule) =>
        Assert.Equal("", await Errors("using System; using Verifiable.Contracts;\n[Verifiable] public sealed partial record T { public T() { VerifiableEntry.Built(this); } " + rule + " }"));

    [Fact]
    public async Task TypesWhoseNamesDifferOnlyInCase_EachGetTheirCheck() =>
        Assert.Equal("", await Errors("""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record Tag { public Tag() { VerifiableEntry.Built(this); } [Invariant("x")] public bool Ok() => true; }
            [Verifiable] public sealed partial record TAG { public TAG() { VerifiableEntry.Built(this); } [Invariant("x")] public bool Ok() => true; }
            """));

    /// <summary>A guard of a type with a rule, and a positional one with none of this, build under the whole analyzer set.</summary>
    [Fact]
    public async Task AnEntryGuardBesideTheMetadata_Builds() =>
        Assert.Equal("", await Errors("""
            using Verifiable.Contracts;
            [Verifiable] public readonly partial record struct Account(int Balance)
            {
                public int Plus(int x) { VerifiableEntry.Plus(this, x); Spec.Requires(x == 0, "zero"); return Balance; }
            }
            [Verifiable] public static class Maker { public static int Make() { var d = new Account(3); return d.Plus(0); } }
            """));

    [Theory]
    [InlineData("new Account(-1, new Name(1))", "public", "VER102")]
    [InlineData("new Account(1, new Name(1))", "public", "")]
    [InlineData("new Account(1, new Name(1))", "private", "cannot read")]
    public async Task ACreationInAnotherAssembly_ShowsTheCheckPasses(string creation, string access, string expected)
    {
        var library = $$"""
            using Verifiable.Contracts;
            [Verifiable] public sealed record Name(int Length);
            [Verifiable] public sealed partial record Account
            {
                public Account(int balance, Name owner) { Balance = balance; Owner = owner; VerifiableEntry.Built(this); }
                public int Balance { get; }
                {{access}} Name Owner { get; }
                [Invariant("A balance is never negative.")] public bool Funded() => Balance >= 0;
            }
            """;
        var (errors, compiled) = await Check(library, assembly: "Lib");
        Assert.Equal("", errors);
        using var image = new MemoryStream();
        Assert.True(compiled.Emit(image).Success);

        var app = "using Verifiable.Contracts; [Verifiable] public static class Maker { public static int Make() { var made = " + creation + "; return 1; } }";
        var outcome = (await Check(app, assembly: "App", libraries: MetadataReference.CreateFromImage(image.ToArray()))).Errors;

        if (expected.Length == 0)
        {
            Assert.True(outcome.Length == 0, outcome);
        }
        else
        {
            Assert.Contains(expected, outcome, StringComparison.Ordinal);
        }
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
        Assert.IsType<NullReferenceException>(error.Data["Verifiable.Exception"]);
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
            new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(AnalyzerTestHarness.CheckedBuild))).LocatedDiagnosticsAsync();
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("\"{\\\"Key\\\":1,\\\"Balance\\\":-1}\"")]
    public void SystemTextJson_Throws(string json)
    {
        var source = Account.Replace("public Account(Id id, int balance)", "public Account(Id key, int balance)", StringComparison.Ordinal)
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

    /// <summary>A base constructor the derived one does not name may still be bound, with optional or params arguments.</summary>
    [Theory]
    [InlineData("int low = 0", "public Derived(int o) { }")]
    [InlineData("params int[] lows", "public Derived(int o) { }")]
    [InlineData("int low = 0", "public Derived(int o) : base() { }")]
    [InlineData("int low = 0", "")]
    public async Task AChainIntoACheckWithOptionalArguments_IsRefused(string parameters, string constructor)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public partial record Base
            {
                protected Base({{parameters}}) { VerifiableEntry.Built(this); }
                public int Low { get; }
                [Invariant("Low is positive.")] public bool Positive() => Low > 0;
            }
            [Verifiable] public sealed partial record Derived : Base
            {
                {{constructor}}
            }
            """;
        var creation = constructor.Length == 0 ? "new Derived()" : "new Derived(1)";
        Assert.IsType<ArgumentOutOfRangeException>(Run(source + Probe($"return {creation};")));

        var (errors, compilation) = await Check(source + $"[Verifiable] public static class Maker {{ public static int Make() {{ var made = {creation}; return 1; }} }}");
        var made = compilation.GetTypeByMetadataName("Derived")!.InstanceConstructors.Single(c => !c.IsImplicitlyDeclared ? c.Parameters.Length == 1 : c.Parameters.Length == 0);
        Assert.Equal(ConstructionCheckRun.Chained, ConstructionChecks.Of(compilation, made));
        Assert.NotEqual("", errors, StringComparer.Ordinal);
    }

    /// <summary>A rule that is not proved may throw where its goal holds, so a proved <c>new</c> cannot show the check passes.</summary>
    [Theory]
    [InlineData("T", "[Unverifiable] [Invariant(\"x\")] public bool Ok() => 10 / D == 10 / D;")]
    [InlineData("Outer", "[Unverifiable] [Invariant(\"x\")] public bool Ok() => 10 / D == 10 / D;")]
    public async Task ARuleThatIsNotProved_RefusesTheCreation(string made, string rule)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record T
            {
                public T(int d) { D = d; VerifiableEntry.Built(this); }
                public int D { get; }
                {{rule}}
            }
            [Verifiable] public sealed partial record Outer
            {
                public Outer(T part) { Part = part; VerifiableEntry.Built(this); }
                public T Part { get; }
                [Invariant("x")] public bool Ok() => true;
            }
            """;
        var creation = string.Equals(made, "T", StringComparison.Ordinal) ? "new T(0)" : "new Outer(part)";
        var parameter = string.Equals(made, "T", StringComparison.Ordinal) ? "" : "T part";
        var errors = await Errors(source + $"[Verifiable] public static class Maker {{ public static int Make({parameter}) {{ var made = {creation}; return 1; }} }}");
        Assert.Contains("is not proved or cannot be read", errors, StringComparison.Ordinal);
        if (string.Equals(made, "T", StringComparison.Ordinal))
        {
            Assert.IsType<ArgumentOutOfRangeException>(Run(source + Probe("return new T(0);")));
        }
    }

    private const string Sold = """
        using Verifiable.Contracts;
        [Verifiable] public sealed partial record Account
        {
            public Account(int balance) { Balance = balance; VerifiableEntry.Built(this); }
            public int Balance { get; }
            [Invariant("A balance is never negative.")] public bool Funded() => Balance >= 0;
        }
        """;

    private static async Task<byte[]> Image(string source)
    {
        var (errors, compiled) = await Check(source, assembly: "Lib").ConfigureAwait(false);
        Assert.Equal("", errors);
        return Bytes(compiled);
    }

    private static byte[] Bytes(Compilation compiled)
    {
        using var image = new MemoryStream();
        var emit = compiled.Emit(image);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        return image.ToArray();
    }

    private static async Task<string> Consume(byte[] library, string members) =>
        (await Check("using Verifiable.Contracts; [Verifiable] public static class Maker { " + members + " }",
            libraries: MetadataReference.CreateFromImage(library)).ConfigureAwait(false)).Errors;

    private const string MakesOne = "public static int Make() { var made = new Account(1); return 1; }";

    /// <summary>A record is believed only from a checked build of this format: from any other library, even a good <c>new</c> is refused.</summary>
    [Theory]
    [InlineData("unchecked")]
    [InlineData("older")]
    public async Task ARecordThatIsNotBelieved_ProvesNothing(string how)
    {
        var (_, compiled) = await Check(Sold, assembly: "Lib");
        var entry = compiled.SyntaxTrees.Single(t => t.FilePath.EndsWith("VerifiableCheckedBuild.g.cs", StringComparison.Ordinal));
        compiled = string.Equals(how, "unchecked", StringComparison.Ordinal)
            ? compiled.RemoveSyntaxTrees(entry)
            : compiled.ReplaceSyntaxTree(entry, CSharpSyntaxTree.ParseText(
                (await entry.GetTextAsync()).ToString().Replace("\"" + CheckedCodeRules.CheckedBuildFormat + ";", "\"28;", StringComparison.Ordinal),
                (CSharpParseOptions)entry.Options, entry.FilePath));

        Assert.Contains("VER", await Consume(Bytes(compiled), MakesOne), StringComparison.Ordinal);
        Assert.Equal("", await Consume(await Image(Sold), MakesOne));
    }

    /// <summary>A library cannot claim or drop the entry: its own build fails where the metadata is not what the generator writes.</summary>
    [Theory]
    [InlineData("claimed")]
    [InlineData("dropped")]
    public async Task AForgedEntry_FailsTheLibrarysBuild(string how)
    {
        if (string.Equals(how, "claimed", StringComparison.Ordinal))
        {
            var claimed = await Errors("[assembly: Verifiable.Contracts.VerifiableContractMetadata(\"M:Account.#ctor(System.Int32)\", \"Builds\", \"true\")]\n" + Sold);
            Assert.Contains("VER108", claimed, StringComparison.Ordinal);
            return;
        }

        var (_, compiled) = await Check(Sold, assembly: "Lib");
        var metadata = compiled.SyntaxTrees.Single(t => t.FilePath.EndsWith("Verifiable.ContractMetadata.g.cs", StringComparison.Ordinal));
        var kept = (await metadata.GetTextAsync()).ToString().Split('\n').Where(line => !line.Contains("\"Builds\"", StringComparison.Ordinal)).Skip(1);
        var forged = compiled.ReplaceSyntaxTree(metadata, CSharpSyntaxTree.ParseText(
            GeneratorOutputMarker.Stamp(string.Join('\n', kept)), (CSharpParseOptions)metadata.Options, metadata.FilePath));
        var diagnostics = await forged.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER108", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public Account(int balance) : this(balance, 0) { }")]
    [InlineData("public Account() : this(1, 0) { }")]
    public async Task ALibraryConstructorThatChainsIntoACheck_IsRefused(string outer)
    {
        var library = await Image($$"""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record Account
            {
                public Account(int balance, int other) { Balance = balance; VerifiableEntry.Built(this); }
                {{outer}}
                public int Balance { get; }
                [Invariant("A balance is never negative.")] public bool Funded() => Balance >= 0;
            }
            """);
        var creation = outer.Contains("Account()", StringComparison.Ordinal) ? "new Account()" : "new Account(1)";
        Assert.Contains("VER101", await Consume(library, $"public static int Make() {{ var made = {creation}; return 1; }}"), StringComparison.Ordinal);
    }

    /// <summary>
    /// A library's record names every part that <see cref="BuiltChecks"/> may read something of: of the .NET special
    /// types it leaves out <c>string</c>, and the values that have no fact.
    /// </summary>
    [Fact]
    public async Task TheRecordNamesEveryPartThatMayHaveAFact()
    {
        var (_, compiled) = await Check("""
            #nullable enable
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record Account
            {
                public Account(object o, System.Array a, System.IDisposable d, System.DayOfWeek? day, string s, int n, System.DateTime at)
                {
                    O = o; A = a; D = d; Day = day; S = s; N = n; At = at; VerifiableEntry.Built(this);
                }
                public object O { get; }
                public System.Array A { get; }
                public System.IDisposable D { get; }
                public System.DayOfWeek? Day { get; }
                public string S { get; }
                public int N { get; }
                public System.DateTime At { get; }
                [Invariant("x")] public bool Ok() => true;
            }
            """, assembly: "Lib");

        Assert.Equal("O,A,D,Day|Ok", ConstructionChecks.Names(compiled.GetTypeByMetadataName("Account")!));
    }

    [Theory]
    [InlineData("[Unverifiable] [Invariant(\"x\")] public bool Ok() => 10 / D == 10 / D;")]
    [InlineData("[PureAxiom] [Invariant(\"x\")] public bool Ok() => 10 / D == 10 / D;")]
    [InlineData("[Invariant(\"x\")] private bool Ok() => D > 0;")]
    public async Task ALibraryRuleThatCannotBeShown_RefusesTheCreation(string rule)
    {
        var library = await Image($$"""
            using Verifiable.Contracts;
            [Verifiable] public sealed partial record Account
            {
                public Account(int d) { D = d; VerifiableEntry.Built(this); }
                public int D { get; }
                {{rule}}
            }
            """);
        Assert.Contains("VER101", await Consume(library, "public static int Make() { var made = new Account(0); return 1; }"), StringComparison.Ordinal);
    }

    /// <summary>The facts of a part hold of a library's type as of this build's: the run-time check in the library reads them all.</summary>
    [Theory]
    [InlineData("Inner", "new Inner(-1)")]
    [InlineData("Inner", "default(Inner)")]
    [InlineData("Id", "default(Id)")]
    [InlineData("Color", "(Color)7")]
    public async Task ALibrarysPart_IsAskedOfTheConsumer(string part, string bad)
    {
        var library = await Image($$"""
            using Verifiable.Contracts;
            [Verifiable] public enum Color { Red = 1 }
            [TypeAlias<int>("An id is positive.")]
            public readonly partial record struct Id { public static bool IsValid(int value) => value > 0; }
            [Verifiable] public readonly partial record struct Inner { [System.Text.Json.Serialization.JsonConstructor] public Inner(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } [Invariant("Positive.")] public bool Positive => N > 0; }
            [Verifiable] public sealed partial record Account
            {
                public Account({{part}} part) { Part = part; VerifiableEntry.Built(this); }
                public {{part}} Part { get; }
                [Invariant("x")] public bool Ok() => true;
            }
            """);
        var errors = await Consume(library, $"public static int Make() {{ var made = new Account({bad}); return 1; }}");
        Assert.NotEqual("", errors, StringComparer.Ordinal);
    }
}
