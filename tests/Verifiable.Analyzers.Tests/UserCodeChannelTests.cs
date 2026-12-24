using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #330: every channel through which C# runs code of the program has a row that says what the prover does with it. The rows
/// are for the Roslyn that the tests load (4.14); another version that adds a kind or a property fails here.
/// </summary>
public partial class UserCodeChannelTests
{
    private static readonly ImmutableHashSet<string> Refusals = ImmutableHashSet.Create(StringComparer.Ordinal, "VER001", "VER002", "VER003", "VER005", "VER006", "VER101", "VER102");

    private static readonly ImmutableHashSet<string> UnreadableResults = ImmutableHashSet.Create(StringComparer.Ordinal, "AD0001", "VER103");

    private static readonly HashSet<Type> MemberCarriers = [typeof(IMethodSymbol), typeof(IPropertySymbol), typeof(IEventSymbol), typeof(ISymbol), typeof(CommonConversion)];

    [Fact]
    public void EveryOperationKindHasARow() =>
        AssertSame(Enum.GetNames<OperationKind>().Select(n => Enum.Parse<OperationKind>(n).ToString()).Distinct(StringComparer.Ordinal), Kinds.Keys);

    [Fact]
    public void EveryPropertyThatCarriesAMemberHasARow() => AssertSame(
        typeof(IOperation).Assembly.GetExportedTypes()
            .Where(t => t.IsInterface && typeof(IOperation).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties().Where(p => CarriesAMember(p.PropertyType)).Select(p => $"{t.Name}.{p.Name}")),
        Properties.Keys);

    [Fact]
    public void EveryRowNamesAProgramOrAReason_AndEveryProgramHasARow()
    {
        var rows = AllRows.ToList();
        var wrong = rows.Where(r => r.Handling switch
        {
            Handling.NoUserCode => string.IsNullOrWhiteSpace(r.Reason),
            Handling.Gap => r.Issue == 0 || !Gaps.ContainsKey(r.ProgramName!),
            Handling.Funnelled => !Samples.TryGetValue(r.ProgramName!, out var s) || s.Callee is null || !s.Declarations.Contains("{B}", StringComparison.Ordinal),
            _ => !Samples.TryGetValue(r.ProgramName!, out var s) || s.Id is null || s.Reason is null,
        }).ToList();
        Assert.Empty(wrong);
        AssertSame(Samples.Keys.Concat(Gaps.Keys), rows.Where(r => r.ProgramName is not null).Select(r => r.ProgramName!).Distinct(StringComparer.Ordinal));
    }

    public static TheoryData<string> FunnelledPrograms => ProgramsOf(Handling.Funnelled);

    public static TheoryData<string> RefusedPrograms => ProgramsOf(Handling.Refused);

    public static TheoryData<string> GapPrograms => ProgramsOf(Handling.Gap);

    [Theory]
    [MemberData(nameof(FunnelledPrograms))]
    public async Task AFunnelledChannel_ChecksItsCallee(string program)
    {
        var sample = Samples[program];
        var good = await Errors(Source(sample, mark: "", body: ""));
        Assert.True(good.Count == 0, $"A good callee is not proved:\n{Show(good)}");
        var unchecked_ = await Errors(Source(sample, "[Unverifiable] ", "throw new System.InvalidOperationException(); "));
        Assert.True(unchecked_.Exists(d => Names(d, sample.Callee!)), $"No refusal names '{sample.Callee}':\n{Show(unchecked_)}");
        if (sample.NoRequires is null)
        {
            var kept = await Errors(Source(sample, mark: "", "Spec.Requires(true, \"always\"); "));
            Assert.True(kept.Count == 0, $"A callee whose Requires holds is not proved:\n{Show(kept)}");
            // VER105 is the callee's own report that nothing satisfies the precondition; the caller must fail too.
            var broken = await Errors(Source(sample, mark: "", "Spec.Requires(false, \"never\"); "));
            Assert.True(broken.Exists(d => !string.Equals(d.Id, "VER105", StringComparison.Ordinal) && Names(d, "never")), $"Proved with a broken Requires:\n{Show(broken)}");
        }
    }

    [Theory]
    [MemberData(nameof(RefusedPrograms))]
    public async Task ARefusedChannel_IsNotProved(string program)
    {
        var sample = Samples[program];
        var errors = await Errors(Source(sample, mark: "", body: ""));
        Assert.True(errors.Exists(d => string.Equals(d.Id, sample.Id, StringComparison.Ordinal) && Names(d, sample.Reason!)), $"Not refused by {sample.Id} '{sample.Reason}':\n{Show(errors)}");
        Assert.True(errors.TrueForAll(d => Refusals.Contains(d.Id)), Show(errors));
    }

    /// <summary>Pins each open false proof: fixing one turns its program red, and its row must then change.</summary>
    [Theory]
    [MemberData(nameof(GapPrograms))]
    public async Task AGap_IsStillProved_AndThrows(string program)
    {
        var gap = Gaps[program];
        var errors = await Errors(Program(gap.Declarations, gap.Use));
        Assert.True(errors.Count == 0, $"No longer proved: change the row of this gap.\n{Show(errors)}");

        var witness = Program(gap.Declarations, gap.Use);
        var thrown = Assert.ThrowsAny<Exception>(() => Run(witness, a => a.GetType("N.P")!.GetMethod("M")!.Invoke(obj: null, parameters: null)));
        while (thrown is TargetInvocationException { InnerException: { } inner })
        {
            thrown = inner;
        }

        Assert.IsType(gap.Thrown, thrown);
    }

