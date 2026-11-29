using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Break-it round 3: findings in the contract lock (R3), clause coverage (R1), the one-answer check (R5) and
/// migrations (R8). Each test asserts what the analyzers do today. A test marked <c>// BUG:</c> pins down wrong
/// behaviour, so it fails once the bug is fixed; then turn its assertion around.
/// </summary>
public sealed class RedTeam3Tests
{
    // ---- R3: contract lock ---------------------------------------------------------------------------------------

    private const string LockedId = "M:Sample.Rules.Score(System.Int32)";

    private static string LockSource(string helper, string attributes, string body) => $$"""
        using Verifiable.Contracts;

        namespace Sample;

        public static class Limits
        {
            public const int Max = {{helper}};
        }

        [Verifiable]
        public static class Rules
        {
            public static bool InBand(int r) => r >= 0 && r <= Limits.Max;

            {{attributes}}
            public static int Score(int x)
            {
                Spec.Requires(x >= 0 && x <= 10, "A small input.", clause: "C1");
                Spec.Ensures<int>(r => InBand(r), "The score is in the band.", clause: "C1");
                {{body}}
            }
        }
        """.ReplaceLineEndings("\n");

    private static string HashOf(string source, string id)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), path: "TestInput.cs");
        var compilation = CSharpCompilation.Create(
            "LockTest",
            [tree],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var symbol = ContractLockChecker.Resolve(compilation, id);
        Assert.NotNull(symbol);
        return ContractFingerprint.Compute(symbol!, compilation)!.Hash;
    }

    private static async Task<List<Diagnostic>> RunLocked(string lockedSource, string editedSource, IReadOnlyDictionary<string, string>? props = null)
    {
        var lockText = ContractLockFile.Serialize(new[] { (LockedId, HashOf(lockedSource, LockedId), (string?)"C1") });
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(
            editedSource,
            new List<(string, string)> { ("/proj/verifiable.lock.json", lockText) },
            props,
            new ContractLockAnalyzer(), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        return diags.Where(d => d.Id.StartsWith("VER") && d.Severity == DiagnosticSeverity.Error).ToList();
    }

    private static readonly string Original = LockSource("100", string.Empty, "return x * 10;");

    [Fact]
    public async Task Lock_TheOriginalContractRejectsAnOutOfBandResult()
    {
        // Control: with the locked helper and constant, a body returning -5 fails its proof.
        var diags = await RunLocked(Original, LockSource("100", string.Empty, "return -5;"));
        Assert.Contains(diags, d => d.Id == "VER102");
        Assert.DoesNotContain(diags, d => d.Id == "VER405");
    }

    [Fact]
    public async Task Lock_WeakeningTheContractThroughItsHelper_IsVER405()
    {
        // Fixed (#86): `InBand` is expanded into the postcondition, so its body is part of the locked contract. Editing
        // it (here to `true`) changes the hash.
        var edited = Original.Replace("public static bool InBand(int r) => r >= 0 && r <= Limits.Max;", "public static bool InBand(int r) => true;")
            .Replace("return x * 10;", "return -5;");
        Assert.NotEqual(HashOf(Original, LockedId), HashOf(edited, LockedId));
        var diags = await RunLocked(Original, edited);
        Assert.Contains(diags, d => d.Id == "VER405");
    }

    [Fact]
    public async Task Lock_WeakeningTheContractThroughAConstant_IsVER405()
    {
        // Fixed (#86): `Limits.Max`, read by the expanded helper, is part of the locked contract.
        var edited = LockSource("int.MaxValue", string.Empty, "return x * 100000;");
        Assert.NotEqual(HashOf(Original, LockedId), HashOf(edited, LockedId));
        var diags = await RunLocked(Original, edited);
        Assert.Contains(diags, d => d.Id == "VER405");
    }

    [Theory]
    [InlineData("[PureAxiom]")]
    [InlineData("[Unverifiable]")]
    public async Task Lock_AnAttributeThatSwitchesTheProofOff_IsVER405(string attribute)
    {
        // Fixed (#86): `[PureAxiom]` or `[Unverifiable]` on the locked method removes its proof, so it is part of the hash.
        var edited = LockSource("100", attribute, "return -5;");
        Assert.NotEqual(HashOf(Original, LockedId), HashOf(edited, LockedId));
        var diags = await RunLocked(Original, edited);
        Assert.Contains(diags, d => d.Id == "VER405");
    }

    [Fact]
    public async Task Lock_AnyValidResultOnTheLockedMethod_IsVER405()
    {
        // Fixed (#86): with VerifiableRequireOneAnswer the locked contract (`r` anywhere in 0..100) is open: VER410.
        // `[AnyValidResult]` would end that error, so adding it changes the hash.
        var props = new Dictionary<string, string> { ["build_property.VerifiableRequireOneAnswer"] = "true" };
        var before = await RunLocked(Original, Original, props);
        Assert.Contains(before, d => d.Id == "VER410");

        var edited = LockSource("100", "[AnyValidResult(\"ok\")]", "return x * 10;");
        Assert.NotEqual(HashOf(Original, LockedId), HashOf(edited, LockedId));
        var after = await RunLocked(Original, edited, props);
        Assert.Contains(after, d => d.Id == "VER405");
    }

    [Fact]
    public async Task Lock_AChangedContractInAFileHeadedAutoGenerated_IsReported()
    {
        // Fixed (#84): a file whose first comment is `<auto-generated/>` (or named *.g.cs) is analysed like any other, so
        // changing a locked contract there, here to `r => true`, is VER405. Only the Verifiable generators' own output is
        // left out of analysis.
        var edited = "// <auto-generated/>\n" + Original.Replace("Spec.Ensures<int>(r => InBand(r),", "Spec.Ensures<int>(r => true,")
            .Replace("return x * 10;", "return -5;");
        Assert.NotEqual(HashOf(Original, LockedId), HashOf(edited, LockedId));
        var diags = await RunLocked(Original, edited);
        Assert.Contains(diags, d => d.Id == "VER405");
    }

    [Fact]
    public async Task Lock_APragmaInTheMethodThatHidesTheChangedContract_IsVer107()
    {
        // Fixed (#85): the lock is meant to stop whoever writes the body from weakening the contract, and that person
        // can put `#pragma warning disable VER405` in the same method. VER107 now guards every Verifiable error, so
        // the pragma that hides the weakened contract (`r => true`) is itself an error.
        var edited = Original
            .Replace("    public static int Score(int x)\n    {\n", "    public static int Score(int x)\n    {\n#pragma warning disable VER405\n")
            .Replace("Spec.Ensures<int>(r => InBand(r),", "Spec.Ensures<int>(r => true,")
            .Replace("return x * 10;", "return -5;");
        Assert.Contains("#pragma warning disable VER405", edited);
        var lockText = ContractLockFile.Serialize(new[] { (LockedId, HashOf(Original, LockedId), (string?)"C1") });
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(
            edited,
            new List<(string, string)> { ("/proj/verifiable.lock.json", lockText) },
            new ContractLockAnalyzer(), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new ProofSuppressionAuditor());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diags, d => d.Id == "VER405" && !d.IsSuppressed);
        var audit = Assert.Single(diags, d => d.Id == "VER107");
        Assert.Equal(DiagnosticSeverity.Error, audit.Severity);
        Assert.Contains("hides VER405", audit.GetMessage());

        // Control: the same edit without the pragma is VER405.
        var unhidden = await RunLocked(Original, edited.Replace("#pragma warning disable VER405\n", string.Empty));
        Assert.Contains(unhidden, d => d.Id == "VER405");
    }

    // ---- R1: clause coverage -------------------------------------------------------------------------------------

    private const string Manifest = """
        { "clauses": [
            { "id": "C1", "text": "Fees are never negative." },
            { "id": "C2", "text": "A discount never exceeds the price." }
        ] }
        """;

    private const string UnverifiedCoverage = """
        using Verifiable.Contracts;

        namespace Sample;

        public static class Legacy
        {
            public static int Fee(int x)
            {
                Spec.Ensures<int>(r => r >= 0, "Fees are never negative.", clause: "C1");
                return x;
            }
        }

        [Verifiable]
        public static class Domain
        {
            [Unverifiable]
            public static int Discount(int price, int pct)
            {
                Spec.Ensures<int>(r => r <= price, "A discount never exceeds the price.", clause: "C2");
                return price * pct;
            }
        }
        """;

    [Fact]
    public async Task Clauses_ContractsThatAreNeverProvedCountAsCoverage()
    {
        // BUG: C1 is named only by a contract outside [Verifiable] scope, C2 only by an [Unverifiable] method. Neither
        // contract is proved (both bodies break them), yet both clauses count as covered: no VER402, and the build is
        // clean.
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(
            UnverifiedCoverage,
            new List<(string, string)> { ("/proj/verifiable.clauses.json", Manifest) },
            new ClauseCoverageAnalyzer(), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diags, d => d.Id == "VER402");
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("VER") && d.Severity == DiagnosticSeverity.Error);
    }

    // ---- R5: one-answer check ------------------------------------------------------------------------------------

    [Fact]
    public async Task OneAnswer_APartialMethodWithAnOpenContract()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable] public static partial class Rates
            {
                public static partial int Weak(int n);

                public static partial int Weak(int n)
                {
                    Spec.Requires(n >= 1 && n <= 30, "Short.");
                    Spec.Ensures<int>(r => r >= n * 90 && r <= n * 100, "Within the band.");
                    return n * 100;
                }
            }
            """;
        var props = new Dictionary<string, string> { ["VerifiableRequireOneAnswer"] = "true" };
        var diagnostics = await AnalyzerConfigTestHarness.AnalyzeAsync([("Rates.cs", source)], null, null, props, new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(diagnostics, d => d.Id == "VER410");
    }

    // ---- R8: migrations ------------------------------------------------------------------------------------------

    private const string MigrationTypes = """
        using Verifiable.Contracts;

        public sealed record OldStay(int Nights, int Guests, string Notes)
        {
            [Invariant("Stays are 1 to 30 nights.")]
            public bool ShortStay => Nights >= 1 && Nights <= 30;

            [Invariant("1 to 4 guests.")]
            public bool FewGuests => Guests >= 1 && Guests <= 4;
        }

        public sealed record NewStay(int Nights, int Adults)
        {
            [Invariant("Stays are 1 to 14 nights.")]
            public bool ShortStay => Nights >= 1 && Nights <= 14;

            [Invariant("1 to 4 adults.")]
            public bool FewAdults => Adults >= 1 && Adults <= 4;
        }

        """;

    private static async Task<List<Diagnostic>> RunMigration(string migrations)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            MigrationTypes + migrations,
            new MigrationAnalyzer(), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        return diags.Where(d => d.Id.StartsWith("VER") && d.Severity == DiagnosticSeverity.Error).ToList();
    }

    [Fact]
    public async Task Migration_TheSameMappingWithoutAPrecondition_IsRefuted()
    {
        // Control: stays of 15 to 30 nights break the new 14-night invariant.
        var diags = await RunMigration("""
            [Verifiable]
            public static class Migrations
            {
                [Migration(Drops = new[] { "Notes" })]
                public static NewStay Migrate(OldStay old) => new NewStay(old.Nights, old.Guests);
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task Migration_APreconditionNarrowsEveryOldValueAndReadsTheDroppedField()
    {
        // Fixed (#88): a Spec.Requires on a migration would be assumed, so the new invariant would be "proved" only for
        // old stays of at most 14 nights. A precondition on a migration is VER112, and mentioning `old.Notes` in a
        // contract does not count as reading it, so the dropped field still needs a `Drops` entry (VER113).
        var diags = await RunMigration("""
            [Verifiable]
            public static class Migrations
            {
                [Migration]
                public static NewStay Migrate(OldStay old)
                {
                    Spec.Requires(old.Nights <= 14 && old.Notes.Length >= 0, "Short stays only.");
                    return new NewStay(old.Nights, old.Guests);
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER112" && d.GetMessage().Contains("precondition"));
        Assert.Contains(diags, d => d.Id == "VER113" && d.GetMessage().Contains("`Notes`"));
    }

    [Fact]
    public async Task Migration_PassingTheWholeOldValueToAHelperCountsAsReadingEveryField()
    {
        // Fixed (#88): `Cap(old)` reads only Nights, and passing `old` to it counts as reading just that, so `Notes` is
        // dropped without a `Drops` entry: VER113.
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            MigrationTypes + """
            [Verifiable]
            public static class Migrations
            {
                [Migration]
                public static NewStay Migrate(OldStay old) => new NewStay(Cap(old), old.Guests);

                public static int Cap(OldStay s)
                {
                    Spec.Ensures<int>(r => r >= 1 && r <= 14, "Capped.");
                    return s.Nights > 14 ? 14 : s.Nights;
                }
            }
            """,
            new MigrationAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER113" && d.GetMessage().Contains("`Notes`"));
        Assert.DoesNotContain(diags, d => d.Id == "VER113" && !d.GetMessage().Contains("`Notes`"));
    }
}
