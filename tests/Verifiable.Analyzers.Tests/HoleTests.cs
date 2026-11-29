using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

public sealed class HoleTests
{
    private const string Manifest = """
        { "clauses": [
            { "id": "C3", "text": "A booking never overlaps an existing one." },
            { "id": "C4", "text": "Unused." }
        ] }
        """;

    private const string Book = """
        using Verifiable.Contracts;

        namespace Bookings;

        [Verifiable]
        public static class Schedule
        {
            public static int Book(int start, int end)
            {
                Spec.Requires(start >= 0 && end <= 1000 && start < end, "In range.", clause: "C3");
                Spec.Ensures<int>(r => r > 0, "Positive length.", clause: "C3");
                return Spec.Hole<int>("C3");
            }
        }
        """;

    private static readonly DiagnosticAnalyzer[] All =
        [new HoleAnalyzer(), new ClauseCoverageAnalyzer(), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static async Task<List<Diagnostic>> Run(string source, string? manifest = Manifest, bool agent = false)
    {
        var files = manifest is null
            ? new List<(string, string)>()
            : new List<(string, string)> { ("/proj/verifiable.clauses.json", manifest) };
        var props = new Dictionary<string, string> { ["build_property.VerifiableAgent"] = agent ? "1" : "false" };
        var diags = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(source, files, props, All);
        return diags.Where(d => d.Id.StartsWith("VER") || d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error).ToList();
    }

    [Fact]
    public async Task Hole_FailsWithOwnDiagnostic_NamingClauseAndText()
    {
        var diags = await Run(Book);
        var hole = Assert.Single(diags, d => d.Id == "VER408");
        Assert.Equal(DiagnosticSeverity.Error, hole.Severity);
        var message = hole.GetMessage();
        Assert.Contains("Bookings.Schedule.Book(int, int)", message);
        Assert.Contains("clause C3", message);
        Assert.Contains("A booking never overlaps an existing one.", message);
        Assert.Contains("Spec.Hole", hole.Location.SourceTree!.GetText().ToString(hole.Location.SourceSpan));
        Assert.DoesNotContain(diags, d => d.Id is "VER005" or "VER101" or "VER102" or "VER401" or "VER404");
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS"));
    }

    [Fact]
    public async Task Hole_WithoutManifest_HasNoClauseText()
    {
        var diags = await Run(Book, manifest: null);
        var hole = Assert.Single(diags, d => d.Id == "VER408");
        Assert.Contains("clause C3", hole.GetMessage());
        Assert.DoesNotContain("overlaps", hole.GetMessage());
    }

    [Fact]
    public async Task AHole_IsVer408Only_NotAlsoAnUnverifiedCall()
    {
        // #93: the gatekeeper used to report every Spec.Hole as VER006 (a call out of the verified world) as well.
        var diags = await Run(Book);
        Assert.Single(diags, d => d.Id == "VER408");
        Assert.DoesNotContain(diags, d => d.Id == "VER006");

        var statement = await Run(Book.Replace("return Spec.Hole<int>(\"C3\");", "Spec.Hole(\"C3\");\n        return 1;"));
        Assert.Single(statement, d => d.Id == "VER408");
        Assert.DoesNotContain(statement, d => d.Id == "VER006");
    }

    [Fact]
    public async Task VoidHole_AsStatement()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Log
            {
                public static void Touch(int x)
                {
                    Spec.Requires(x > 0, "Positive.");
                    Spec.Hole("C4");
                }
            }
            """;
        var diags = await Run(source);
        Assert.Single(diags, d => d.Id == "VER408");
        Assert.DoesNotContain(diags, d => d.Id is "VER005" or "VER101" or "VER102");
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("CS"));
    }

    [Fact]
    public async Task HoleWithoutClause_IsStillAnError()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class A
            {
                public static int F(int x)
                {
                    Spec.Requires(x > 0 && x < 10, "Small.");
                    return Spec.Hole<int>();
                }
            }
            """;
        var diags = await Run(source, manifest: null);
        var hole = Assert.Single(diags, d => d.Id == "VER408");
        Assert.DoesNotContain("clause", hole.GetMessage().Split('.')[0]);
    }

