using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Regression tests for issue #33: local functions, overrides, <c>Spec.Implies</c> in code, static readonly fields.</summary>
public class CallSoundnessTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Msg(Diagnostic d) => d.GetMessage();

    private static void AssertNoErrors(Diagnostic[] diags) =>
        Assert.DoesNotContain(diags, d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public async Task ImpliesInCodeChecksTheConsequentEvenWhenTheAntecedentIsFalse()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static bool Check(int x)
                {
                    Spec.Requires(x >= 0 && x <= 100, "Small.");
                    return Spec.Implies(x != 0, 10 / x >= 0);
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER102" && Msg(d).Contains("ivision", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ImpliesInCodeWithASafeConsequentIsStillProved()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static bool Check(int x)
                {
                    Spec.Requires(x >= 1 && x <= 100, "Positive.");
                    Spec.Ensures<bool>(r => r, "Always true.");
                    return Spec.Implies(x != 0, 10 / x >= 0);
                }
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task ImpliesInASpecificationStillGuardsTheConsequent()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static int Id(int x)
                {
                    Spec.Requires(x >= 0 && x <= 100, "Small.");
                    Spec.Ensures<int>(r => Spec.Implies(x != 0, 10 / x >= 0), "Guarded in the spec.");
                    return x;
                }
            }
            """);
        AssertNoErrors(diags);
    }

    [Theory]
    [InlineData("static int Tenth(int y) => 10 / y;", "var t = Tenth(x);")]
    [InlineData("int Bump() => x + 1;", "var t = Bump();")]
    public async Task LocalFunctionsAreRejected(string decl, string use)
    {
        var diags = await Run($$"""
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static int Use(int x)
                {
                    Spec.Requires(x >= 0 && x <= 10, "Small.");
                    {{use}}
                    return x;

                    {{decl}}
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER005" && d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("local function"));
    }

    [Fact]
    public async Task LocalFunctionsOutsideVerifiableCodeAreNotReported()
    {
        var diags = await Run("""
            public static class C
            {
                public static int Use(int x)
                {
                    return Twice(x);
                    static int Twice(int y) => y * 2;
                }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Id == "VER005");
    }

    [Fact]
    public async Task OverridingAContractedVirtualMethodIsRejected()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record Shape
            {
                public virtual int Area()
                {
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    return 0;
                }
            }
            [Verifiable] public sealed record Neg : Shape
            {
                public override int Area() => -1;
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("Neg.Area") && Msg(d).Contains("Shape.Area"));
    }

    [Fact]
    public async Task OverridingAVirtualMethodWithoutContractsIsAccepted()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record Shape
            {
                public virtual int Area() => 0;
            }
            [Verifiable] public sealed record Sq : Shape
            {
                public override int Area() => 4;
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task StaticReadonlyFieldReadsAreTheSameValue()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable, UncheckedArithmetic] public static class C
            {
                private static readonly int K = 5;
                public static int Zero(int x)
                {
                    Spec.Requires(x >= 0 && x <= 10, "Small.");
                    Spec.Ensures<int>(r => r == x, "Adds K and takes it away again.");
                    return x + K - K;
                }
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task DifferentStaticReadonlyFieldsAreNotConflated()
    {
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                private static readonly int K = 5;
                private static readonly int L = 5;
                public static int Zero(int x)
                {
                    Spec.Requires(x >= 0 && x <= 10, "Small.");
                    Spec.Ensures<int>(r => r == x, "Only true if K == L, which the prover cannot know.");
                    return x + K - L;
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    // ---- #150: virtual properties, constrained interface calls, contracted interface members ----

    private const string VirtualTypes = """
        using Verifiable.Contracts;
        [Verifiable] public record VBase(int X) { public virtual int Read => 10; public virtual int Get() => 10; }
        [Verifiable] public sealed record VLeaf(int X) : VBase(X) { public override int Read => 7; public override int Get() => 7; }
        public interface ICalc { [Verifiable] int Calc() { Spec.Ensures<int>(r => r == 42, "Forty-two."); return 42; } }
        [Verifiable] public readonly record struct GoodCalc : ICalc;
        """;

    [Fact]
    public async Task AVirtualPropertyOnAnUnsealedReceiverIsRefused()
    {
        // The base getter's body (10) is not what runs on a derived record. Before #250 the read was an unknown value; now
        // it is refused like a virtual call, since the override that runs may be code nobody checked, which may throw.
        var diags = await Run(VirtualTypes + """
            [Verifiable] public static class C
            {
                public static int Read(VBase b) { Spec.Ensures<int>(r => r == 10, "Base."); return b.Read; }
                public static bool Twice(VBase b) { Spec.Ensures<bool>(r => r, "Same."); return b.Read == b.Read; }
            }
            """);
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "VER102", StringComparison.Ordinal));
        foreach (var method in new[] { "C.Read", "C.Twice" })
        {
            Assert.Contains(diags, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && Msg(d).Contains(method, System.StringComparison.Ordinal) &&
                                        Msg(d).Contains("Virtual property read of 'VBase.Read'", System.StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AVirtualMemberOnASealedReceiverRunsItsOverride()
    {
        // The call binds to VBase.Get, but on a VLeaf the override is what runs.
        var diags = await Run(VirtualTypes + """
            [Verifiable] public static class C
            {
                public static int Read(VLeaf b) { Spec.Ensures<int>(r => r == 7, "Leaf."); return b.Read; }
                public static int Call(VLeaf b) { Spec.Ensures<int>(r => r == 7, "Leaf."); return b.Get(); }
                public static int Wrong(VLeaf b) { Spec.Ensures<int>(r => r == 10, "Base."); return b.Get(); }
            }
            """);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 1 && errors[0].Id == "VER102" && Msg(errors[0]).Contains("C.Wrong", System.StringComparison.Ordinal),
            string.Join("\n", errors.Select(Msg)));
    }

    [Fact]
    public async Task ABaseCallRunsExactlyTheBaseMethod()
    {
        // `base.Get()` is not a virtual call: it runs VMid.Get whatever the object is, so it is not refused.
        var diags = await Run("""
            using Verifiable.Contracts;
            [Verifiable] public record VMid(int X) { public virtual int Get() => 10; }
            [Verifiable] public record VTop(int X) : VMid(X)
            {
                public int Once() { Spec.Ensures<int>(r => true, "Any."); return base.Get(); }
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task AnInterfaceCallOnAStructConstrainedTypeParameterIsRefused()
    {
        var diags = await Run(VirtualTypes + """
            [Verifiable] public static class C
            {
                public static int Call<T>(T t) where T : struct, ICalc { Spec.Ensures<int>(r => r == 42, "Trusts."); return t.Calc(); }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && Msg(d).Contains("type parameter 'T'", System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnInterfaceCallOnAKnownStructUsesWhatRuns()
    {
        // GoodCalc keeps the default method, so its contract is the one that holds.
        var diags = await Run(VirtualTypes + """
            [Verifiable] public static class C
            {
                public static int Call(GoodCalc g) { Spec.Ensures<int>(r => r == 42, "Default."); return ((ICalc)g).Calc(); }
            }
            """);
        AssertNoErrors(diags);
    }

    [Fact]
    public async Task ImplementingAContractedInterfaceMethodIsRefused()
    {
        var diags = await Run(VirtualTypes + """
            [Verifiable] public readonly record struct BadCalc : ICalc { public int Calc() => 0; }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && Msg(d).Contains("implements contracted ICalc.Calc", System.StringComparison.Ordinal));
    }
}
