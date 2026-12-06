using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #114. Constructing a type of another assembly assumed that its constructor copies each argument into the
/// field of the same name and that nothing else runs, so constructor bodies and member initializers (whose IL the
/// analyzer cannot see) were ignored and false claims such as <c>new Q(3).X == 3</c> for
/// <c>record Q(int X) { public int X { get; } = X + 1; }</c> were proved. Now a <c>[Verifiable]</c> library exports what
/// each public constructor sets every stored member to (a "construction projection", computed by the generator from
/// source), and a construction without one gives unknown field values. Record equality and <c>with</c> on such types
/// are modelled only when the library says its <c>Equals</c> compares exactly the exported fields and its copy is
/// field-wise.
/// </summary>
public class CrossAssemblyConstructionTests
{
    private const string LibraryTemplate = """
        using Verifiable.Contracts;

        namespace Lib;

        public static class Log { public static int Count; public static void Write(int x) { Count += x; } }

        @V public class I { public int X { get; init; } = 5; }
        @V public class P { public P() { X = 5; } public int X { get; init; } }
        @V public record R { public R(int x) { X = x + 1; } public int X { get; } }
        @V public record Q(int X) { public int X { get; } = X + 1; }
        @V public record K(int X) { public int Y { get; init; } = X * 2; }
        @V public sealed record Pos(int X);
        @V public sealed record Pair(int A, int B);
        @V public readonly record struct Pt(int X, int Y);
        @V public sealed record Chained(int X) { public Chained() : this(7) { } }
        @V public sealed class Logged { public Logged(int x) { Log.Write(x); X = x; } public int X { get; } }
        @V public sealed record Secret(int X) { private readonly int _hidden = X * 2; public int Hidden() => _hidden; }
        @V public sealed record CopyCtor(int X) { private CopyCtor(CopyCtor o) { X = o.X + 1; } }
        @V public record Open(int X);
        @V public sealed class Plain { public int X; public Plain(int x) { X = x; } }
        @V public struct S { public int X; }
        @V public sealed record Sum(int A, int B) { public int Total { get; } = A + B; }
        @V public sealed record WithBase(int X, int Y) : BaseRec(X);
        @V public record BaseRec(int Z);
        """;

    private static readonly Dictionary<bool, MetadataReference> Libraries = new();

    private static MetadataReference Library(bool verifiable)
    {
        lock (Libraries)
        {
            if (!Libraries.TryGetValue(verifiable, out var reference))
            {
                reference = AnalyzerTestHarness.CompileLibraryReference(
                    LibraryTemplate.Replace("@V", verifiable ? "[Verifiable]" : ""), "Lib");
                Libraries[verifiable] = reference;
            }
            return reference;
        }
    }

