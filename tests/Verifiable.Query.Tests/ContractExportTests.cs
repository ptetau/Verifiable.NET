using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Generators;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Requirement R2: every contract, type rule and invariant is exported in a stable, documented JSON
/// format with its symbol, expression tree, reason and clause; the same source gives byte-identical output.
/// </summary>
public sealed class ContractExportTests
{
    private const string Source = """
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        [TypeAlias<string>("Names are 1 to 100 characters.", Clause = "C1")]
        public readonly partial record struct Name
        {
            public static bool IsValid(string value) => value is { Length: >= 1 and <= 100 };
        }

        public sealed record Stay(int Nights, bool Vip)
        {
            [Invariant("A stay is at least one night.", Clause = "C2")]
            public bool AtLeastOneNight => Nights >= 1;
        }

        [Verifiable]
        public static class Rates
        {
            public static int Price(Stay s)
            {
                Spec.Requires(s.Nights >= 1 && s.Nights <= 30, "Stays are short.", clause: "C2");
                Spec.RequiresWhen(s.Vip, s.Nights <= 10, "VIP stays are capped.", clause: "C3");
                Spec.Ensures<int>(r => r > 0 && Spec.Implies(s.Vip, r <= int.MaxValue), "Prices are positive.", clause: "C4");
                return s.Vip ? s.Nights * 90 : s.Nights * 100;
            }

            public static int Sum(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 100 && Spec.ForAll(0, xs.Length, i => xs[i] >= 0 && xs[i] <= 1000), "Small non-negative values.");
                Spec.Ensures<int>(r => r >= 0, "Sums of non-negatives are non-negative.");
                Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Length, k => xs[k]), "The total of the values.");
                var total = 0;
                for (var i = 0; i < xs.Length; i++)
                {
                    Spec.LoopInvariant(total >= 0 && total <= i * 1000, "The running total stays in range.");
                    Spec.Decreases(xs.Length - i, "One item per step.");
                    total += xs[i];
                }
                return total;
            }
        }
        """;

