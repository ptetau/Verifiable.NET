using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The second review of #247. Three ways a cast that depends on the runtime type was still proved as if it succeeded:
/// inside a helper with no contracts, whose refusal was only a warning while its callers were proved; stepped over by
/// the sequence and LINQ shortcuts, which never lowered it; and through <c>dynamic</c>. Every program here throws or
/// returns what its contract denies at run time (see <c>Soundness/Corpus/calls/runtime-type-*.cs</c> for the witnesses),
/// so none may pass.
/// </summary>
public class RuntimeTypeRefusalTests
{
    private const string Shapes = """
        using Verifiable.Contracts;
        [Verifiable] public record Shape(int Size);
        [Verifiable] public sealed record Square(int Size) : Shape(Size) { public int Seven() => 7; }
        """;

    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    // The explanation is wrapped at 80 columns; a phrase may span a line break.
    private static string Msg(Diagnostic d) =>
        string.Join(' ', d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Show(Diagnostic[] diags) =>
        string.Join("\n", diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => $"{d.Id} {d.Severity}: {Msg(d)}"));

    /// <summary>A VER101 error (never a warning) on <paramref name="method"/> that gives <paramref name="reason"/>.</summary>
    private static void AssertRefusedAsError(Diagnostic[] diags, string method, string reason) =>
        Assert.True(
            diags.Any(d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error &&
                           Msg(d).Contains(method, StringComparison.Ordinal) && Msg(d).Contains(reason, StringComparison.Ordinal)),
            Show(diags));

    private const string RuntimeType = "it depends on the runtime type";

    // ---- 1. A helper with no contracts that holds a refused cast -------------------------------------------------