    /// <summary>#330: what the checks of the compiler-written members and the recursion edge must still accept.</summary>
    [Theory]
    [InlineData("public sealed record K(int N); public sealed record O(K V);",
        "var o = new O(new K(1)); _ = o.GetHashCode(); _ = o.ToString(); _ = o.Equals(o); _ = o == o; _ = o != null; _ = o with { V = new K(2) };")]
    [InlineData("public sealed record K(int N) { public override int GetHashCode() => N; public bool Equals(K? o) => true; public override string ToString() => \"k\"; } public sealed record O(K V);",
        "_ = new O(new K(0)).GetHashCode(); _ = new O(new K(0)).ToString();")]
    [InlineData("public record B(int A); public sealed record D(int A, int C) : B(A);", "var d = new D(1, 2); _ = d.GetHashCode(); var (a, c) = d; _ = d is (var e, var f); _ = \"x\" + d;")]
    [InlineData("public readonly record struct S(int A); public sealed record C { public int V { get => 0; init { _ = new S(value); } } public S P { get; init; } }",
        "var c = new C { P = new S(2) }; _ = c.V; _ = new C { P = new S(2) } is { V: 0 }; _ = new S(1) == new S(1); _ = (new S(1), 2) == (new S(1), 2); _ = new S(1) with { A = 3 };")]
    public async Task OrdinaryRecordsConstructorsInitializersAndAccessors_AreStillProved(string declarations, string use)
    {
        var errors = await Errors(Program(declarations, use));
        Assert.True(errors.Count == 0, Show(errors));
    }

    /// <summary>#330: a call that no part of the lowering sends through the funnel is refused, not dropped: a static setter.</summary>
    [Fact]
    public async Task ACallThatSkippedTheFunnel_IsRefused()
    {
        var errors = await Errors(Program("public static class Q { public static int V { get => 0; set { Spec.Requires(false, \"never\"); } } }", "Q.V = 1;"));
        Assert.True(errors.Exists(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && Names(d, "'Q.set_V'") && Names(d, "did not check that call")), Show(errors));
    }

    private static IEnumerable<Row> AllRows => Kinds.Values.Concat(Properties.Values).Concat(Channels.Values);

    private static TheoryData<string> ProgramsOf(Handling handling)
    {
        var data = new TheoryData<string>();
        foreach (var program in AllRows.Where(r => r.Handling == handling).Select(r => r.ProgramName!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            data.Add(program);
        }

        return data;
    }

    /// <summary>A member symbol or a conversion, or an array or sequence of them.</summary>
    private static bool CarriesAMember(Type type) =>
        MemberCarriers.Contains(type) ||
        type.GetInterfaces().Append(type).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>) && CarriesAMember(i.GetGenericArguments()[0]));

    private static void AssertSame(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var missing = expected.Except(actual, StringComparer.Ordinal).ToList();
        var stale = actual.Except(expected, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0 && stale.Count == 0, $"No row: {string.Join(", ", missing)}. Names nothing: {string.Join(", ", stale)}.");
    }

    private static string Source(Sample sample, string mark, string body) => Program(
        sample.Declarations.Replace("{M}", mark, StringComparison.Ordinal).Replace("{T}", mark, StringComparison.Ordinal).Replace("{B}", body, StringComparison.Ordinal),
        sample.Use);

    private static string Program(string declarations, string use) => $$"""
        using System.Linq;
        using Verifiable.Contracts;
        [assembly: Verifiable]
        namespace N
        {
        {{declarations}}
        public static class P { public static int M() { Spec.Ensures<int>(r => r == 7, "s"); {{use}} return 7; } }
        }
        """;

    /// <summary>
    /// The errors of the gatekeeper and the prover. VER104 is left out, and so is the string-size obligation that any
    /// <c>+</c> over an unknown string carries. A program that does not compile fails the test.
    /// </summary>
    private static async Task<List<Diagnostic>> Errors(string source, params MetadataReference[] libraries)
    {
        var diags = source.Contains("unsafe {", StringComparison.Ordinal)
            ? await UnsafeDiagnostics(source).ConfigureAwait(false)
            : await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, libraries, buildProperties: null, extraGenerators: null,
                new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        var errors = diags.Where(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(errors, d => UnreadableResults.Contains(d.Id) || d.Id.StartsWith("CS", StringComparison.Ordinal));
        return errors.Where(d => !Message(d).Contains("A .NET string holds at most", StringComparison.Ordinal)).ToList();
    }

    /// <summary>The harness compiles no unsafe code, so a program with a function pointer is compiled here.</summary>
    private static Task<ImmutableArray<Diagnostic>> UnsafeDiagnostics(string source) =>
        AnalyzerTestHarness.LibraryCompilation(source, "Unsafe330", buildProperties: null, generators: [], extraReferences: null,
                options => options.WithAllowUnsafe(true))
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()))
            .GetAllDiagnosticsAsync();

    private static async Task<List<Diagnostic>> CheckedProjectErrors(string source, params MetadataReference[] libraries)
    {
        var diags = await AnalyzerTestHarness.LibraryCompilation(source, "Checked330", buildProperties: null, generators: [], libraries,
                options => options.WithOverflowChecks(true))
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()))
            .GetAllDiagnosticsAsync().ConfigureAwait(false);
        return diags.Where(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)).ToList();
    }

    private static bool Names(Diagnostic d, string text) => Message(d).Contains(text, StringComparison.Ordinal);

    private static string Message(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    private static string Show(List<Diagnostic> errors) => string.Join('\n', errors.Select(d => $"{d.Id}: {Message(d)}"));

    private static void Run(string source, Action<Assembly> witness, bool checkOverflow = false)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness330", buildProperties: null, generators: [], extraReferences: null,
            options => options.WithOverflowChecks(checkOverflow));
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("user-code-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        witness(context.LoadFromStream(pe));
    }
}
