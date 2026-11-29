using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// The <c>clauses</c> report and the export for technical contracts (<c>clause: "-"</c>, #77) and
/// <c>[Clause]</c> on records (#76).
/// </summary>
public sealed class ClauseTechnicalAndRecordQueryTests
{
    private const string Source = """
        using Verifiable.Contracts;

        namespace Loans;

        [Clause("L1")]
        public sealed record Loan(int Book, int Member);

        public sealed record Reservation([Clause("L2")] int Book, int Member)
        {
            [Clause("L3")]
            public int Days { get; init; }
        }

        [Verifiable]
        public static class Rules
        {
            public static int Fee(int days)
            {
                Spec.Requires(days >= 0 && days <= 100, "Loans are short.", clause: "C1");
                Spec.Requires(days < 90, "Keeps the fee in range.", clause: Spec.Technical);
                Spec.Ensures<int>(r => r >= 0, "No negative fees.", clause: "C1");
                var total = 0;
                for (var i = 0; i < days; i++)
                {
                    Spec.LoopInvariant(total >= 0 && total <= i * 2, "Bounded.");
                    Spec.Decreases(days - i, "One per step.");
                    total += 2;
                }
                return total;
            }

            public static int Late(int days)
            {
                Spec.Requires(days >= 0 && days <= 100, "Loans are short.");
                Spec.Ensures<int>(r => r >= 0, "No negative fees.", clause: "-");
                return days;
            }
        }
        """;

    private static (int Code, string Out, string Err) Cli(params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = Program.Run(args, null, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static string Project(string manifest)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-clause-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Loans.cs"), Source);
        File.WriteAllText(Path.Combine(dir, "verifiable.clauses.json"), manifest);
        return dir;
    }

    private static string FindFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(relative);
    }

    private const string Manifest = """
        { "clauses": [ { "id": "C1" }, { "id": "L1" }, { "id": "L2" }, { "id": "L3" } ] }
        """;

