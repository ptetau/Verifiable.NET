using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #99: members other generators write (a value table's <c>For(DateOnly)</c>, an <c>[EffectiveFrom]</c>
/// dispatcher) are called from other assemblies too, so their contracts must be exported with the library's.
/// </summary>
public class CrossAssemblyGeneratedContractTests
{
    private const string Library = """
        using System;
        using Verifiable.Contracts;

        namespace FeesLib;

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
                Spec.Requires(nights >= 1 && nights <= 1000, "At least one night.");
                Spec.Ensures<int>(r => r == 100 / nights, "The fee is shared over the nights.");
                return 100 / nights;
            }

            [EffectiveFrom("2026-07-01", Rule = "Cleaning")]
            public static int CleaningV2(int nights)
            {
                Spec.Requires(nights >= 2 && nights <= 1000, "At least two nights.");
                Spec.Ensures<int>(r => r == 200 / nights, "The fee is shared over the nights.");
                return 200 / nights;
            }
        }
        """;

    private static Task<System.Collections.Immutable.ImmutableArray<Diagnostic>> AnalyzeAsync(string caller) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            caller,
            [AnalyzerTestHarness.CompileLibraryReference(Library, "FeesLib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    [Fact]
    public async Task Dispatcher_VersionPrecondition_IsRequiredOfCallersInAnotherAssembly()
    {
        var diags = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Use(int nights)
                {
                    Spec.Requires(nights >= 0 && nights <= 1000);
                    Spec.Ensures<int>(r => r >= 0);
                    var fee = FeesLib.Fees.Cleaning(new DateOnly(2026, 8, 1), nights);
                    return fee >= 0 ? fee : 0;
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("At least two nights."));
    }

    [Fact]
    public async Task Dispatcher_VersionPostcondition_IsAssumedByCallersInAnotherAssembly()
    {
        var diags = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Summer(int nights)
                {
                    Spec.Requires(nights >= 2 && nights <= 1000);
                    Spec.Ensures<int>(r => r == 200 / nights);
                    return FeesLib.Fees.Cleaning(new DateOnly(2026, 7, 1), nights);
                }

                public static int Winter(int nights)
                {
                    Spec.Requires(nights >= 1 && nights <= 1000);
                    Spec.Ensures<int>(r => r == 100 / nights);
                    return FeesLib.Fees.Cleaning(new DateOnly(2026, 6, 30), nights);
                }
            }
            """);

        Assert.Empty(diags.Where(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public async Task Dispatcher_WrongVersionPostcondition_IsRefutedInAnotherAssembly()
    {
        var diags = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Summer(int nights)
                {
                    Spec.Requires(nights >= 2 && nights <= 1000);
                    Spec.Ensures<int>(r => r == 100 / nights);
                    return FeesLib.Fees.Cleaning(new DateOnly(2026, 7, 1), nights);
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task Dispatcher_DateBeforeFirstVersion_IsRejectedInAnotherAssembly()
    {
        var diags = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Early()
                {
                    return FeesLib.Fees.Cleaning(new DateOnly(2025, 12, 31), 5);
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Rule Cleaning applies from 2026-01-01."));
    }

    [Fact]
    public async Task ValueTable_RowPostconditions_AreAssumedByCallersInAnotherAssembly()
    {
        var diags = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Summer()
                {
                    Spec.Ensures<int>(r => r == 120);
                    return FeesLib.BaseFee.For(new DateOnly(2026, 7, 1));
                }

                public static int Spring()
                {
                    Spec.Ensures<int>(r => r == 100);
                    return FeesLib.BaseFee.For(new DateOnly(2026, 6, 30));
                }
            }
            """);

        Assert.Empty(diags.Where(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public async Task ValueTable_WrongRowAndUncoveredDate_AreRejectedInAnotherAssembly()
    {
        var wrongRow = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Summer()
                {
                    Spec.Ensures<int>(r => r == 100);
                    return FeesLib.BaseFee.For(new DateOnly(2026, 7, 1));
                }
            }
            """);
        Assert.DoesNotContain(wrongRow, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(wrongRow, d => d.Id == "VER102");

        var uncovered = await AnalyzeAsync("""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
                public static int Early() => FeesLib.BaseFee.For(new DateOnly(2025, 12, 31));
            }
            """);
        Assert.DoesNotContain(uncovered, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(uncovered, d => d.Id == "VER102" && d.GetMessage().Contains("The table covers dates on or after 2026-01-01."));
    }
}
