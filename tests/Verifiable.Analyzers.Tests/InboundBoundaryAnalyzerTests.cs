using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

public class InboundBoundaryAnalyzerTests
{
    private static readonly IReadOnlyDictionary<string, string> EnforceOpts = new Dictionary<string, string>
    {
        ["build_property.VerifiableEnforceInboundBoundary"] = "true"
    };

    private const string DomainAndShell = """
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace App;

        [TypeAlias<decimal>("Amount must be positive.")]
        public readonly partial record struct PositiveAmount
        {
            public static bool IsValid(decimal value) => value > 0m;
        }

        [Verifiable]
        public sealed record Account(decimal Balance)
        {
            [Invariant("Balance cannot be negative.")]
            public bool NonNegative => Balance >= 0m;

            public static Account CreateZero() => new(0m);
        }

        [Verifiable]
        public static class Ledger
        {
            [InboundPort]
            public static Account Deposit(Account acc, PositiveAmount amount)
            {
                Spec.Requires(acc != null && acc.Balance <= 1_000_000m);
                return acc with { Balance = acc.Balance + amount };
            }

            public static decimal Half(decimal value)
            {
                Spec.Requires(value >= 0m);
                return value / 2m;
            }
        }

        public static class UnsafeShell
        {
            public static Account BypassPort(Account acc, PositiveAmount amt) => Ledger.Deposit(acc, amt);
            public static decimal BypassRequires(decimal x) => Ledger.Half(x);
            public static Account BypassCtor() => new Account(-10m);
            public static Account BypassWith(Account acc) => acc with { Balance = -5m };
        }
        """;

    [Fact]
    public async Task WhenOptInPropertyIsNotSet_NoVer008IsReported()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            DomainAndShell,
            new InboundBoundaryAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id == "VER008");
    }

    [Fact]
    public async Task WhenEnforced_UnverifiedBypassCallsAndInvariantConstructionsReportVer008()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            DomainAndShell,
            EnforceOpts,
            new InboundBoundaryAnalyzer());

        var ver008 = diags.Where(d => d.Id == "VER008").ToList();
        Assert.Equal(4, ver008.Count);
        Assert.Contains(ver008, d => d.GetMessage().Contains("Ledger.Deposit") && d.GetMessage().Contains("LedgerPort.Deposit"));
        Assert.Contains(ver008, d => d.GetMessage().Contains("Ledger.Half"));
        Assert.Contains(ver008, d => d.GetMessage().Contains("AccountGate.TryMarshal"));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("[VerifiableCandidate]", true)]
    [InlineData("[Verifiable]", false)]
    public async Task WhenEnforced_OnlyProvedCallersAreExemptFromVer008(string callerAttribute, bool reported)
    {
        // #334: [VerifiableCandidate] code is not proved, so it is held to the boundary like unannotated code.
        var source = $$"""
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Ledger
            {
                public static decimal Half(decimal value)
                {
                    Spec.Requires(value >= 0m);
                    return value / 2m;
                }
            }

            {{callerAttribute}}
            public static class Caller
            {
                public static decimal Go(decimal x) => Ledger.Half(x);
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, EnforceOpts, new InboundBoundaryAnalyzer());
        Assert.Equal(reported, diags.Any(d => d.Id == "VER008" && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Ledger.Half", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WhenEnforced_AVerifiableCandidateMethodInAVerifiableClassReportsVer008()
    {
        const string source = """
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Ledger
            {
                public static decimal Half(decimal value)
                {
                    Spec.Requires(value >= 0m);
                    return value / 2m;
                }

                [VerifiableCandidate]
                public static decimal Migrating(decimal x) => Half(x);

                public static decimal Proved(decimal x)
                {
                    Spec.Requires(x >= 0m);
                    return Half(x);
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, EnforceOpts, new InboundBoundaryAnalyzer());
        var ver008 = diags.Where(d => d.Id == "VER008").ToList();
        Assert.Single(ver008);
        Assert.Contains("Half", ver008[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenEnforced_CallingPortGateOrRequiresFreeFactoryIsClean()
    {
        const string safeShell = """
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public sealed record Account(decimal Balance)
            {
                [Invariant("Balance cannot be negative.")]
                public bool NonNegative => Balance >= 0m;

                public static Account CreateZero() => new(0m);
            }

            [Verifiable]
            public static class Ledger
            {
                [InboundPort]
                public static Account Open(decimal initial)
                {
                    Spec.Requires(initial >= 0m);
                    return new Account(initial);
                }

                [InboundPort]
                public static Account Inspect(Account acc) => acc;
            }

            public static class SafeShell
            {
                public static MarshalResult<Account> OpenEndpoint(decimal initial) => LedgerPort.Open(initial);
                public static MarshalResult<Account> LoadEndpoint(RawAccount raw) => AccountGate.TryMarshal(raw);
                public static Account DefaultAccount() => Account.CreateZero();
            }
            """;

        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            safeShell,
            EnforceOpts,
            new InboundBoundaryAnalyzer(),
            new VerifiableGatekeeperAnalyzer());

        Assert.DoesNotContain(diags, d => d.Id == "VER008");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task WhenEnforced_APortWithAResultParameter_IsTheWayIn()
    {
        const string source = """
            using Verifiable.Contracts;

            [TypeAlias<int>("Positive.")]
            public readonly partial record struct Id { public static bool IsValid(int v) => v > 0; }

            [Verifiable]
            public static class Ledger
            {
                [InboundPort]
                public static int Read(Result<Id, string> r) => r.IsSuccess ? r.Value.Value : 1;
            }

            public static class SafeShell
            {
                public static MarshalResult<int> Endpoint(RawResult<int?, string> raw) => LedgerPort.Read(raw);
            }
            """;

        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            source,
            EnforceOpts,
            new InboundBoundaryAnalyzer(),
            new VerifiableGatekeeperAnalyzer(),
            new ContractMetadataAuthorAnalyzer());

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task WhenEnforced_CrossAssemblyRequiresBypassReportsVer008()
    {
        const string lib = """
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable]
            public static class MathApi
            {
                public static int Halve(int x)
                {
                    Spec.Requires(x >= 0);
                    return x / 2;
                }
            }
            """;

        const string caller = """
            using Lib;
            namespace Shell;
            public static class Controller
            {
                public static int CallDirect(int x) => MathApi.Halve(x);
            }
            """;

        var libRef = AnalyzerTestHarness.CompileLibraryReference(lib, "LibMath");
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            caller,
            [libRef],
            EnforceOpts,
            null,
            new InboundBoundaryAnalyzer());

        Assert.Contains(diags, d => d.Id == "VER008" && d.GetMessage().Contains("MathApi.Halve"));
    }
}