    [Fact]
    public void ClausesReport_ListsTechnicalContractsSeparately_AndSkipsLoopStructure()
    {
        var dir = Project(Manifest);
        try
        {
            var (code, stdout, stderr) = Cli("clauses", dir);
            Assert.True(string.IsNullOrWhiteSpace(stderr), stderr);
            Assert.Equal(0, code);
            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;

            var technical = root.GetProperty("technical").EnumerateArray().ToList();
            Assert.Equal(2, technical.Count);
            Assert.Equal(["ensures", "requires"], technical.Select(t => t.GetProperty("kind").GetString()!).OrderBy(x => x).ToArray());
            Assert.Contains(technical, t => t.GetProperty("symbol").GetString() == "Loans.Rules.Late(int)");
            Assert.Contains(technical, t => t.GetProperty("symbol").GetString() == "Loans.Rules.Fee(int)");

            // The only construct without a clause is the plain Requires in Late; loop invariant, decreases and "-" are not listed.
            var without = Assert.Single(root.GetProperty("constructsWithoutClause").EnumerateArray());
            Assert.Equal("Loans.Rules.Late(int)", without.GetProperty("symbol").GetString());
            Assert.Equal("requires", without.GetProperty("kind").GetString());

            // "-" is not a clause: no entry for it anywhere.
            Assert.DoesNotContain(root.GetProperty("clauses").EnumerateArray(), c => c.GetProperty("id").GetString() == "-");
            Assert.Empty(root.GetProperty("unknownClauses").EnumerateArray());
            Assert.Empty(root.GetProperty("invalidClauses").EnumerateArray());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ClausesReport_RecordClauses_CountAsCoverageWithKindClause()
    {
        var dir = Project(Manifest);
        try
        {
            var (code, stdout, _) = Cli("clauses", dir);
            Assert.Equal(0, code);
            using var doc = JsonDocument.Parse(stdout);
            Assert.Empty(doc.RootElement.GetProperty("uncoveredClauses").EnumerateArray());

            var byId = doc.RootElement.GetProperty("clauses").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!);
            foreach (var (id, symbol) in new[] { ("L1", "Loans.Loan"), ("L2", "Loans.Reservation.Book"), ("L3", "Loans.Reservation.Days") })
            {
                var construct = byId[id].GetProperty("constructs").EnumerateArray()
                    .First(c => c.GetProperty("kind").GetString() == "definition");
                Assert.Equal(symbol, construct.GetProperty("symbol").GetString());
                Assert.Equal("Loans.cs", construct.GetProperty("file").GetString());
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ClausesReport_RecordClauseNotInManifest_IsUnknown_AndTheDashIsInvalid()
    {
        var dir = Project("""{ "clauses": [ { "id": "C1" }, { "id": "L1" } ] }""");
        try
        {
            File.WriteAllText(Path.Combine(dir, "Dash.cs"), "using Verifiable.Contracts;\n[Clause(\"-\")] public sealed record Odd(int A);\n");
            var (code, stdout, _) = Cli("clauses", dir);
            Assert.Equal(1, code);
            using var doc = JsonDocument.Parse(stdout);
            var unknown = doc.RootElement.GetProperty("unknownClauses").EnumerateArray().Select(u => u.GetProperty("id").GetString()!).OrderBy(x => x).ToArray();
            Assert.Equal(["L2", "L3"], unknown);
            var invalid = Assert.Single(doc.RootElement.GetProperty("invalidClauses").EnumerateArray());
            Assert.Equal("Odd", invalid.GetProperty("symbol").GetString());
            Assert.Contains("meaningless", invalid.GetProperty("problem").GetString());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ClausesReport_ValidatesAgainstThePublishedSchema()
    {
        var dir = Project(Manifest);
        try
        {
            var schema = Json.Schema.JsonSchema.FromText(File.ReadAllText(FindFile("docs/schemas/clauses.v1.schema.json")));
            var (_, stdout, _) = Cli("clauses", dir, "--format", "json");
            var node = JsonNode.Parse(stdout);
            Assert.True(schema.Evaluate(node).IsValid);
            Assert.NotEmpty(node!["technical"]!.AsArray());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Export_RecordClauses_AreTheirOwnKind_AndTechnicalContractsAreFlagged()
    {
        var dir = Project(Manifest);
        try
        {
            var file = Path.Combine(dir, "Loans.cs");
            var (_, stdout, _) = Cli("export", "--file", file, "--format", "json");
            var schema = Json.Schema.JsonSchema.FromText(File.ReadAllText(FindFile("docs/schemas/export.v1.schema.json")));
            Assert.True(schema.Evaluate(JsonNode.Parse(stdout)).IsValid);

            using var doc = JsonDocument.Parse(stdout);
            var all = doc.RootElement.GetProperty("contracts").EnumerateArray().ToList();
            var records = all.Where(c => c.GetProperty("kind").GetString() == "definition")
                .ToDictionary(c => c.GetProperty("symbol").GetString()!, c => c.GetProperty("clause").GetString());
            Assert.Equal(3, records.Count);
            Assert.Equal("L1", records["Loan"]);
            Assert.Equal("L2", records["Reservation.Book"]);
            Assert.Equal("L3", records["Reservation.Days"]);
            var loan = all.First(c => c.GetProperty("symbol").GetString() == "Loan");
            Assert.Equal(JsonValueKind.Null, loan.GetProperty("expr").ValueKind);

            // "-" is exported as no clause, flagged technical; ordinary contracts have no such flag.
            var technical = all.Where(c => c.TryGetProperty("technical", out _)).ToList();
            Assert.Equal(2, technical.Count);
            Assert.All(technical, c => Assert.Equal(JsonValueKind.Null, c.GetProperty("clause").ValueKind));
            Assert.DoesNotContain(all, c => c.GetProperty("clause").ValueKind == JsonValueKind.String && c.GetProperty("clause").GetString() == "-");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
