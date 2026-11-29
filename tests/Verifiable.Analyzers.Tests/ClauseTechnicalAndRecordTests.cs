using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Technical contracts (<c>clause: "-"</c>, #77) stay out of the VER403 gate, and <c>[Clause]</c> on records (#76)
/// counts as coverage, is checked like any clause ID, and is hashed by the contract lock.
/// </summary>
public sealed class ClauseTechnicalAndRecordTests
{
    private const string Manifest = """
        { "clauses": [
            { "id": "C1", "text": "Prices are never negative." },
            { "id": "L1", "text": "Every loan has a book and a member." }
        ] }
        """;

    private static async Task<List<Diagnostic>> Run(string source, string? manifest = Manifest)
    {
        var files = manifest is null
            ? new List<(string, string)>()
            : new List<(string, string)> { ("/proj/Verifiable.Clauses.JSON", manifest) };
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(source, files, new ClauseCoverageAnalyzer());
        return diags.Where(d => d.Id.StartsWith("VER4") || d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error).ToList();
    }

    private static string Methods(string extra = "") => $$"""
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public static class Rules
        {
            public static int Span(int start, int end)
            {
                Spec.Requires(start >= 0 && end <= 1000 && start < end, "Ordered.", clause: "C1");
                {{extra}}
                Spec.Ensures<int>(r => r > 0, "Positive.", clause: "C1");
                return end - start;
            }

            public static int Sum(int n)
            {
                Spec.Requires(n >= 0 && n <= 100, "Small.", clause: "C1");
                Spec.Ensures<int>(r => r >= 0, "Non-negative.", clause: "C1");
                var total = 0;
                for (var i = 0; i < n; i++)
                {
                    Spec.LoopInvariant(total >= 0 && total <= i * 100, "Bounded.");
                    Spec.Decreases(n - i, "One per step.");
                    total += i;
                }
                return total;
            }
        }
        """;

    private const string LoanClauseManifest = """{ "clauses": [ { "id": "C1" }, { "id": "L1" } ] }""";

    // ---- #77 ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task LoopInvariantAndDecreases_NeverNeedAClause()
    {
        // L1 stays uncovered (VER402); nothing is reported as a missing clause.
        var diags = await Run(Methods());
        Assert.DoesNotContain(diags, d => d.Id == "VER403");
        Assert.Single(diags, d => d.Id == "VER402");
    }

    [Fact]
    public async Task LoopInvariantWithAClause_IsStillAllowedAndCounts()
    {
        var diags = await Run(Methods().Replace("\"Bounded.\"", "\"Bounded.\", clause: \"L1\""));
        Assert.Empty(diags);
    }

    [Fact]
    public async Task TechnicalRequires_IsNotVER403_NotVER401_AndDoesNotCoverAnything()
    {
        var diags = await Run(Methods("Spec.Requires(start < 900, \"Keeps the sum in range.\", clause: \"-\");"));
        Assert.DoesNotContain(diags, d => d.Id is "VER403" or "VER401" or "VER404");
        // "-" never covers: L1 is still uncovered.
        Assert.Contains(diags, d => d.Id == "VER402" && d.GetMessage().Contains("L1"));
    }

    [Fact]
    public async Task TechnicalEnsures_Positional_IsNotVER403()
    {
        var diags = await Run(Methods("Spec.Ensures<int>(r => r < 2000, \"Bounded.\", \"-\");"));
        Assert.DoesNotContain(diags, d => d.Id is "VER403" or "VER401");
    }

    [Fact]
    public async Task SpecTechnicalConstant_IsTheTechnicalMarker_OnCallsAndAttributes()
    {
        var diags = await Run(Methods("Spec.Requires(start < 900, \"Range.\", clause: Spec.Technical);"));
        Assert.DoesNotContain(diags, d => d.Id is "VER403" or "VER401" or "VER404");
        Assert.Equal("-", Verifiable.Contracts.Spec.Technical);

        const string attr = """
            using Verifiable.Contracts;

            [TypeAlias<decimal>("Prices are never negative", Clause = Spec.Technical)]
            public readonly partial record struct Price
            {
                public static bool IsValid(decimal value) => value >= 0m;
            }
            """;
        Assert.DoesNotContain(await Run(attr), d => d.Id is "VER403" or "VER401" or "VER404");
    }

    [Fact]
    public async Task ConstFieldClauseIds_AreAccepted_AndChecked()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Rules
            {
                private const string Ordered = "C1";
                private const string Typo = "C9";

                public static int Span(int start, int end)
                {
                    Spec.Requires(start >= 0 && end <= 1000 && start < end, "Ordered.", clause: Ordered);
                    Spec.Ensures<int>(r => r > 0, "Positive.", clause: Typo);
                    return end - start;
                }
            }

            [Clause("L1")]
            public sealed record Loan(int Book);
            """;
        var diags = await Run(source);
        Assert.Single(diags, d => d.Id == "VER401" && d.GetMessage().Contains("C9"));
        Assert.DoesNotContain(diags, d => d.Id is "VER402" or "VER403" or "VER404");
    }

    [Fact]
    public async Task HoleWithSpecTechnical_IsVER404() =>
        Assert.Single(await Run("""
            using Verifiable.Contracts;

            [Verifiable]
            public static class Holes
            {
                public static int Twice(int x)
                {
                    Spec.Requires(x >= 0 && x <= 1000, "Small.", clause: "C1");
                    return Spec.Hole<int>(Spec.Technical);
                }
            }
            """), d => d.Id == "VER404");

    [Fact]
    public async Task ContractWithNoClauseAtAll_StillVER403()
    {
        var diags = await Run(Methods("Spec.Requires(start < 900, \"Keeps the sum in range.\");"));
        Assert.Single(diags, d => d.Id == "VER403");
    }

    [Fact]
    public async Task TechnicalAttribute_ClauseDash_IsNotVER403()
    {
        const string source = """
            using Verifiable.Contracts;

            [TypeAlias<decimal>("Prices are never negative", Clause = "-")]
            public readonly partial record struct Price
            {
                public static bool IsValid(decimal value) => value >= 0m;
            }
            """;
        var diags = await Run(source);
        Assert.DoesNotContain(diags, d => d.Id is "VER403" or "VER401" or "VER404");
    }

    [Fact]
    public async Task TechnicalContract_WithoutManifest_IsNotInvalid() =>
        Assert.Empty(await Run(Methods("Spec.Requires(start < 900, \"Range.\", clause: \"-\");"), manifest: null));

    [Fact]
    public async Task HoleWithTheTechnicalMarker_IsVER404()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Holes
            {
                public static int Twice(int x)
                {
                    Spec.Requires(x >= 0 && x <= 1000, "Small.", clause: "C1");
                    return Spec.Hole<int>("-");
                }
            }
            """;
        var diags = await Run(source);
        var d = Assert.Single(diags, x => x.Id == "VER404");
        Assert.Contains("Spec.Hole", d.GetMessage());
        Assert.DoesNotContain(diags, x => x.Id == "VER401");
    }

    [Fact]
    public async Task TechnicalContract_IsStillProved()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Bad
            {
                public static int Inc(int x)
                {
                    Spec.Requires(x >= 0 && x < 100, "Small.", clause: "-");
                    Spec.Ensures<int>(r => r > x + 1, "Wrong.", clause: "-");
                    return x + 1;
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new Verifiable.Analyzers.Smt.VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public void ClauseIds_TreatsTheTechnicalMarkerAsNoClause()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            class C { void M() { Spec.Requires(true, "x", clause: "-"); Spec.Requires(true, "x", clause: "C1"); } }
            """);
        var calls = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToList();
        Assert.Null(ClauseIds.FromSpecCall(calls[0]));
        Assert.Equal("C1", ClauseIds.FromSpecCall(calls[1]));
    }

    // ---- #76 ------------------------------------------------------------------------------------------------------

    // Normalised to LF: on a Windows checkout the file has CRLF, and the tests below replace lines ending in "\n".
    private static readonly string Loan = """
        using Verifiable.Contracts;

        namespace Sample;

        [Clause("L1")]
        public sealed record Loan(int Book, int Member);

        [TypeAlias<decimal>("Prices are never negative", Clause = "C1")]
        public readonly partial record struct Price
        {
            public static bool IsValid(decimal value) => value >= 0m;
        }
        """.ReplaceLineEndings("\n");

    [Fact]
    public async Task ClauseOnType_CoversTheClause() => Assert.Empty(await Run(Loan));

    [Theory]
    [InlineData("public sealed record Loan([Clause(\"L1\")] int Book, int Member);")]
    [InlineData("public sealed record Loan([property: Clause(\"L1\")] int Book, int Member);")]
    [InlineData("public sealed class Loan { [Clause(\"L1\")] public int Book { get; init; } }")]
    [InlineData("public sealed class Loan { [Clause(\"L1\")] public int Book; }")]
    [InlineData("[Clause(\"X9\")] [Clause(\"L1\")] public sealed class Loan { }")]
    public async Task ClauseOnPropertyFieldOrParameter_CoversTheClause(string declaration)
    {
        var source = Loan.Replace("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", declaration);
        var diags = await Run(source);
        if (declaration.Contains("X9"))
        {
            Assert.Single(diags, d => d.Id == "VER401" && d.GetMessage().Contains("X9"));
            Assert.DoesNotContain(diags, d => d.Id == "VER402");
        }
        else
        {
            Assert.Empty(diags);
        }
    }

    [Fact]
    public async Task WithoutTheAttribute_TheClauseIsUncovered()
    {
        var diags = await Run(Loan.Replace("[Clause(\"L1\")]\n", string.Empty));
        Assert.Single(diags, d => d.Id == "VER402" && d.GetMessage().Contains("L1"));
    }

    [Fact]
    public async Task UnknownClauseOnARecord_IsVER401()
    {
        var diags = await Run(Loan.Replace("\"L1\"", "\"L7\""));
        var d = Assert.Single(diags, x => x.Id == "VER401");
        Assert.Contains("Sample.Loan", d.GetMessage());
        Assert.Contains("L7", d.GetMessage());
    }

    [Fact]
    public async Task ClauseDash_OnARecord_IsAnError()
    {
        var diags = await Run(Loan.Replace("\"L1\"", "\"-\""));
        var d = Assert.Single(diags, x => x.Id == "VER404");
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("meaningless", d.GetMessage());
        Assert.DoesNotContain(diags, x => x.Id == "VER401");
    }

    [Fact]
    public async Task ClauseSpecTechnical_OnARecord_IsAnError() =>
        Assert.Single(await Run(Loan.Replace("\"L1\"", "Spec.Technical")), d => d.Id == "VER404");

    [Fact]
    public async Task ClauseWithWhitespace_IsVER404() =>
        Assert.Single(await Run(Loan.Replace("\"L1\"", "\"L 1\"")), d => d.Id == "VER404");

    [Fact]
    public async Task ClauseOnARecord_WithoutManifest_StaysSilent() =>
        Assert.Empty(await Run(Loan, manifest: null));

    [Fact]
    public async Task ClauseOnARecord_IsNotReportedTwice()
    {
        // A record parameter is also a property and a constructor parameter; the unknown ID is still one finding.
        var source = Loan.Replace("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", "public sealed record Loan([Clause(\"L7\")] int Book, int Member);");
        Assert.Single(await Run(source), d => d.Id == "VER401");
    }

    // ---- the lock hashes [Clause] ---------------------------------------------------------------------------------

    private static string Hash(string source, string id)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), path: "T.cs");
        var compilation = CSharpCompilation.Create(
            "LockTest",
            [tree],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var symbol = ContractLockChecker.Resolve(compilation, id);
        Assert.NotNull(symbol);
        return ContractFingerprint.Compute(symbol!, compilation)!.Hash;
    }

    [Theory]
    [InlineData("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", "[Clause(\"L2\")]\npublic sealed record Loan(int Book, int Member);")]
    [InlineData("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", "public sealed record Loan(int Book, int Member);")]
    [InlineData("public sealed record Loan([Clause(\"L1\")] int Book, int Member);", "public sealed record Loan([Clause(\"L2\")] int Book, int Member);")]
    [InlineData("public sealed record Loan([Clause(\"L1\")] int Book, int Member);", "public sealed record Loan(int Book, int Member);")]
    [InlineData("public sealed class Loan { [Clause(\"L1\")] public int Book; }", "public sealed class Loan { [Clause(\"L2\")] public int Book; }")]
    [InlineData("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", "[Clause(\"L1\")] [Clause(\"L2\")]\npublic sealed record Loan(int Book, int Member);")]
    public void Lock_HashChangesWhenAClauseOnARecordChanges(string before, string after)
    {
        var a = Loan.Replace("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", before);
        var b = Loan.Replace("[Clause(\"L1\")]\npublic sealed record Loan(int Book, int Member);", after);
        Assert.NotEqual(Hash(a, "T:Sample.Loan"), Hash(b, "T:Sample.Loan"));
    }

    [Fact]
    public void Lock_RecordClauseCountsAsAContract()
    {
        var tree = CSharpSyntaxTree.ParseText(Loan, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create("L", [tree], AnalyzerTestHarness.CollectDefaultReferences(null));
        Assert.True(ContractFingerprint.Compute(ContractLockChecker.Resolve(compilation, "T:Sample.Loan")!, compilation)!.HasContract);
    }

    [Fact]
    public void Lock_HashChangesWhenAPropertyClauseChanges()
    {
        const string template = "namespace Sample; public sealed class Loan { [Verifiable.Contracts.Clause(\"L1\")] public int Book { get; init; } }";
        Assert.NotEqual(Hash(template, "P:Sample.Loan.Book"), Hash(template.Replace("L1", "L2"), "P:Sample.Loan.Book"));
    }

    [Fact]
    public void Lock_IgnoresFormattingOfClauseAttributes() =>
        Assert.Equal(
            Hash(Loan, "T:Sample.Loan"),
            Hash(Loan.Replace("[Clause(\"L1\")]", "[ Clause( \"L1\" ) ] // note"), "T:Sample.Loan"));

    [Fact]
    public void Lock_HashChangesWhenAContractGoesTechnical()
    {
        const string template = """
            using Verifiable.Contracts;
            namespace Sample;
            public static class Rules
            {
                public static int Id(int x)
                {
                    Spec.Requires(x >= 0 && x < 10, "Small.", clause: "C1");
                    return x;
                }
            }
            """;
        const string id = "M:Sample.Rules.Id(System.Int32)";
        Assert.NotEqual(Hash(template, id), Hash(template.Replace("\"C1\"", "\"-\""), id));
    }

    [Fact]
    public async Task LockAnalyzer_ReportsVER405_WhenARecordClauseChanges()
    {
        var lockText = ContractLockFile.Serialize([("T:Sample.Loan", Hash(Loan, "T:Sample.Loan"), (string?)"L1")]);
        var changed = Loan.Replace("\"L1\"", "\"L2\"");
        var files = new List<(string, string)> { ("/proj/Verifiable.Lock.JSON", lockText) };
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(changed, files, new ContractLockAnalyzer());
        Assert.Single(diags, d => d.Id == "VER405");
        var same = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(Loan, files, new ContractLockAnalyzer());
        Assert.DoesNotContain(same, d => d.Id == "VER405");
    }

    // Issue #111: Clause on [ValueTable], [EffectiveFrom] and [Migration] is read like the one on [TypeAlias].
    private static string DatedSource(string tableClause, string versionClause, string migrationClause) => $$"""
        using System;
        using Verifiable.Contracts;

        namespace Sample;

        [ValueTable<int>("2026-01-01", 5, Clause = {{tableClause}})]
        public static partial class Fee;

        public sealed record OldOne(int A);
        public sealed record NewOne(int A);

        [Verifiable]
        public static class Rules
        {
            [EffectiveFrom("2026-01-01", Rule = "Cap", Clause = {{versionClause}})]
            public static int CapV1(int x)
            {
                Spec.Requires(x >= 0 && x <= 100, "Small.", clause: Spec.Technical);
                Spec.Ensures<int>(r => r == x, "Same.", clause: Spec.Technical);
                return x;
            }

            [Migration(Clause = {{migrationClause}})]
            public static NewOne Move(OldOne o)
            {
                Spec.Requires(o.A >= 0 && o.A <= 100, "Small.", clause: Spec.Technical);
                Spec.Ensures<NewOne>(r => r.A == o.A, "Same.", clause: Spec.Technical);
                return new NewOne(o.A);
            }
        }
        """;

    [Fact]
    public async Task DatedRuleClauses_CoverTheManifest()
    {
        var diags = await Run(DatedSource("\"C1\"", "\"L1\"", "\"L1\""));
        Assert.DoesNotContain(diags, d => d.Id is "VER401" or "VER402" or "VER404");
    }

    [Theory]
    [InlineData("\"Nope\"", "\"L1\"", "\"L1\"")]
    [InlineData("\"C1\"", "\"Nope\"", "\"L1\"")]
    [InlineData("\"C1\"", "\"L1\"", "\"Nope\"")]
    public async Task DatedRuleClause_NotInManifest_IsVER401(string t, string v, string m)
    {
        var diags = await Run(DatedSource(t, v, m));
        Assert.Contains(diags, d => d.Id == "VER401");
    }

    [Theory]
    [InlineData("\"C 1\"", "\"L1\"", "\"L1\"")]
    [InlineData("\"C1\"", "\"\"", "\"L1\"")]
    [InlineData("\"C1\"", "\"L1\"", "\" \"")]
    public async Task DatedRuleClause_WithWhitespace_IsVER404(string t, string v, string m)
    {
        var diags = await Run(DatedSource(t, v, m));
        Assert.Contains(diags, d => d.Id == "VER404");
    }

    [Fact]
    public async Task DatedRuleClauses_AreTheOnlyCoverage_WhenNothingElseNamesThem()
    {
        // Without the clauses on the dated attributes, C1 and L1 would be uncovered.
        var diags = await Run(DatedSource("null", "null", "null"));
        Assert.Equal(2, diags.Count(d => d.Id == "VER402"));
    }

    [Fact]
    public async Task MigrationOutsideVerifiableScope_DoesNotCover()
    {
        var src = DatedSource("\"C1\"", "\"L1\"", "\"L1\"").ReplaceLineEndings("\n").Replace("[Verifiable]\n", "[Unverifiable]\n");
        var diags = await Run(src);
        Assert.Contains(diags, d => d.Id == "VER402");
    }
}