    private static string Write()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "Rates.cs");
        File.WriteAllText(path, Source);
        return path;
    }

    private static string Run(params string[] args)
    {
        using var o = new StringWriter();
        Program.Run(args, null, o, new StringWriter());
        return o.ToString();
    }

    private static List<JsonElement> Contracts(string file) =>
        JsonDocument.Parse(Run("export", "--file", file, "--format", "json")).RootElement.GetProperty("contracts").EnumerateArray().Select(e => e.Clone()).ToList();

    [Fact]
    public void Export_CoversEveryKindWithSymbolReasonAndClause()
    {
        var all = Contracts(Write());
        var kinds = all.Select(c => (c.GetProperty("kind").GetString(), c.GetProperty("symbol").GetString())).ToList();

        Assert.Contains(("typeAlias", "Name"), kinds);
        Assert.Contains(("invariant", "Stay.AtLeastOneNight"), kinds);
        Assert.Equal(2, kinds.Count(k => k == ("requires", "Rates.Price(Stay)")));
        Assert.Contains(("ensures", "Rates.Price(Stay)"), kinds);
        Assert.Contains(("loopInvariant", "Rates.Sum(ImmutableArray<int>)"), kinds);
        Assert.Contains(("decreases", "Rates.Sum(ImmutableArray<int>)"), kinds);

        var vip = all.Single(c => c.GetProperty("clause").GetString() == "C3");
        Assert.Equal("VIP stays are capped.", vip.GetProperty("reason").GetString());
        Assert.Equal("member", vip.GetProperty("guard").GetProperty("op").GetString());
        Assert.Equal("le", vip.GetProperty("expr").GetProperty("op").GetString());

        var ens = all.Single(c => c.GetProperty("clause").GetString() == "C4");
        Assert.Equal("r", ens.GetProperty("result").GetString());
        Assert.Equal("result", ens.GetProperty("expr").GetProperty("left").GetProperty("left").GetProperty("op").GetString());
        var implies = ens.GetProperty("expr").GetProperty("right");
        Assert.Equal("implies", implies.GetProperty("op").GetString());
        Assert.Equal("static", implies.GetProperty("right").GetProperty("right").GetProperty("op").GetString());
    }

    [Fact]
    public void ExpressionTrees_HaveNoFallbacksForTheSupportedForms()
    {
        var all = Contracts(Write());
        var json = string.Join("\n", all.Select(c => c.GetRawText()));
        Assert.DoesNotContain("\"op\":\"csharp\"", json);

        var name = all.Single(c => c.GetProperty("symbol").GetString() == "Name").GetProperty("expr");
        Assert.Equal("and", name.GetProperty("op").GetString());
        Assert.Equal("notNull", name.GetProperty("left").GetProperty("op").GetString());
        var length = name.GetProperty("right").GetProperty("left");
        Assert.Equal("ge", length.GetProperty("op").GetString());
        Assert.Equal("Length", length.GetProperty("left").GetProperty("name").GetString());

        var forall = all.First(c => c.GetProperty("kind").GetString() == "requires" && c.GetProperty("symbol").GetString()!.StartsWith("Rates.Sum"))
            .GetProperty("expr").GetProperty("right");
        Assert.Equal("forall", forall.GetProperty("op").GetString());
        Assert.Equal("i", forall.GetProperty("variable").GetString());
        Assert.Equal("index", forall.GetProperty("body").GetProperty("left").GetProperty("left").GetProperty("op").GetString());

        var sum = all.Single(c => c.GetProperty("reason").GetString() == "The total of the values.").GetProperty("expr").GetProperty("right");
        Assert.Equal("sum", sum.GetProperty("op").GetString());
        Assert.Equal("int", sum.GetProperty("type").GetString());
        Assert.Equal("k", sum.GetProperty("variable").GetString());
        Assert.Equal("const", sum.GetProperty("from").GetProperty("op").GetString());
        Assert.Equal("member", sum.GetProperty("to").GetProperty("op").GetString());
        Assert.Equal("index", sum.GetProperty("body").GetProperty("op").GetString());
    }

    [Fact]
    public void Export_IsByteIdenticalAndTheFileHoldsEverything()
    {
        var file = Write();
        var dir = Path.GetDirectoryName(file)!;
        Assert.Equal(Run("export", "--file", file, "--format", "json"), Run("export", "--file", file, "--format", "json"));

        var a = Path.Combine(dir, "a.json");
        var b = Path.Combine(dir, "b.json");
        Run("export", "--file", file, "--out", a, "--format", "json");
        Run("export", "--file", file, "--out", b, "--limit", "1", "--format", "json");
        Assert.Equal(File.ReadAllText(a), File.ReadAllText(b));
        var doc = JsonDocument.Parse(File.ReadAllText(a)).RootElement;
        Assert.Equal(doc.GetProperty("page").GetProperty("total").GetInt32(), doc.GetProperty("contracts").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("page").GetProperty("nextCursor").ValueKind);
    }

    [Theory]
    [InlineData("samples/AccountingApp/AccountingApp.Shared/AccountingApp.Shared.csproj")]
    [InlineData("samples/TodoApp/TodoApp.Shared/TodoApp.Shared.csproj")]
    [InlineData("samples/InventoryPricing/InventoryPricing.csproj")]
    public void SampleContracts_ExportAsFullTrees(string project)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln"))) dir = dir.Parent;
        var output = Path.Combine(Path.GetTempPath(), "vq-export-sample-" + Guid.NewGuid().ToString("N") + ".json");
        Run("export", "--project", Path.Combine(dir!.FullName, project), "--out", output);
        var doc = JsonDocument.Parse(File.ReadAllText(output)).RootElement;
        var contracts = doc.GetProperty("contracts").EnumerateArray().ToList();

        Assert.True(contracts.Count > 10);
        Assert.All(contracts, c => Assert.NotEqual(JsonValueKind.Null, c.GetProperty("expr").ValueKind));
        Assert.DoesNotContain("\"op\":\"csharp\"", doc.GetRawText().Replace(" ", string.Empty));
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

    [Fact]
    public void Export_ValidatesAgainstThePublishedSchema()
    {
        var schema = Json.Schema.JsonSchema.FromText(File.ReadAllText(FindFile("docs/schemas/export.v1.schema.json")));
        var json = Run("export", "--file", Write(), "--format", "json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(json);
        Assert.True(schema.Evaluate(node).IsValid);
        Assert.Equal("verifiable-query/export@1", node!["schema"]!.GetValue<string>());

        var broken = System.Text.Json.Nodes.JsonNode.Parse(json.Replace("\"kind\": \"requires\"", "\"kind\": \"nonsense\"", StringComparison.Ordinal));
        Assert.False(schema.Evaluate(broken).IsValid);
    }

    [Fact]
    public void Export_OfAProjectFolder_IsRelativeToTheFolder_AndSameAcrossRuns()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-export-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "sub", "Rates.cs"), Source);
            var first = Run("export", dir);
            Assert.Equal(first, Run("export", dir));
            Assert.DoesNotContain(dir, first, StringComparison.Ordinal);
            Assert.DoesNotContain("\r", first);
            using var doc = JsonDocument.Parse(first);
            Assert.All(doc.RootElement.GetProperty("contracts").EnumerateArray(), c => Assert.Equal("sub/Rates.cs", c.GetProperty("file").GetString()));

            var outFile = Path.Combine(dir, "contracts.json");
            Run("export", dir, "--out", outFile);
            var bytes = File.ReadAllBytes(outFile);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no BOM");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Export_PagesWithLimitAndCursor_AndSortsBySymbol()
    {
        var file = Write();
        using var p1 = JsonDocument.Parse(Run("export", "--file", file, "--limit", "2"));
        Assert.Equal(2, p1.RootElement.GetProperty("contracts").GetArrayLength());
        var cursor = p1.RootElement.GetProperty("page").GetProperty("nextCursor").GetString()!;
        using var p2 = JsonDocument.Parse(Run("export", "--file", file, "--limit", "2", "--cursor", cursor));
        Assert.Equal(2, p2.RootElement.GetProperty("page").GetProperty("offset").GetInt32());
        var symbols = Contracts(file).Select(c => c.GetProperty("symbol").GetString()!).ToList();
        Assert.Equal(symbols.OrderBy(x => x, StringComparer.Ordinal).ToList(), symbols);
    }

    [Fact]
    public void Export_UnknownFormsFallBackToCsharpText()
    {
        var path = Path.Combine(Path.GetTempPath(), "vq-export-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(path, """
            using Verifiable.Contracts;
            public static class U
            {
                public static int F(int x)
                {
                    Spec.Requires($"{x}" == "1", "Interpolated.");
                    return x;
                }
            }
            """);
        var c = Assert.Single(Contracts(path));
        Assert.Equal("csharp", c.GetProperty("expr").GetProperty("left").GetProperty("op").GetString());
        Assert.Equal("$\"{x}\"", c.GetProperty("expr").GetProperty("left").GetProperty("text").GetString());
    }

    [Fact]
    public void ContractMetadata_ExprTree_IsTheSameTreeTheExportWrites()
    {
        var path = Path.Combine(Path.GetTempPath(), "vq-export-" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(path, """
            using Verifiable.Contracts;
            namespace Demo;
            [Verifiable]
            public static class P
            {
                public static int Pos(int x)
                {
                    Spec.Requires(x > 0 && x < 100, "Small.");
                    Spec.RequiresWhen(x > 5, x != 7, "Not seven.");
                    Spec.Ensures<int>(r => r > x, "Grows.");
                    return x + 1;
                }
            }
            """);
        var load = WorkspaceLoader.Load(null, [path], null);
        Assert.NotNull(load.Compilation);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ContractMetadataGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)load.Compilation!.SyntaxTrees.First().Options);
        driver.RunGeneratorsAndUpdateCompilation(load.Compilation!, out var output, out var diags);
        Assert.Empty(diags);

        var trees = output.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "VerifiableContractMetadataAttribute" && (string)a.ConstructorArguments[1].Value! is "Requires" or "Ensures")
            .Select(a => (Kind: (string)a.ConstructorArguments[1].Value!, Tree: JsonDocument.Parse((string)a.NamedArguments.Single(n => n.Key == "ExprTree").Value.Value!).RootElement))
            .GroupBy(x => x.Tree.GetRawText()).Select(g => g.First()).ToList();

        var exported = Contracts(path);
        var requires = exported.Where(c => c.GetProperty("kind").GetString() == "requires").ToList();
        var ensures = exported.Single(c => c.GetProperty("kind").GetString() == "ensures");
        var raw = trees.Select(t => Compact(t.Tree)).ToList();
        Assert.Contains(Compact(requires[0].GetProperty("expr")), raw);
        Assert.Contains(Compact(ensures.GetProperty("expr")), raw);
        // RequiresWhen is one implies(guard, requirement) in the metadata.
        var when = requires.Single(c => c.GetProperty("guard").ValueKind == JsonValueKind.Object);
        var implies = trees.Select(t => t.Tree).Single(t => t.GetProperty("op").GetString() == "implies");
        Assert.Equal(Compact(when.GetProperty("guard")), Compact(implies.GetProperty("left")));
        Assert.Equal(Compact(when.GetProperty("expr")), Compact(implies.GetProperty("right")));
    }

    private static string Compact(JsonElement e) => JsonSerializer.Serialize(e);
}
