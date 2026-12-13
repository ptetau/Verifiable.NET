using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Requirement R6: a table of values with "from" dates generates a lookup function; gaps and overlaps
/// fail the build naming the dates; a rule declares the date it takes effect and each version is proved
/// on its own. Value tables are C# attributes: <c>[ValueTable("2026-01-01", 100)]</c>.
/// </summary>
[Collection("CurrentDirectory")]
public sealed class DatedRulesTests
{
    private const string Table = """
        [ValueTable<decimal>("2026-01-01", 100, To = "2026-06-30")]
        [ValueTable<decimal>("2026-07-01", 120)]
        public static partial class NightlyRate
        {
        }
        """;

    private const string Fees = """
        [Verifiable]
        public static partial class Fees
        {
            [EffectiveFrom("2026-01-01", Rule = "Cleaning", Clause = "C5")]
            public static int CleaningV1(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Stays are short.");
                Spec.Ensures<int>(r => r == 50, "A flat fee.");
                return 50;
            }

            [EffectiveFrom("2026-07-01", Rule = "Cleaning", Clause = "C5")]
            public static int CleaningV2(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Stays are short.");
                Spec.Ensures<int>(r => r == 10 * nights, "Ten a night.");
                return 10 * nights;
            }

            public static decimal Rate(DateOnly day)
            {
                Spec.Requires(day.DayNumber >= NightlyRate.FirstDayNumber, "Dates the table covers.");
                Spec.Ensures<decimal>(r => r >= 100m, "Rates are at least 100.");
                return NightlyRate.For(day);
            }
        }
        """;