    [Fact]
    public async Task HoleClause_MustBeConstant_AndKnown()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class A
            {
                public static int F(string c) => Spec.Hole<int>(c);
                public static int G() => Spec.Hole<int>("C99");
            }
            """;
        var diags = await Run(source);
        Assert.Contains(diags, d => d.Id == "VER404");
        Assert.Contains(diags, d => d.Id == "VER401" && d.GetMessage().Contains("C99"));
        Assert.Equal(2, diags.Count(d => d.Id == "VER408"));
    }

    [Fact]
    public async Task Hole_IsNotCoverage_ForVer402()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class A
            {
                public static int F() => Spec.Hole<int>("C4");
            }
            """;
        var diags = await Run(source);
        Assert.Contains(diags, d => d.Id == "VER402" && d.GetMessage().Contains("C4"));
        Assert.Contains(diags, d => d.Id == "VER402" && d.GetMessage().Contains("C3"));
        Assert.Single(diags, d => d.Id == "VER408");
    }

    [Fact]
    public async Task MethodWithHole_IsNotProved_AndItsOtherObligationsAreNotReported()
    {
        // The postcondition is false for the code that is there; a hole means nothing is checked, so only VER408 shows.
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class A
            {
                public static int F(int x)
                {
                    Spec.Requires(x > 0 && x < 100, "Small.");
                    Spec.Ensures<int>(r => r < 0, "Impossible with x > 0.");
                    if (x > 50)
                    {
                        return x;
                    }
                    return Spec.Hole<int>();
                }
            }
            """;
        var diags = await Run(source, manifest: null);
        Assert.Single(diags, d => d.Id == "VER408");
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER102" or "VER103" or "VER105" or "VER106");

        // Once the hole is filled in, the same contract is refuted: the hole was what hid it.
        var filled = await Run(source.Replace("return Spec.Hole<int>();", "return 0;"), manifest: null);
        Assert.Contains(filled, d => d.Id == "VER102");
        Assert.DoesNotContain(filled, d => d.Id == "VER408");
    }

    [Fact]
    public async Task CallerOfHoledMethod_StillProvedAgainstItsContract()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class A
            {
                public static int Pos(int x)
                {
                    Spec.Requires(x > 0 && x < 100, "Small.");
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    return Spec.Hole<int>();
                }

                public static int Caller(int y)
                {
                    Spec.Requires(y > 0 && y < 50, "Small.");
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    return Pos(y);
                }

                public static int BadCaller(int y)
                {
                    Spec.Requires(y > 0 && y < 50, "Small.");
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    return Pos(y + 100);
                }
            }
            """;
        var diags = await Run(source, manifest: null);
        Assert.Single(diags, d => d.Id == "VER408");
        var failures = diags.Where(d => d.Id == "VER102").ToList();
        Assert.Single(failures);
        Assert.Contains("BadCaller", failures[0].GetMessage());
    }

    [Fact]
    public async Task AgentMode_ListsHoleWithSignatureContractsAndClauseText()
    {
        var diags = await Run(Book, agent: true);
        var hole = Assert.Single(diags, d => d.Id == "VER408");
        var message = hole.GetMessage();
        var lines = message.Split('\n');
        var record = Assert.Single(lines, l => l.StartsWith("<verifiable-hole>"));
        Assert.EndsWith("</verifiable-hole>", record);
        var json = record["<verifiable-hole>".Length..^"</verifiable-hole>".Length];
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("VER408", root.GetProperty("rule").GetString());
        Assert.Equal("M:Bookings.Schedule.Book(System.Int32,System.Int32)", root.GetProperty("symbol").GetString());
        Assert.Equal("public static int Book(int start, int end)", root.GetProperty("signature").GetString());
        Assert.Equal("TestInput.cs", root.GetProperty("file").GetString());
        Assert.Equal(12, root.GetProperty("line").GetInt32());
        Assert.Equal("C3", root.GetProperty("clause").GetString());
        Assert.Equal("A booking never overlaps an existing one.", root.GetProperty("clauseText").GetString());
        var contracts = root.GetProperty("contracts").EnumerateArray().ToList();
        Assert.Equal(["Requires", "Ensures"], contracts.Select(c => c.GetProperty("kind").GetString()!).ToArray());
        Assert.Equal("In range.", contracts[0].GetProperty("because").GetString());
        Assert.Contains("r > 0", contracts[1].GetProperty("text").GetString());
        Assert.Equal("C3", contracts[1].GetProperty("clause").GetString());
    }

    [Fact]
    public async Task NoAgentMode_NoRecord()
    {
        var diags = await Run(Book);
        Assert.DoesNotContain("<verifiable-hole>", Assert.Single(diags, d => d.Id == "VER408").GetMessage());
    }

    [Fact]
    public async Task AgentMode_ManifestLess_ClauseTextIsNull()
    {
        var diags = await Run(Book, manifest: null, agent: true);
        var message = Assert.Single(diags, d => d.Id == "VER408").GetMessage();
        Assert.Contains("\"clauseText\":null", message);
        Assert.Contains("\"clause\":\"C3\"", message);
    }
}