    [Fact]
    public async Task AHelperThatCastsDownIsAnErrorNotAWarning_Down()
    {
        // `Caller(new Shape(1))` throws InvalidCastException in Down; Caller2 claimed it returns true.
        var diags = await Run(Shapes + """
            [Verifiable] public static class T
            {
                private static Square Down(object o) => (Square)o;
                public static bool Caller(Shape s)
                {
                    Spec.Requires(s is not null, "s");
                    Spec.Ensures<bool>(r => r, "t");
                    var q = Down(s);
                    return true;
                }
                public static bool Caller2()
                {
                    Spec.Ensures<bool>(r => r, "t");
                    return Caller(new Shape(1));
                }
            }
            """);
        AssertRefusedAsError(diags, "T.Down", RuntimeType);
        Assert.DoesNotContain(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public async Task AHelperThatCastsDownIsAnErrorNotAWarning_AsAndSeven()
    {
        // `Caller()` returns false (AsSq gives null), and `UseDown(new Shape(1))` throws InvalidCastException.
        var diags = await Run(Shapes + """
            [Verifiable] public static class T
            {
                private static Square AsSq(object o) => (o as Square)!;
                public static bool NeverNull(Shape s)
                {
                    Spec.Requires(s is not null, "s");
                    Spec.Ensures<bool>(r => r, "t");
                    return AsSq(s) is not null;
                }
                public static bool Caller()
                {
                    Spec.Ensures<bool>(r => r, "t");
                    return NeverNull(new Shape(1));
                }
                private static Square Down(object o) => (Square)o;
                public static int UseDown(Shape s)
                {
                    Spec.Requires(s is not null, "s");
                    Spec.Ensures<int>(r => r == 7, "t");
                    return Down(s).Seven();
                }
            }
            """);
        AssertRefusedAsError(diags, "T.AsSq", RuntimeType);
        AssertRefusedAsError(diags, "T.Down", RuntimeType);
        Assert.DoesNotContain(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public async Task AHelperThatCastsDownIsAnErrorEvenWhenNothingHereCallsIt()
    {
        // A cast that can fail is itself an obligation, like a division: a caller in another assembly may rely on it.
        var diags = await Run(Shapes + """
            [Verifiable] public static class T
            {
                public static Square Lone(object o) => (Square)o;
            }
            """);
        AssertRefusedAsError(diags, "T.Lone", RuntimeType);
    }

    /// <summary>
    /// The wider question of the review: the same false proof came from every construct a helper with no contracts could
    /// not translate, before #247 too. A type pattern with <c>null!</c>, a switch whose type pattern may match no arm and
    /// <c>with</c> on a null value were warnings at the helper, and the callers below were proved.
    /// </summary>
    [Theory]
    [InlineData("""
        private static int Sw(Shape s) => s switch { Square => 1 };
        public static bool C() { Spec.Ensures<bool>(r => r, "t"); var x = Sw(new Shape(1)); return true; }
        """, "T.Sw", "type pattern")]
    [InlineData("""
        private static Square AsSq(Shape s) => s is Square q ? q : null!;
        public static bool C(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<bool>(r => r, "t"); return AsSq(s) is not null; }
        """, "T.AsSq", "type pattern")]
    [InlineData("""
        private static Shape Wi(Shape? s) => s! with { Size = 1 };
        public static bool C() { Spec.Ensures<bool>(r => r, "t"); var x = Wi(null); return true; }
        """, "T.Wi", "'with' on 'Shape'")]
    public async Task AnUntranslatableHelperThatCodeCallsIsAnError(string members, string helper, string reason)
    {
        var diags = await Run(Shapes + "[Verifiable] public static class T {\n" + members + "\n}");
        AssertRefusedAsError(diags, helper, reason);
        AssertRefusedAsError(diags, helper, "is proved as if the call returns normally");
        Assert.DoesNotContain(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public async Task AnUntranslatableMethodThatNothingCallsIsAnErrorToo()
    {
        // Before #250 this was a warning, since nothing here names it; a caller in another assembly, or a call the
        // compiler adds, would still have relied on it.
        var diags = await Run(Shapes + """
            [Verifiable] public static class T
            {
                public static Square? Lone(Shape s) => s is Square q ? q : null;
            }
            """);
        var notChecked = Assert.Single(diags, d => d.Id == "VER101");
        Assert.Equal(DiagnosticSeverity.Error, notChecked.Severity);
    }

    // ---- 2. Casts that the sequence and LINQ shortcuts stepped over ---------------------------------------------

    [Theory]
    [InlineData("""
        public static int F(ImmutableArray<int> arr)
        { Spec.Requires(!arr.IsDefault, "nd"); Spec.Ensures<int>(r => r == arr.Length, "t"); return ((IEnumerable<long>)(object)arr).ToImmutableList().Count; }
        """)]
    [InlineData("""
        public static int F(ImmutableArray<int> arr)
        { Spec.Requires(!arr.IsDefault, "nd"); Spec.Ensures<int>(r => r == arr.Length, "t"); return ImmutableArray.CreateRange((IEnumerable<long>)(object)arr).Length; }
        """)]
    [InlineData("""
        public static int F(ImmutableList<int> a, ImmutableList<long> b)
        { Spec.Requires(a is not null && b is not null, "nn"); Spec.Ensures<int>(r => r == a.Count + b.Count, "t"); return a.AddRange((IEnumerable<int>)(object)b).Count; }
        """)]
    [InlineData("""
        public static int F(ImmutableHashSet<int> a, ImmutableHashSet<long> b)
        { Spec.Requires(a is not null && b is not null && a.Count == 0, "nn"); Spec.Ensures<int>(r => r == b.Count, "t"); return a.Union((IEnumerable<int>)(object)b).Count; }
        """)]
    [InlineData("""
        public static int F(ImmutableArray<int> arr)
        { Spec.Requires(!arr.IsDefault, "nd"); Spec.Ensures<int>(r => r == arr.Length, "t"); return ((IEnumerable<long>)(object)arr).Where(x => true).Count(); }
        """)]
    [InlineData("""
        public static int F(ImmutableArray<int> arr)
        { Spec.Requires(!arr.IsDefault, "nd"); Spec.Ensures<int>(r => r == arr.Length, "t"); return ((IEnumerable<long>)(object)arr).Count(); }
        """)]
    [InlineData("""
        public static int F(ImmutableList<int> l)
        { Spec.Requires(l is not null, "nn"); Spec.Ensures<int>(r => r == l.Count, "t"); return ((IEnumerable<long>)(object)l).ToImmutableArray().Length; }
        """)]
    [InlineData("""
        public static int F((object, int) t)
        { Spec.Ensures<int>(r => r == 1, "t"); return (((Square, int))t).Item2; }
        """)]
    public async Task ACastInsideASequenceShortcutIsRefused(string member)
    {
        var diags = await Run("""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            """ + Shapes + "[Verifiable] public static class T {\n" + member + "\n}");
        AssertRefusedAsError(diags, "T.F", RuntimeType);
    }

    [Fact]
    public async Task AnUpcastIntoASequenceShortcutStaysModelled()
    {
        var diags = await Run("""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            [Verifiable] public static class T
            {
                public static int F(ImmutableArray<int> arr)
                {
                    Spec.Requires(!arr.IsDefault, "nd");
                    Spec.Ensures<int>(r => r == arr.Length, "t");
                    return ((IEnumerable<int>)arr).ToImmutableList().Count;
                }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER103" or "VER106");
    }

    // ---- 3. dynamic -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""
        public static bool F() { Spec.Ensures<bool>(r => r, "t"); return (decimal)(dynamic)1.5m == 1m; }
        """)]
    [InlineData("""
        public static bool F(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<bool>(r => !r, "t"); return (Shape)(object)((dynamic)s as Square) is null; }
        """)]
    [InlineData("""
        public static int F(Shape s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 7, "t"); Square q = (dynamic)s; return q.Seven(); }
        """)]
    [InlineData("""
        public static bool F(int i) { Spec.Ensures<bool>(r => r, "t"); return (int)(dynamic)i == i; }
        """)]
    public async Task DynamicIsRefused(string member)
    {
        var diags = await Run(Shapes + "[Verifiable] public static class T {\n" + member + "\n}");
        AssertRefusedAsError(diags, "T.F", "uses 'dynamic'");
        Assert.Contains(diags, d => d.Id == "VER006" && d.Severity == DiagnosticSeverity.Error && Msg(d).Contains("dynamic", StringComparison.Ordinal));
    }
}