    private static Task<ImmutableArray<Diagnostic>> ProveAsync(bool verifiable, string expr, string parameters = "") =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $$"""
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
            [Library(verifiable)],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage()));

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.True(
            !diags.Any(d => d.Id.StartsWith("VER1") || d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error),
            Show(diags));

    /// <summary>The claim is not proved: refuted or unknown (VER102), or refused as unmodelled (VER101).</summary>
    private static void AssertNotProved(ImmutableArray<Diagnostic> diags)
    {
        Assert.True(!diags.Any(d => d.Id is "AD0001" or "VER104"), Show(diags));
        Assert.True(
            diags.Any(d => d.Id == "VER101" || (d.Id == "VER102" && d.GetMessage().Contains("Holds."))),
            Show(diags));
    }

    private static void AssertRefused(ImmutableArray<Diagnostic> diags, string text)
    {
        Assert.True(!diags.Any(d => d.Id is "AD0001" or "VER104"), Show(diags));
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage().Contains(text)), Show(diags));
    }

    // The five claims of the issue are false at run time; none may be proved, whatever the library is.
    [Theory]
    [InlineData(false, "new I().X == 0")]
    [InlineData(true, "new I().X == 0")]
    [InlineData(false, "new P().X == 0")]
    [InlineData(true, "new P().X == 0")]
    [InlineData(false, "new R(3).X == 3")]
    [InlineData(true, "new R(3).X == 3")]
    [InlineData(false, "new Q(3).X == 3")]
    [InlineData(true, "new Q(3).X == 3")]
    [InlineData(false, "new K(3).Y == 0")]
    [InlineData(true, "new K(3).Y == 0")]
    [InlineData(false, "new Sum(1, 2).Total == 0")]
    [InlineData(true, "new Sum(1, 2).Total == 0")]
    public async Task IssueClaims_AreNotProved(bool verifiable, string claim) =>
        AssertNotProved(await ProveAsync(verifiable, claim));

    // A [Verifiable] library exports what each constructor sets the fields to, so the true claims are proved.
    [Theory]
    [InlineData("new I().X == 5")]
    [InlineData("new P().X == 5")]
    [InlineData("new R(3).X == 4")]
    [InlineData("new Q(3).X == 4")]
    [InlineData("new K(3).X == 3 && new K(3).Y == 6")]
    [InlineData("new Pos(3).X == 3")]
    [InlineData("new Pt(1, 2).Y == 2")]
    [InlineData("new Chained().X == 7 && new Chained(2).X == 2")]
    [InlineData("new Plain(4).X == 4")]
    [InlineData("new Sum(1, 2).Total == 3")]
    [InlineData("new WithBase(1, 2).Z == 1 && new WithBase(1, 2).X == 1 && new WithBase(1, 2).Y == 2")]
    [InlineData("new I { X = 3 }.X == 3")]
    public async Task VerifiableLibrary_ExportedProjection_IsProved(string claim) =>
        AssertProved(await ProveAsync(true, claim));

    // Without the export the values are unknown: true claims are no longer proved either.
    [Theory]
    [InlineData("new I().X == 5")]
    [InlineData("new Pos(3).X == 3")]
    [InlineData("new Pt(1, 2).Y == 2")]
    [InlineData("new Q(3).X == 4")]
    [InlineData("new Plain(4).X == 4")]
    public async Task NonVerifiableLibrary_ConstructionGivesUnknownValues(string claim) =>
        AssertNotProved(await ProveAsync(false, claim));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownValues_AreFreshPerConstruction(bool verifiable) =>
        // A constructor that calls other code is not a projection even in a [Verifiable] library.
        AssertNotProved(await ProveAsync(verifiable, "new Logged(1).X == new Logged(1).X"));

    [Fact]
    public async Task ObjectInitializers_StillSetStoredProperties() =>
        AssertProved(await ProveAsync(verifiable: true, "new I { X = 3 }.X == 3"));

    [Fact]
    public async Task NonVerifiableLibrary_Construction_IsRefused() =>
        // Its constructor (which runs `X = 5` here, and could run anything) was not checked by its build (#250).
        AssertRefused(await ProveAsync(verifiable: false, "new I { X = 3 }.X == 3"), "does not record it as checked");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultStruct_IsAllZero(bool verifiable) =>
        // `new S()` on a struct with no parameterless constructor runs no code: every field is zero.
        AssertProved(await ProveAsync(verifiable, "new S().X == 0"));

    [Fact]
    public async Task VerifiableLibrary_RecordEquality_IsModelled()
    {
        AssertProved(await ProveAsync(true, "new Pair(1, 2) == new Pair(1, 2)"));
        AssertProved(await ProveAsync(true, "new Pair(1, 2) != new Pair(1, 3)"));
        AssertProved(await ProveAsync(true, "new Pt(1, 2) == new Pt(1, 2)"));
        AssertProved(await ProveAsync(true, "a != b || a.A == b.A", "Pair a, Pair b"));
        AssertProved(await ProveAsync(true, "new Pair(1, 2).Equals(new Pair(1, 2))"));
    }

    [Fact]
    public async Task NonVerifiableLibrary_RecordEquality_IsRefused()
    {
        AssertRefused(await ProveAsync(false, "new Pair(1, 2) == new Pair(1, 2)"), "Pair");
        AssertRefused(await ProveAsync(false, "a != b || a.A == b.A", "Pair a, Pair b"), "Pair");
        AssertRefused(await ProveAsync(false, "new Pt(1, 2) == new Pt(1, 2)"), "Pt");
    }

    [Theory]
    [InlineData("new Secret(1) == new Secret(1)", "Secret")]
    [InlineData("a == b", "Open", "Open a, Open b")]
    public async Task VerifiableLibrary_EqualityOverHiddenStateOrOpenRecord_IsRefused(string claim, string type, string parameters = "") =>
        // Secret's Equals also compares a private field; Open is not sealed, so a derived record's Equals may run.
        AssertRefused(await ProveAsync(true, claim, parameters), type);

    [Fact]
    public async Task With_OnVerifiableSealedRecord_CopiesTheOtherFields()
    {
        AssertProved(await ProveAsync(true, "(p with { A = 5 }).B == p.B", "Pair p"));
        AssertProved(await ProveAsync(true, "(p with { A = 5 }) == new Pair(5, p.B)", "Pair p"));
    }

    [Fact]
    public async Task With_WithoutAFieldWiseCopy_IsRefused()
    {
        // The copy constructor of a record in metadata is private: only the library can say it is the compiler's.
        AssertRefused(await ProveAsync(false, "(p with { A = 5 }).B == p.B", "Pair p"), "with");
        AssertRefused(await ProveAsync(true, "(c with { }).X == c.X", "CopyCtor c"), "with");
    }

    [Fact]
    public async Task SourceRecordWithABaseRecordOfAnotherAssembly_EqualityIsRefused()
    {
        // Mine's Equals calls Open's, which is IL that may compare fields not visible here.
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            """
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            public sealed record Mine(int Y) : Open(1);

