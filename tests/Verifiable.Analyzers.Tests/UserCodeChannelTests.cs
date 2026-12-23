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
            Handling.Funnelled => !Samples.TryGetValue(r.ProgramName!, out var s) || !s.Declarations.Contains("{B}", StringComparison.Ordinal),
            _ => !Samples.ContainsKey(r.ProgramName!),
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
        Assert.True(unchecked_.Count > 0, "Proved with an unchecked callee that throws.");
        if (sample.Requires)
        {
            // VER105 is the callee's own report that nothing satisfies the precondition; the caller must fail too.
            var broken = await Errors(Source(sample, "", "Spec.Requires(false, \"never\"); "));
            Assert.True(broken.Any(d => !string.Equals(d.Id, "VER105", StringComparison.Ordinal)), $"Proved with a broken Requires:\n{Show(broken)}");
        }
    }

    [Theory]
    [MemberData(nameof(RefusedPrograms))]
    public async Task ARefusedChannel_IsNotProved(string program)
    {
        var errors = await Errors(Source(Samples[program], mark: "", body: ""));
        Assert.True(errors.Count > 0, "Proved: give the row another class.");
        Assert.True(errors.All(d => Refusals.Contains(d.Id)), Show(errors));
    }

    /// <summary>Pins each open false proof: fixing one turns its program red, and its row must then change.</summary>
    [Theory]
    [MemberData(nameof(GapPrograms))]
    public async Task AGap_IsStillProved_AndThrows(string program)
    {
        var gap = Gaps[program];
        var errors = await Errors(Program(gap.Declarations.Replace("{W}", "", StringComparison.Ordinal), gap.Use));
        Assert.True(errors.Count == 0, $"No longer proved: change the row of this gap.\n{Show(errors)}");

        var witness = Program(
            gap.Declarations.Replace("{W}", "System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack(); ", StringComparison.Ordinal),
            gap.Use);
        var thrown = Assert.ThrowsAny<Exception>(() => Run(witness, gap.Witness ?? (a => a.GetType("N.P")!.GetMethod("M")!.Invoke(obj: null, parameters: null))));
        while (thrown is TargetInvocationException { InnerException: { } inner })
        {
            thrown = inner;
        }

        Assert.IsType(gap.Thrown, thrown);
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

    private static bool CarriesAMember(Type type) =>
        MemberCarriers.Contains(type);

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
    private static async Task<List<Diagnostic>> Errors(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, [], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        var errors = diags.Where(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(errors, d => UnreadableResults.Contains(d.Id) || d.Id.StartsWith("CS", StringComparison.Ordinal));
        return errors.Where(d => !Message(d).Contains("A .NET string holds at most", StringComparison.Ordinal)).ToList();
    }

    private static string Message(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    private static string Show(List<Diagnostic> errors) => string.Join('\n', errors.Select(d => $"{d.Id}: {Message(d)}"));

    private static void Run(string source, Action<Assembly> witness)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness330", buildProperties: null, generators: [], extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("user-code-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        witness(context.LoadFromStream(pe));
    }
}
