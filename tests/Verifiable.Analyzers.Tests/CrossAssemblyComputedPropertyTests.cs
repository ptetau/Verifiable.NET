using System;
using System.Collections.Immutable;
using System.Globalization;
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
/// Since #250 a getter or constructor of a library whose build does not record it as checked (this one is not
/// <c>[Verifiable]</c>) is refused outright: it may throw. A computed property is still not proved to be anything.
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
            buildProperties: null,
            extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.Empty(diags.Where(d => d.Id.StartsWith("VER1") || string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)));

    private static void AssertNotProved(ImmutableArray<Diagnostic> diags)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.True(
            diags.Any(d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Holds.", StringComparison.Ordinal)) || diags.Any(IsUncheckedRefusal),
            string.Join('\n', diags.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture))));
    }

    /// <summary>A VER101 because the code used is in an assembly that does not record it as checked (#250).</summary>
    private static bool IsUncheckedRefusal(Diagnostic d) => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("does not record it as checked", StringComparison.Ordinal);

    /// <summary>A VER101 because a virtual property is read where an override nobody checked may run (#250).</summary>
    private static bool IsVirtualReadRefusal(Diagnostic d) => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Virtual property read of", StringComparison.Ordinal);

    private static void AssertRefusedUnchecked(ImmutableArray<Diagnostic> diags, string member)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => IsUncheckedRefusal(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains(member, StringComparison.Ordinal));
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
        // Gatekeeper rejects unverified computed properties with VER006 (#139). The SMT analyzer refuses them too since
        // #250: the getter was not checked, so it may throw, and `<= int.MaxValue` is not proved without knowing it returns.
        Assert.Contains(await ProveAsync("new T(3).Block <= int.MaxValue"), d => string.Equals(d.Id, "VER006", StringComparison.Ordinal));
        AssertRefusedUnchecked(await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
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
            buildProperties: null,
            extraGenerators: null,
            new VerifiableSmtAnalyzer()), "T.Block.get");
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
            buildProperties: null,
            extraGenerators: null,
            new VerifiableSmtAnalyzer());
        // A local keeps one value, but the getter it calls was not checked (#250), so even this is refused.
        AssertRefusedUnchecked(oneRead, "T.Triple.get");
    }

    [Fact]
    public async Task PositionalAndAutoProperties_AreStillStoredFields()
    {
        // A stored field reads the same value each time. (What `new T(3)` sets Value to is another question: this
        // library is not [Verifiable], so it exports no construction projection and the value is unknown, #114.)
        AssertProved(await ProveAsync("t.Value != 3 || t.Value * 3 == 9", "T t"));
        AssertProved(await ProveAsync("p.Y != 2 || p.Y + p.Y == 4", "Pt p"));
        // Auto's constructor is the one the compiler wrote, with no initializers, so it runs no code: the library's build
        // records it as checked (#250), though the library is not [Verifiable]. Its build decides that from the source,
        // which a caller reading metadata cannot.
        AssertProved(await ProveAsync("new Auto { X = 3 }.X == 3"));
        AssertProved(await ProveAsync("a.X != 3 || a.X + a.X == 6", "Auto a"));
    }

    [Fact]
    public async Task VerifiableLibrary_ConstructionsAndAutoProperties_AreTrusted()
    {
        // The same types in a [Verifiable] library whose build checks them: the records say so, and the constructions are
        // proved. A computed property is still an unknown value (no body is exported).
        var verifiedLibrary = "using Verifiable.Contracts;\n[assembly: Verifiable]\n" + Library;
        Task<ImmutableArray<Diagnostic>> Prove(string expr) => AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $$"""
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static bool Use()
                {
                    Spec.Ensures<bool>(r => r, "Holds.");
                    return {{expr}};
                }
            }
            """,
            [AnalyzerTestHarness.CompileLibraryReference(verifiedLibrary, "Lib")],
            buildProperties: null,
            extraGenerators: null,
            new VerifiableSmtAnalyzer());

        AssertProved(await Prove("new Auto { X = 3 }.X == 3"));
        AssertProved(await Prove("new Auto { Y = 3 }.Y == 3"));
        var computed = await Prove("new T(3).Triple == 0");
        Assert.DoesNotContain(computed, IsUncheckedRefusal);
        AssertNotProved(computed);
    }

    [Fact]
    public async Task HandWrittenSetter_IsNotAStoredField()
    {
        // X's setter stores twice the value. Taking X for a field proved `X == 3` after `X = 3`.
        var diags = await ProveAsync("new Doubler { Z = 1, X = 3 }.X == 3");
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id is "VER101" or "VER102");
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && !d.GetMessage(CultureInfo.InvariantCulture).Contains("Holds.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VirtualProperties_MayBeOverriddenElsewhere()
    {
        // A read of a virtual property of an unsealed type runs whichever override the object has, which may be code
        // nobody checked: it is refused like a virtual call (#250).
        // (A computed getter of a library that is not [Verifiable] is refused by the gatekeeper first.)
        Assert.Contains(await ProveAsync("b.Virt == b.Value", "Base b"), d => IsVirtualReadRefusal(d) || string.Equals(d.Id, "VER006", StringComparison.Ordinal));
        // A virtual auto-property is not a field either: a derived record may compute it.
        Assert.Contains(await ProveAsync("b.Slot == b.Slot", "Base b"), IsVirtualReadRefusal);
    }

    [Fact]
    public async Task FrameworkMembers_KeepTheirModels()
    {
        AssertProved(await ProveAsync("\"abc\".Length == 3"));
        AssertProved(await ProveAsync("a.IsDefault || a.Length >= 0", "ImmutableArray<int> a"));
        AssertProved(await ProveAsync("s is null || s.Length >= 0", "string? s"));
    }
}
