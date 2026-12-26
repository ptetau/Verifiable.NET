using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

/// <summary>
/// The dispatcher generated for <c>[EffectiveFrom]</c> versions (R6) carries their contracts: a precondition that a
/// version applies on the date, and each version's Requires and Ensures guarded by the dates it is in force, written
/// over the dispatcher's parameters. Generated code is not analysed, so callers are proved against this contract.
/// </summary>
public class DatedRulesGeneratorTests
{
    private static (string Source, ImmutableArray<Diagnostic> Diagnostics) Run(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "DatedRulesGeneratorTest",
            [tree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new DatedRulesGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var generated = string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));
        return (generated, diagnostics.AddRange(output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning)));
    }

    private static string Compiles(string source)
    {
        var (generated, diagnostics) = Run(source);
        Assert.True(diagnostics.IsEmpty, string.Join("\n", diagnostics) + "\n" + generated);
        return generated;
    }

    private const string Header = """
        using System;
        using Verifiable.Contracts;

        namespace Shop;

        """;

    /// <summary>
    /// #366: dated versions return a type in the explicit constructor form, beside a value table, which holds constants
    /// only and so builds no such type.
    /// </summary>
    [Fact]
    public void DatedRules_BuildATypeInTheExplicitConstructorForm()
    {
        var generated = Compiles(Header + """
            public sealed record Quote
            {
                public Quote(int amount) => Amount = amount;
                public int Amount { get; }
            }

            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-07-01", Rule = "Cleaning")]
                public static Quote CleaningV2(int stay) => new Quote(200);

                [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
                public static Quote CleaningV1(int stay) => new Quote(100);
            }

            [ValueTable("2026-01-01", 100)]
            public static partial class BaseFee
            {
            }
            """);

        Assert.Contains("Cleaning(", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatcher_RequiresACoveredDate_AndEachVersionsContractInItsRange()
    {
        var generated = Compiles(Header + """
            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-07-01", Rule = "Cleaning")]
                public static int CleaningV2(int stay)
                {
                    Spec.Requires(stay >= 2, "At least two nights.");
                    Spec.Ensures<int>(r => r == 200 / stay, "Shared over the nights.");
                    return 200 / stay;
                }

                [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
                public static int CleaningV1(int nights)
                {
                    Spec.Requires(nights >= 1, "At least one night.");
                    return 100 / nights;
                }
            }
            """);

        Assert.Contains("Spec.Requires(asOf.DayNumber >= 739616, \"Rule Cleaning applies from 2026-01-01.\");", generated);
        Assert.Contains("Spec.RequiresWhen(asOf.DayNumber >= 739616 && asOf.DayNumber < 739797, nights >= 1, \"CleaningV1 (2026-01-01 to 2026-06-30): At least one night.\");", generated);
        // The second version's parameter `stay` is the dispatcher's `nights`.
        Assert.Contains("Spec.RequiresWhen(asOf.DayNumber >= 739797, nights >= 2, \"CleaningV2 (from 2026-07-01): At least two nights.\");", generated);
        Assert.Contains("Spec.EnsuresWhen<int>(asOf.DayNumber >= 739797, r => r == 200 / nights, \"CleaningV2 (from 2026-07-01): Shared over the nights.\");", generated);
        Assert.DoesNotContain("stay", generated);
        Assert.Contains("if (asOf.DayNumber >= 739797) return CleaningV2(nights);", generated);
    }

    [Fact]
    public void ConditionalContracts_KeepTheirGuard_AndOnlyLeadingRequiresCount()
    {
        var generated = Compiles(Header + """
            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-01-01", Rule = "Fee", Clause = "C5")]
                public static int FeeV1(DateOnly stay, int nights)
                {
                    Spec.RequiresWhen(stay.Month == 8, nights >= 3, because: "August stays are three nights.", clause: "C5");
                    Spec.Requires(stay.Year >= 2026);
                    Spec.EnsuresWhen<int>(nights > 10, r => r == 0, "Long stays are free.");
                    var fee = nights > 10 ? 0 : 5;
                    Spec.Requires(nights < 500, "AFTER_STATEMENT");
                    return fee;
                }
            }
            """);

        Assert.Contains("Spec.RequiresWhen(asOf.DayNumber >= 739616 && (stay.Month == 8), nights >= 3, \"FeeV1 (from 2026-01-01): August stays are three nights.\");", generated);
        Assert.Contains("Spec.RequiresWhen(asOf.DayNumber >= 739616, stay.Year >= 2026, \"FeeV1 (from 2026-01-01): precondition `stay.Year >= 2026`.\");", generated);
        Assert.Contains("Spec.EnsuresWhen<int>(asOf.DayNumber >= 739616 && (nights > 10), r => r == 0, \"FeeV1 (from 2026-01-01): Long stays are free.\");", generated);
        Assert.DoesNotContain("AFTER_STATEMENT", generated);
        Assert.DoesNotContain("C5", generated.Replace("Rule Fee", string.Empty));
        Assert.Contains("public static int Fee(global::System.DateOnly asOf, global::System.DateOnly stay, int nights)", generated);
    }

    [Fact]
    public void NamesThatWouldClash_AreRenamedOrQualified()
    {
        var generated = Compiles(Header + """
            [Verifiable]
            public static partial class Fees
            {
                public const int Limit = 30;

                [EffectiveFrom("2026-01-01", Rule = "Fee")]
                public static int FeeV1(int asOf, int nights)
                {
                    Spec.Requires(asOf >= 0 && nights >= 0, "Counts.");
                    return 0;
                }

                // `asOf` and `nights` are taken by the dispatcher; `Limit` is the first version's parameter name.
                [EffectiveFrom("2026-07-01", Rule = "Fee")]
                public static int FeeV2(int Limit, int b)
                {
                    Spec.Requires(Limit <= Fees.Limit && b <= global::Shop.Fees.Limit, "Short.");
                    Spec.Ensures<int>(nights => nights == Limit + b, "The sum.");
                    return Limit + b;
                }
            }
            """);

        Assert.Contains("public static int Fee(global::System.DateOnly asOf1, int asOf, int nights)", generated);
        Assert.Contains("Spec.RequiresWhen(asOf1.DayNumber >= 739797, asOf <= Fees.Limit && nights <= global::Shop.Fees.Limit, \"FeeV2 (from 2026-07-01): Short.\");", generated);
        Assert.Contains("Spec.EnsuresWhen<int>(asOf1.DayNumber >= 739797, nights_ => nights_ == asOf + nights, \"FeeV2 (from 2026-07-01): The sum.\");", generated);
    }

    [Fact]
    public void AMemberADispatcherParameterWouldHide_IsQualified()
    {
        var hidden = Compiles(Header + """
            [Verifiable]
            public static partial class Fees
            {
                public const int Max = 30;

                [EffectiveFrom("2026-01-01", Rule = "Fee")]
                public static int FeeV1(int Max)
                {
                    Spec.Requires(Max >= 1, "Some nights.");
                    return Max;
                }

                [EffectiveFrom("2026-07-01", Rule = "Fee")]
                public static int FeeV2(int count)
                {
                    Spec.Requires(count <= Max, "At most the constant.");
                    return count;
                }
            }
            """);
        Assert.Contains("Spec.RequiresWhen(asOf.DayNumber >= 739797, Max <= global::Shop.Fees.Max, \"FeeV2 (from 2026-07-01): At most the constant.\");", hidden);
    }

    [Fact]
    public void OneVersion_StillRequiresACoveredDate()
    {
        var generated = Compiles(Header + """
            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-07-01", Rule = "Flat")]
                public static int FlatV1() => 5;
            }
            """);

        Assert.Contains("Spec.Requires(asOf.DayNumber >= 739797, \"Rule Flat applies from 2026-07-01.\");", generated);
        Assert.Contains("return FlatV1(); // from 2026-07-01", generated);
    }

    [Fact]
    public void UsingsTheContractsNeed_AreCopied()
    {
        var generated = Compiles("""
            using System;
            using System.Linq;
            using Verifiable.Contracts;
            using Ints = System.Collections.Immutable.ImmutableArray<int>;

            namespace Shop
            {
                using static System.Math;

                [Verifiable]
                public static partial class Fees
                {
                    [EffectiveFrom("2026-01-01", Rule = "Fee")]
                    public static int FeeV1(Ints xs)
                    {
                        Spec.Requires(!xs.IsDefault && xs.Count() > 0 && Abs(xs[0]) < 10, "A first item.");
                        return xs[0];
                    }
                }
            }
            """);

        Assert.Contains("using Ints = System.Collections.Immutable.ImmutableArray<int>;", generated);
        Assert.Contains("using static System.Math;", generated);
    }

    [Fact]
    public void AContractThatCannotBeRepeated_IsVer207()
    {
        var (_, diagnostics) = Run(Header + """
            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-01-01", Rule = "Fee")]
                public static int FeeV1(int n)
                {
                    Spec.Requires(n >= 0, "Counts.");
                    return n;
                }

                [EffectiveFrom("2026-07-01", Rule = "Fee")]
                public static int FeeV2(int m)
                {
                    Spec.Requires(m is int k, "Declares a variable.");
                    Spec.Requires(k >= 1, "Reads it in a later contract.");
                    return m;
                }
            }
            """);

        var hit = Assert.Single(diagnostics, d => d.Id == "VER207");
        Assert.Contains("must repeat the contracts of `FeeV2`", hit.GetMessage());
        Assert.Contains("reads `k`", hit.GetMessage());
    }

    [Fact]
    public void RefParameters_AreVer207()
    {
        var (_, diagnostics) = Run(Header + """
            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-01-01", Rule = "Fee")]
                public static int FeeV1(ref int n) => n;
            }
            """);

        Assert.Contains(diagnostics, d => d.Id == "VER207" && d.GetMessage().Contains("`ref`"));
    }

    [Fact]
    public void GeneratedMembers_ExportTheirContracts_ForOtherAssemblies()
    {
        // #99: the contract-metadata generator does not see this generator's output, so the lookup and the
        // dispatcher export their own contracts, in the same format.
        var generated = Compiles(Header + """
            [ValueTable("2026-01-01", 100)]
            [ValueTable("2026-07-01", 120)]
            public static partial class BaseFee
            {
            }

            [Verifiable]
            public static partial class Fees
            {
                [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
                public static int CleaningV1(int nights)
                {
                    Spec.Requires(nights >= 1, "At least one night.");
                    return 100 / nights;
                }
            }

            [Verifiable]
            internal static partial class Hidden
            {
                [EffectiveFrom("2026-01-01", Rule = "Secret")]
                public static int SecretV1(int n)
                {
                    Spec.Requires(n >= 1);
                    return n;
                }
            }
            """);

        Assert.Contains("[assembly: global::Verifiable.Contracts.VerifiableContractMetadata(\"M:Shop.BaseFee.For(System.DateOnly)\", \"Requires\", \"date.DayNumber >= global::Shop.BaseFee.FirstDayNumber\", \"The table covers dates on or after 2026-01-01.\"", generated);
        Assert.Contains("VerifiableContractMetadata(\"M:Shop.BaseFee.For(System.DateOnly)\", \"Ensures\"", generated);
        Assert.Contains("VerifiableContractMetadata(\"M:Shop.Fees.Cleaning(System.DateOnly,System.Int32)\", \"Requires\", \"asOf.DayNumber >= 739616\", \"Rule Cleaning applies from 2026-01-01.\"", generated);
        Assert.Contains("VerifiableContractMetadata(\"M:Shop.Fees.Cleaning(System.DateOnly,System.Int32)\", \"Requires\", \"global::Verifiable.Contracts.Spec.Implies(asOf.DayNumber >= 739616, nights >= 1)\"", generated);
        // Not visible outside the assembly (no InternalsVisibleTo): nothing to export.
        Assert.DoesNotContain("M:Shop.Hidden.Secret", generated);
    }
}