            [Verifiable]
            public static class Caller
            {
                public static bool Use(Mine a, Mine b)
                {
                    Spec.Ensures<bool>(r => r, "Holds.");
                    return a != b || a.Y == b.Y;
                }
            }
            """,
            [Library(true)],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());
        AssertRefused(diags, "Open");
    }

    [Fact]
    public async Task SourceTypeWithABaseClassOfAnotherAssembly_ConstructionIsRefused()
    {
        // The base constructor of another assembly runs code not visible here: it is not assumed to leave X at 0.
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            """
            using Verifiable.Contracts;
            using Lib;

            namespace App;

            public class Mine : I { }

            [Verifiable]
            public static class Caller
            {
                public static bool Use()
                {
                    Spec.Ensures<bool>(r => r, "Holds.");
                    return new Mine().X == 0;
                }
            }
            """,
            [Library(false)],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());
        AssertNotProved(diags);
    }
    // A partial property's declaring part (`partial int X { get; }`) has accessors without bodies, like an
    // auto-property, but the implementing part computes it. The generator judged the property by its first declaration
    // and exported it as a stored member: a construction projection set X to its default (it is 4 at run time for
    // `new Pc(3)`), and Pr's equality marker named B, which Equals does not compare (#254). The consumer does not take
    // either property for a stored field (no CompilerWritten entry), so the false claims stay unproved, and with the
    // export fixed the equality marker matches what the consumer sees, so the true claim is proved.
    private const string PartialPropertyLibrary = """
        using Verifiable.Contracts;

        namespace Lib;

        [Verifiable]
        public sealed partial class Pc
        {
            private readonly int _x;
            public Pc(int x) { _x = x; }
            public partial int X { get; }
            public partial int X { get => _x + 1; }
        }

        [Verifiable]
        public sealed partial record Pr(int A)
        {
            public partial int B { get; }
            public partial int B { get => A * 2; }
        }
        """;

    private static readonly System.Lazy<MetadataReference> PartialLibrary =
        new(() => AnalyzerTestHarness.CompileLibraryReference(PartialPropertyLibrary, "Lib"));

    [Theory]
    [InlineData("new Pc(3).X == 0")]
    [InlineData("new Pr(3).B == 0")]
    [InlineData("new Pr(3) == new Pr(3) with { }")]
    public async Task PartialPropertyOfALibrary_IsNotAStoredMember(string claim)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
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
                    return {{claim}};
                }
            }
            """,
            [PartialLibrary.Value],
            buildProperties: null,
            extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());
        if (claim.Contains("with", StringComparison.Ordinal))
        {
            // A true claim, as a control: the record's other members are still modelled.
            AssertProved(diags);
        }
        else
        {
            AssertNotProved(diags);
        }
    }
}
