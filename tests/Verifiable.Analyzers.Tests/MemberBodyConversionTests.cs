using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #304 and the #303 review (F1-F3): the prover followed a property's or an indexer's body as the bare expression, without
/// C#'s conversion of it to the member's type. A widening (<c>long L =&gt; N</c> over an <c>int</c>) was lost, so with
/// unchecked arithmetic <c>new H(int.MaxValue).L + 1</c> was proved negative (the CLR gives 2147483648); a hand-written
/// <c>implicit operator long</c> of a <c>[TypeAlias&lt;int&gt;]</c> was skipped, so <c>this[int i] =&gt; Q</c> was proved to
/// give <c>Q.Value</c> (the CLR gives ten times it); and <c>Square? this[byte i] =&gt; null</c> was a Z3 sort error (VER103).
/// The body is now the returned value, with the conversion. The CLR witnesses are the corpus entries
/// <c>calls/property-body-conversion.cs</c> and <c>calls/indexer-body-conversion.cs</c>.
/// </summary>
public class MemberBodyConversionTests
{
    private const string Types = """
        [TypeAlias<int>("A quantity is from 1 to 1000.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value >= 1 && value <= 1000;
            public static implicit operator long(Qty q) => q.Value * 10L;
        }
        [Verifiable] public sealed record Square(int Size);
        [Verifiable] public sealed record Holder(Qty Q)
        {
            public long this[int i] => Q;
            public long this[long i] { get { Spec.Requires(i >= 0, "An index."); return Q; } }
            public long? this[short i] => Q;
            public long Prop => Q;
            public long Got { get => Q; }
        }
        [Verifiable] public sealed record H(int N)
        {
            public long L => N;
            public long Block { get { return N; } }
            public long this[int i] => N;
            public Square? this[byte i] => null;
            public int? this[short i] => N;
        }
        // The getter is unchecked like the callers below: a body is only expanded in code that does its arithmetic the same way.
        [Verifiable, UncheckedArithmetic] public sealed record HU(int N)
        {
            public long L => N;
            public long Block { get { return N; } }
            public long this[int i] => N;
            public int? this[short i] => N;
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app, string attributes = "[Verifiable]") =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using Verifiable.Contracts;
            {{Types}}
            {{attributes}} public static class App
            {
            {{app}}
            }
            """, extraReferences: null, buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsErrorFor(Diagnostic d, string method) =>
        d.Severity == DiagnosticSeverity.Error &&
        (d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method} fails", StringComparison.Ordinal) ||
         d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method}:", StringComparison.Ordinal));

    private static void AssertNoSortError(ImmutableArray<Diagnostic> diags) =>
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104" || d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));

    private static void AssertProved(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        AssertNoSortError(diags);
        foreach (var method in methods)
        {
            Assert.False(diags.Any(d => IsErrorFor(d, method)), $"{method} was refused:\n{Show(diags)}");
        }
    }

    private static void AssertRefused(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        AssertNoSortError(diags);
        foreach (var method in methods)
        {
            Assert.True(diags.Any(d => d.Id is "VER101" or "VER102" && IsErrorFor(d, method)), $"{method} was not refused:\n{Show(diags)}");
        }
    }

    /// <summary>F2 (#304): a widening in a property body; and the same in an indexer body.</summary>
    [Fact]
    public async Task AWideningInTheBody_IsFollowed()
    {
        var diags = await Analyze("""
                public static long Wraps() { Spec.Ensures<long>(r => r < 0, "Wrong."); return new HU(2147483647).L + 1; }
                public static long WrapsBlock() { Spec.Ensures<long>(r => r < 0, "Wrong."); return new HU(2147483647).Block + 1; }
                public static long WrapsIndexed() { Spec.Ensures<long>(r => r < 0, "Wrong."); return new HU(2147483647)[0] + 1; }
                public static long Next(int n) { Spec.Ensures<long>(r => r == (long)n + 1, "x"); return new HU(n).L + 1; }
                public static long NextBlock(int n) { Spec.Ensures<long>(r => r == (long)n + 1, "x"); return new HU(n).Block + 1; }
                public static long NextIndexed(int n) { Spec.Ensures<long>(r => r == (long)n + 1, "x"); return new HU(n)[0] + 1; }
                public static int? Wrapped(int n) { Spec.Ensures<int?>(r => r == n, "x"); return new HU(n)[(short)0]; }
            """, "[Verifiable, UncheckedArithmetic]");
        AssertRefused(diags, ["App.Wraps", "App.WrapsBlock", "App.WrapsIndexed"]);
        AssertProved(diags, ["App.Next", "App.NextBlock", "App.NextIndexed", "App.Wrapped"]);
    }

    /// <summary>F1: a user-defined conversion in an indexer or property body is not skipped, in every form of the body.</summary>
    [Fact]
    public async Task AUserDefinedConversionInTheBody_IsNotSkipped()
    {
        var diags = await Analyze("""
                public static long Indexed(Qty q) { Spec.Ensures<long>(r => r == q.Value, "Wrong."); return new Holder(q)[0]; }
                public static long Block(Qty q) { Spec.Ensures<long>(r => r == q.Value, "Wrong."); return new Holder(q)[0L]; }
                public static long? Nullable(Qty q) { Spec.Ensures<long?>(r => r == q.Value, "Wrong."); return new Holder(q)[(short)0]; }
                public static long Prop(Qty q) { Spec.Ensures<long>(r => r == q.Value, "Wrong."); return new Holder(q).Prop; }
                public static long Got(Qty q) { Spec.Ensures<long>(r => r == q.Value, "Wrong."); return new Holder(q).Got; }
            """);
        AssertRefused(diags, ["App.Indexed", "App.Block", "App.Nullable", "App.Prop", "App.Got"]);
    }

    /// <summary>F3: a null converted to a nullable class in an indexer body is the modelled null, not a sort error; and the
    /// widenings, read from checked code.</summary>
    [Fact]
    public async Task AConvertedBody_InCheckedCode_IsFollowed()
    {
        var diags = await Analyze("""
                public static bool Missing(int n) { Spec.Ensures<bool>(r => r, "x"); return new H(n)[(byte)0] is null; }
                public static int Size(int n) { Spec.Ensures<int>(r => r == 1, "Wrong."); return new H(n)[(byte)0]!.Size; }
                public static long Same(int n) { Spec.Ensures<long>(r => r == n, "x"); return new H(n)[0] + new H(n).L + new H(n).Block - 2L * n; }
                public static int? Wrapped(int n) { Spec.Ensures<int?>(r => r == n, "x"); return new H(n)[(short)0]; }
            """);
        AssertProved(diags, ["App.Missing", "App.Same", "App.Wrapped"]);
        AssertRefused(diags, ["App.Size"]);
    }
}