    private static string Setup(string fees = Fees, string table = Table)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-dated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Fees.cs"), "using System;\nusing Verifiable.Contracts;\n\n" + fees.Replace("\r\n", "\n") + "\n\n" + table.Replace("\r\n", "\n") + "\n");
        return dir;
    }

    private static (int Code, JsonElement Root) Check(string dir)
    {
        using var o = new StringWriter();
        var code = Program.Run(["check", "--project", dir, "--format", "json"], null, o, new StringWriter());
        return (code, JsonDocument.Parse(o.ToString()).RootElement.Clone());
    }

    [Fact]
    public void TableAndVersions_AreGeneratedAndProved()
    {
        var (code, root) = Check(Setup());
        Assert.True(code == 0, root.GetRawText());
    }

    [Fact]
    public void GeneratedCode_ReturnsTheValueAndVersionInForceOnEachDate()
    {
        var loaded = WorkspaceLoader.Load(Setup(), Array.Empty<string>(), null);
        var (assembly, error) = DataCheck.Load(loaded.Compilation!);
        Assert.Null(error);

        var rate = assembly!.GetType("NightlyRate")!.GetMethod("For")!;
        Assert.Equal(100m, rate.Invoke(null, [new DateOnly(2026, 6, 30)]));
        Assert.Equal(120m, rate.Invoke(null, [new DateOnly(2026, 7, 1)]));
        Assert.Equal(120m, rate.Invoke(null, [new DateOnly(2030, 1, 1)]));

        var cleaning = assembly.GetType("Fees")!.GetMethod("Cleaning")!;
        Assert.Equal(50, cleaning.Invoke(null, [new DateOnly(2026, 3, 1), 3]));
        Assert.Equal(30, cleaning.Invoke(null, [new DateOnly(2026, 7, 1), 3]));
    }

    [Fact]
    public void ValueTypesComeFromTheLiteralOrTheTypeArgument()
    {
        var table = """
            [ValueTable("2026-01-01", 3)]
            [ValueTable("2026-03-01", 5)]
            public static partial class MaxGuests { }

            [ValueTable("2026-01-01", "Standard")]
            [ValueTable("2026-06-01", "Summer")]
            public static partial class Season { }

            [ValueTable<decimal>("2026-01-01", 99.5)]
            public static partial class Deposit { }
            """;
        var loaded = WorkspaceLoader.Load(Setup(fees: string.Empty, table: table), Array.Empty<string>(), null);
        var (assembly, error) = DataCheck.Load(loaded.Compilation!);
        Assert.Null(error);
        Assert.Equal(5, assembly!.GetType("MaxGuests")!.GetMethod("For")!.Invoke(null, [new DateOnly(2026, 3, 1)]));
        Assert.Equal("Standard", assembly.GetType("Season")!.GetMethod("For")!.Invoke(null, [new DateOnly(2026, 5, 31)]));
        Assert.Equal(99.5m, assembly.GetType("Deposit")!.GetMethod("For")!.Invoke(null, [new DateOnly(2027, 1, 1)]));
    }

    [Fact]
    public void EachVersion_IsProvedOnItsOwn()
    {
        var (code, root) = Check(Setup(Fees.Replace("return 10 * nights;", "return 11 * nights;")));
        Assert.Equal(1, code);
        var diagnostics = root.GetProperty("diagnostics").EnumerateArray().ToList();
        var failure = Assert.Single(diagnostics, d => d.GetProperty("rule").GetString() == "VER102");
        Assert.Equal("Fees.CleaningV2", failure.GetProperty("symbol").GetString());
        // The dispatcher is proved too (#332), and the broken version's guarantee cannot hold where it calls it: that is
        // the same fault, reported where it is relied on.
        Assert.All(diagnostics.Where(d => d.GetProperty("rule").GetString() != "VER102"), d =>
        {
            Assert.Equal("VER105", d.GetProperty("rule").GetString());
            Assert.Equal("Fees.Cleaning", d.GetProperty("symbol").GetString());
            Assert.Contains("Guarantee Fees.CleaningV2", d.GetProperty("summary").GetString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Callers_ProveAgainstTheTableValues()
    {
        var (code, root) = Check(Setup(Fees.Replace("r >= 100m", "r >= 110m")));
        Assert.Equal(1, code);
        var failure = root.GetProperty("diagnostics").EnumerateArray().Single(d => d.GetProperty("rule").GetString() == "VER102");
        Assert.Equal("Fees.Rate", failure.GetProperty("symbol").GetString());
    }

    private const string Caller = """

            public static int Summer(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Short stays.");
                Spec.Ensures<int>(r => r == 10 * nights, "The summer fee.");
                return Cleaning(new DateOnly(2026, 7, 1), nights);
            }
        }
        """;

    private static string WithCaller(string caller, string fees = Fees) =>
        fees.Substring(0, fees.LastIndexOf('}')).TrimEnd() + "\n" + caller.Replace("\r\n", "\n");

    [Fact]
    public void Callers_ProveAgainstTheVersionInForce()
    {
        var (code, root) = Check(Setup(WithCaller(Caller)));
        Assert.True(code == 0, root.GetRawText());
    }

    [Theory]
    [InlineData("r == 10 * nights", "r == 50", "The summer fee")] // on 2026-07-01 the second version applies
    [InlineData("new DateOnly(2026, 7, 1)", "new DateOnly(2025, 12, 31)", "Rule Cleaning applies from 2026-01-01")] // no version applies yet
    [InlineData("nights >= 1 && nights <= 30, \"Short", "nights >= 0 && nights <= 30, \"Short", "CleaningV2 (from 2026-07-01): Stays are short")] // misses the version's precondition
    public void Callers_ThatBreakTheVersionInForce_AreRejected(string from, string to, string message)
    {
        Assert.Contains(from, Caller);
        var (code, root) = Check(Setup(WithCaller(Caller.Replace(from, to))));
        Assert.Equal(1, code);
        var failures = root.GetProperty("diagnostics").EnumerateArray().Where(d => d.GetProperty("rule").GetString() == "VER102").ToList();
        Assert.NotEmpty(failures);
        Assert.All(failures, f => Assert.Equal("Fees.Summer", f.GetProperty("symbol").GetString()));
        Assert.Contains(failures, f => f.GetRawText().Contains(message));
    }

    [Theory]
    [InlineData("[ValueTable<decimal>(\"2026-07-01\", 120)]", "[ValueTable<decimal>(\"2026-07-05\", 120)]", "VER204", "No value applies from 2026-07-01 to 2026-07-04")]
    [InlineData("To = \"2026-06-30\"", "To = \"2026-07-03\"", "VER205", "2026-01-01..2026-07-03 overlaps the range starting 2026-07-01")]
    [InlineData("[ValueTable<decimal>(\"2026-07-01\", 120)]", "[ValueTable<decimal>(\"2026-01-01\", 120)]", "VER205", "Two rows start on 2026-01-01")]
    [InlineData("[ValueTable<decimal>(\"2026-07-01\", 120)]", "[ValueTable<decimal>(\"2026-13-01\", 120)]", "VER206", "not a yyyy-MM-dd date")]
    [InlineData("[ValueTable<decimal>(\"2026-07-01\", 120)]", "[ValueTable<decimal>(\"2026-07-01\", true)]", "VER206", "is not a decimal")]
    [InlineData("public static partial class NightlyRate", "public static class NightlyRate", "VER206", "static partial class")]
    public void BadTables_FailNamingTheDates(string from, string to, string rule, string message)
    {
        Assert.Contains(from, Table);
        var (code, root) = Check(Setup(table: Table.Replace(from, to)));
        Assert.NotEqual(0, code);
        var hit = root.GetProperty("diagnostics").EnumerateArray().First(d => d.GetProperty("rule").GetString() == rule);
        Assert.Contains(message, hit.GetProperty("summary").GetString());
    }

    [Theory]
    [InlineData("[EffectiveFrom(\"2026-07-01\", Rule = \"Cleaning\", Clause = \"C5\")]", "[EffectiveFrom(\"2026-01-01\", Rule = \"Cleaning\", Clause = \"C5\")]", "take effect on 2026-01-01")]
    [InlineData("public static int CleaningV2(int nights)", "public static int CleaningV2(long nights)", "must share one signature")]
    [InlineData("public static partial class Fees", "public static class Fees", "static partial class")]
    public void BadVersions_AreReported(string from, string to, string message)
    {
        var (_, root) = Check(Setup(Fees.Replace(from, to)));
        var hit = root.GetProperty("diagnostics").EnumerateArray().FirstOrDefault(d => d.GetProperty("rule").GetString() == "VER207");
        Assert.True(hit.ValueKind == JsonValueKind.Object, root.GetRawText());
        Assert.Contains(message, hit.GetProperty("summary").GetString());
    }
}
