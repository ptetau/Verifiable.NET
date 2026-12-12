using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Pins the lowering of the expression forms that <c>CfgSsaLowerer.LowerExpressionCore</c> hands to named methods (#299):
/// a user-defined operator in a compound assignment and in ++/--, and the conversions that are refused. Each has a program
/// that must be accepted or refuted, so the refactor cannot change a verdict unnoticed.
/// </summary>
public class ExpressionLoweringCharacterisationTests
{
    private const string Money = """
        [Verifiable]
        public readonly struct Money
        {
            public readonly int V;
            public Money(int v) { V = v; }
            public static Money operator +(Money a, Money b)
            {
                Spec.Requires(a.V >= 0 && a.V <= 1000 && b.V >= 0 && b.V <= 1000, "Small amounts.");
                Spec.Ensures<Money>(r => r.V == a.V + b.V, "The amounts add.");
                return new Money(a.V + b.V);
            }

            public static Money operator ++(Money a)
            {
                Spec.Requires(a.V >= 0 && a.V <= 1000, "A small amount.");
                Spec.Ensures<Money>(r => r.V == a.V + 1, "One more.");
                return new Money(a.V + 1);
            }

            public static implicit operator Money(int v) => new Money(v);
        }
        """;

    private static async Task<Diagnostic[]> AnalyzeAsync(string methods)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;

            {{Money}}

            [Verifiable]
            public static class Subject
            {
                {{methods}}
            }
            """;
        return (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer()).ConfigureAwait(false))
            .Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error)
            .ToArray();
    }

    private static string Msg(Diagnostic d) => string.Join(' ', d.GetMessage().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void AssertAccepted(Diagnostic[] diags) =>
        Assert.True(diags.Length == 0, "Expected no errors, got:\n" + string.Join('\n', diags.Select(d => $"{d.Id}: {Msg(d)}")));

    private static void AssertReported(Diagnostic[] diags, string expectedId) =>
        Assert.True(diags.Any(d => d.Id == expectedId), $"Expected {expectedId}, got:\n" + string.Join('\n', diags.Select(d => $"{d.Id}: {Msg(d)}")));

    [Fact]
    public async Task UserOperator_InACompoundAssignment_IsFollowed()
    {
        AssertAccepted(await AnalyzeAsync("""
            public static int Add(int x, int y)
            {
                Spec.Requires(x >= 0 && x <= 100 && y >= 0 && y <= 100, "Small inputs.");
                Spec.Ensures<int>(r => r == x + y, "The sum.");
                var m = new Money(x);
                m += new Money(y);
                return m.V;
            }
            """));
    }

    [Fact]
    public async Task UserOperator_InACompoundAssignment_WrongClaimIsRefuted()
    {
        AssertReported(await AnalyzeAsync("""
            public static int Add(int x, int y)
            {
                Spec.Requires(x >= 0 && x <= 100 && y >= 0 && y <= 100, "Small inputs.");
                Spec.Ensures<int>(r => r == x, "Wrong: y is added too.");
                var m = new Money(x);
                m += new Money(y);
                return m.V;
            }
            """), "VER102");
    }

    [Fact]
    public async Task UserOperator_InAnIncrement_IsFollowed()
    {
        AssertAccepted(await AnalyzeAsync("""
            public static int Next(int x)
            {
                Spec.Requires(x >= 0 && x <= 100, "Small input.");
                Spec.Ensures<int>(r => r == x + 1, "One more.");
                var m = new Money(x);
                m++;
                return m.V;
            }
            """));
    }

    [Fact]
    public async Task UserOperator_InAnIncrement_WrongClaimIsRefuted()
    {
        AssertReported(await AnalyzeAsync("""
            public static int Next(int x)
            {
                Spec.Requires(x >= 0 && x <= 100, "Small input.");
                Spec.Ensures<int>(r => r == x + 2, "Wrong: one more, not two.");
                var m = new Money(x);
                m++;
                return m.V;
            }
            """), "VER102");
    }

    [Theory]
    [InlineData("object")]
    [InlineData("IEnumerable<int>")]
    [InlineData("IList<int>")]
    [InlineData("IReadOnlyCollection<int>")]
    [InlineData("ICollection<int>")]
    [InlineData("int[]")]
    [InlineData("List<int>")]
    public async Task Cast_OfAnIReadOnlyList_IsRefused(string target)
    {
        var diags = await AnalyzeAsync($$"""
            public static int Count(IReadOnlyList<int> xs)
            {
                Spec.Ensures<int>(r => r >= 0, "A count.");
                var copy = ({{target}})xs;
                return copy.GetHashCode();
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && Msg(d).Contains("The cast '(" + target + ")xs'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UserConversion_UnderCoalesce_IsRefused()
    {
        var diags = await AnalyzeAsync("""
            public static int Pick(Money? a, int b)
            {
                Spec.Ensures<int>(r => r >= 0, "A count.");
                var m = a ?? b;
                return m.V;
            }
            """);
        Assert.Contains(diags, d => Msg(d).Contains("under ??", StringComparison.Ordinal));
    }
}
