using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #305: the prover models a <c>[TypeAlias]</c>'s generated widening and relational operators, and its generated
/// <c>From</c>, by their meaning (the underlying value), not by their bodies. For an operator read from metadata it went by
/// the shape alone. So a hand-written <c>implicit operator int(Fake f) =&gt; 100 / f.Value</c> of an assembly built without
/// Verifiable's generators was modelled as <c>f.Value</c>, with no check that its code was checked (#250). <c>Conv</c> and
/// <c>Prop</c> below were proved, and both throw <c>DivideByZeroException</c> on the CLR for <c>new Fake(0)</c> (see
/// <c>scratchpad/rev303/cases/fk2.cs</c> in the PR). A hand-written <c>From(long)</c> was modelled as the generator's
/// <c>From</c>, in any assembly (corpus <c>types/alias-hand-written-from.cs</c> has its CLR witness).
/// </summary>
public class AliasOperatorProvenanceTests
{
    /// <summary>Built without Verifiable's generators or analyzers, as the issue's assembly <c>Third</c> is.</summary>
    private const string UncheckedLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<int>("anything")]
        public readonly record struct Fake(int Value)
        {
            public static implicit operator int(Fake f) => 100 / f.Value;
            public static bool operator <(Fake a, Fake b) => 100 / a.Value < b.Value;
            public static bool operator <=(Fake a, Fake b) => 100 / a.Value <= b.Value;
            public static bool operator >(Fake a, Fake b) => 100 / a.Value > b.Value;
            public static bool operator >=(Fake a, Fake b) => 100 / a.Value >= b.Value;
        }
        [TypeAlias<int>("anything")]
        public readonly struct Odd
        {
            public Odd(int value) { Value = value; }
            public int Value { get; }
            public static bool operator ==(Odd a, Odd b) => 100 / a.Value == b.Value;
            public static bool operator !=(Odd a, Odd b) => 100 / a.Value != b.Value;
        }
        """;

    private const string UncheckedApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable] public sealed record Holder(Fake F) { public int P => F; }
        [Verifiable] public static class P
        {
            public static int Conv(Fake f) { Spec.Ensures<int>(r => r == r, "any"); return f; }
            public static int Prop(Fake f) { Spec.Ensures<int>(r => r == r, "any"); return new Holder(f).P; }
            public static bool Lt(Fake a, Fake b) { Spec.Ensures<bool>(r => r == r, "any"); return a < b; }
            public static bool Le(Fake a, Fake b) { Spec.Ensures<bool>(r => r == r, "any"); return a <= b; }
            public static bool Gt(Fake a, Fake b) { Spec.Ensures<bool>(r => r == r, "any"); return a > b; }
            public static bool Ge(Fake a, Fake b) { Spec.Ensures<bool>(r => r == r, "any"); return a >= b; }
            public static bool Eq(Odd a, Odd b) { Spec.Ensures<bool>(r => r == r, "any"); return a == b; }
            public static bool Ne(Odd a, Odd b) { Spec.Ensures<bool>(r => r == r, "any"); return a != b; }
        }
        """;

    /// <summary>A checked build with Verifiable's generators: what they write for the alias is the generator's.</summary>
    private const string CheckedLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<int>("A quantity is positive.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value > 0;
            public static Qty From(long v) => new Qty(1);
        }
        """;

    private const string CheckedApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable] public sealed record Holder(Qty F) { public int P => F; }
        [Verifiable] public static class P
        {
            public static int Conv(Qty f) { Spec.Ensures<int>(r => r == f.Value, "x"); return f; }
            public static int Prop(Qty f) { Spec.Ensures<int>(r => r == f.Value, "x"); return new Holder(f).P; }
            public static bool Lt(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value < b.Value), "x"); return a < b; }
            public static bool Le(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value <= b.Value), "x"); return a <= b; }
            public static bool Gt(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value > b.Value), "x"); return a > b; }
            public static bool Ge(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value >= b.Value), "x"); return a >= b; }
            public static bool Eq(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value == b.Value), "x"); return a == b; }
            public static bool Ne(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value != b.Value), "x"); return a != b; }
            public static int FromInt() { Spec.Ensures<int>(r => r == 5, "x"); return Qty.From(5).Value; }
            public static int FromLong() { Spec.Ensures<int>(r => r == 5, "Wrong: this From gives 1."); return Qty.From(5L).Value; }
            public static int Pos(Qty a) { Spec.Ensures<int>(r => r > 0, "x"); return a.Value; }
        }
        """;

    private static readonly string[] OperatorMethods = ["P.Conv", "P.Prop", "P.Lt", "P.Le", "P.Gt", "P.Ge", "P.Eq", "P.Ne"];

    public static TheoryData<string> Setups() => ["metadata", "source"];

    private static MetadataReference Library(string setup, string source, bool checkedBuild)
    {
        // The unchecked library is built as the issue's `Third` is: no Verifiable generator ran on it.
        IEnumerable<ISourceGenerator>? generators = checkedBuild ? null : [];
        return string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(source, "Third", checkedBuild ? AnalyzerTestHarness.CheckedBuild : null, generators)
            : AnalyzerTestHarness.CompileLibrarySourceReference(source, "Third", buildProperties: null, generators: generators);
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app, MetadataReference library) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(app, [library], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Id is "AD0001" || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsErrorFor(Diagnostic d, string method)
    {
        var message = d.GetMessage(CultureInfo.InvariantCulture);
        return d.Severity == DiagnosticSeverity.Error &&
               (message.Contains($" {method}:", StringComparison.Ordinal) || message.Contains($" {method} fails", StringComparison.Ordinal) ||
                // `Holder.get_P was not checked (...)`, which Prop reads.
                string.Equals(method, "P.Prop", StringComparison.Ordinal) && message.Contains("Holder.get_P was not checked", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task HandWrittenOperatorsOfAnUncheckedAlias_AreRefused(string setup)
    {
        var diags = await Analyze(UncheckedApp, Library(setup, UncheckedLibrary, checkedBuild: false));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        foreach (var method in OperatorMethods)
        {
            Assert.True(diags.Any(d => IsErrorFor(d, method)), $"{method} was not refused ({setup}):\n{Show(diags)}");
        }

        // #332: no Generated entry says these members are the generator's, so they are hand-written operators of a type of
        // another assembly, refused as on any other type (before, a member of a constrained struct read from metadata was
        // trusted as pure, and refused later as code not recorded as checked).
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(
            "The user-defined 'Fake' operator 'op_Implicit' is not [Verifiable]", StringComparison.Ordinal)), Show(diags));
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(
            "The user-defined 'Fake' operator 'op_LessThan' is not [Verifiable]", StringComparison.Ordinal)), Show(diags));
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(
            "'Odd' declares its own operator ==, which is not [Verifiable]", StringComparison.Ordinal)), Show(diags));
    }

    /// <summary>Controls: the generator's own operators and <c>From</c> of a checked alias are still modelled; a hand-written <c>From</c> is not.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task GeneratedMembersOfACheckedAlias_AreStillModelled(string setup)
    {
        var diags = await Analyze(CheckedApp, Library(setup, CheckedLibrary, checkedBuild: true));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER101" or "VER103" or "VER104" or "VER006");
        foreach (var method in OperatorMethods.Concat(["P.FromInt", "P.Pos"]))
        {
            Assert.False(diags.Any(d => IsErrorFor(d, method)), $"{method} was refused ({setup}):\n{Show(diags)}");
        }

        Assert.True(diags.Any(d => d.Id == "VER102" && IsErrorFor(d, "P.FromLong") &&
                                   d.GetMessage(CultureInfo.InvariantCulture).Contains("result = 1", StringComparison.Ordinal)),
            $"P.FromLong was not refuted ({setup}):\n{Show(diags)}");
    }
}
