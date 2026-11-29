using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #107, the follow-up of #104 for types that are not <c>[Verifiable]</c>. A property read from another
/// assembly's metadata was taken for a stored field unless its assembly exported a body marker, so a computed property
/// of a plain library type (<c>public int Triple => Value * 3;</c>) was a field that <c>new T(3)</c> left at 0, and
/// <c>new T(3).Triple == 0</c> was proved (the real value is 9). Now only properties whose accessors the compiler wrote
/// (auto-properties, positional record properties) are fields; any other read is a fresh unknown value of its type.
/// </summary>
public class CrossAssemblyComputedPropertyTests
{
    private const string Library = """
        namespace Lib;

        public sealed record T(int Value)
        {
            public int Triple => Value * 3;

            public int Block
            {
                get
                {
                    var v = Value;
                    return v + 1;
                }
            }

            public int Bumped { get => field + 1; init => field = value; }
        }

        public readonly record struct Pt(int X, int Y);

        public sealed class Auto
        {
            public int X { get; init; }
            public int Y { get; set; }
        }

        public sealed class Doubler
        {
            public int Z { get; set; }
            private int _x;
            public int X { get => _x; set { _x = value * 2; } }
        }

        public record Base(int Value)
        {
            public virtual int Virt => Value;
            public virtual int Slot { get; init; }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> ProveAsync(string expr, string parameters = "") =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $$"""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static bool Use({{parameters}})
                {
                    Spec.Ensures<bool>(r => r, "Holds.");
                    return {{expr}};
                }
            }
            """,
            [AnalyzerTestHarness.CompileLibraryReference(Library, "Lib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.Empty(diags.Where(d => d.Id.StartsWith("VER1") || d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + ": " + d.GetMessage()));

    private static void AssertNotProved(ImmutableArray<Diagnostic> diags)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Holds."));
    }

    [Fact]
    public async Task ExpressionBodiedComputedProperty_IsNotAStoredField()
    {
        // Before #107 Triple was a field that `new T(3)` left at 0, so this false claim was proved.
        AssertNotProved(await ProveAsync("new T(3).Triple == 0"));
        // Its value is unknown, not 9 either: the body is not in the metadata.
        AssertNotProved(await ProveAsync("new T(3).Triple == 9"));
        AssertNotProved(await ProveAsync("t is { Triple: 0 }", "T t"));
    }

    [Fact]
    public async Task BlockBodiedAndFieldKeywordGetters_AreUnknownValues()
    {
        AssertNotProved(await ProveAsync("new T(3).Block == 0"));
        AssertNotProved(await ProveAsync("new T(3).Bumped == 3"));
        // Gatekeeper rejects unverified computed properties with VER006 (#139); SMT alone still models them as unknown values.
        Assert.Contains(await ProveAsync("new T(3).Block <= int.MaxValue"), d => d.Id == "VER006");
        AssertProved(await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            """
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static bool Use()
                {
                    Spec.Ensures<bool>(r => r, "Holds.");
                    return new T(3).Block <= int.MaxValue;
                }
            }
            """,
            [AnalyzerTestHarness.CompileLibraryReference(Library, "Lib")],
            null,
            null,
            new VerifiableSmtAnalyzer()));
    }

    [Fact]
    public async Task TwoReadsAreIndependent_ALocalKeepsOneValue()
    {
        // The getter is code the model cannot see: it may read state the model does not hold, so two reads may differ.
        AssertNotProved(await ProveAsync("t.Triple == t.Triple", "T t"));
        var oneRead = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            """
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Use(T t)
                {
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    var triple = t.Triple;
                    return triple > 0 ? triple : 1;
                }
            }
            """,
            [AnalyzerTestHarness.CompileLibraryReference(Library, "Lib")],
            null,
            null,
            new VerifiableSmtAnalyzer());
        AssertProved(oneRead);
    }

    [Fact]
    public async Task PositionalAndAutoProperties_AreStillStoredFields()
    {
        // A stored field reads the same value each time. (What `new T(3)` sets Value to is another question: this
        // library is not [Verifiable], so it exports no construction projection and the value is unknown, #114.)
        AssertProved(await ProveAsync("t.Value != 3 || t.Value * 3 == 9", "T t"));
        AssertProved(await ProveAsync("p.Y != 2 || p.Y + p.Y == 4", "Pt p"));
        AssertProved(await ProveAsync("new Auto { X = 3 }.X == 3"));
        AssertProved(await ProveAsync("new Auto { Y = 3 }.Y == 3"));
    }

    [Fact]
    public async Task HandWrittenSetter_IsNotAStoredField()
    {
        // X's setter stores twice the value. Taking X for a field proved `X == 3` after `X = 3`.
        var diags = await ProveAsync("new Doubler { Z = 1, X = 3 }.X == 3");
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id is "VER101" or "VER102");
        Assert.DoesNotContain(diags, d => d.Id == "VER102" && !d.GetMessage().Contains("Holds."));
    }

    [Fact]
    public async Task VirtualProperties_MayBeOverriddenElsewhere()
    {
        AssertNotProved(await ProveAsync("b.Virt == b.Value", "Base b"));
        // A virtual auto-property is not a field either: a derived record may compute it.
        AssertNotProved(await ProveAsync("b.Slot == b.Slot", "Base b"));
    }

    [Fact]
    public async Task FrameworkMembers_KeepTheirModels()
    {
        AssertProved(await ProveAsync("\"abc\".Length == 3"));
        AssertProved(await ProveAsync("a.IsDefault || a.Length >= 0", "ImmutableArray<int> a"));
        AssertProved(await ProveAsync("s is null || s.Length >= 0", "string? s"));
    }
}
