using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Decision 0019: an interface may be the type of a value when every type that implements it is proved to keep its rules.</summary>
public class CheckedInterfaceTests
{
    private const string Rule = """
        #nullable enable
        using System;
        using System.Collections.Immutable;
        using System.Diagnostics.CodeAnalysis;
        using System.Linq;
        using Verifiable.Contracts;
        [Verifiable]
        public interface IRule
        {
            long TaxOn(long net)
            {
                Spec.Requires(net >= 0 && net <= 1000, "A sale.");
                Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
                return 0;
            }
        }
        [Verifiable] public sealed record NoTax : IRule;
        """;

    [Theory]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) => r.TaxOn(5); }")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) { Spec.Ensures<long>(t => t <= 5); return r.TaxOn(5); } }")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule? r) => r is null ? 0 : r.TaxOn(5); }")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule? r) => r?.TaxOn(5) ?? 0; }")]
    [InlineData("[Verifiable] public static class A { public static bool F(IRule? r) => r == null; }")]
    [InlineData("[Verifiable] public static class A { public static IRule F(bool b) => b ? new NoTax() : new Half(); } [Verifiable] public sealed record Half : IRule { public long TaxOn(long net) => net / 2; }")]
    [InlineData("[Verifiable] public static class A { public static ImmutableArray<IRule> F() => [new NoTax(), new NoTax()]; }")]
    [InlineData("[Verifiable] public static class A { public static long F(ImmutableArray<IRule> rs) { Spec.Requires(!rs.IsDefault); long sum = 0; foreach (var r in rs) { Spec.LoopInvariant(sum >= 0 && sum <= 1000); sum = Math.Min(1000, sum + r.TaxOn(5)); } return sum; } }")]
    [InlineData("[Verifiable] public readonly record struct Part(long Fee) : IRule { public long TaxOn(long net) => Fee >= 0 && Fee <= net ? Fee : 0; }")]
    [InlineData("[Verifiable] public sealed record Part : IRule { long IRule.TaxOn(long net) => net / 4; }")]
    [InlineData("[Verifiable] public record Part : IRule { public virtual long TaxOn(long net) => net / 4; } [Verifiable] public sealed record Less : Part { public override long TaxOn(long net) => net / 8; }")]
    [InlineData("[Verifiable] public abstract record Part : IRule { public abstract long TaxOn(long net); } [Verifiable] public sealed record Less : Part { public override long TaxOn(long net) => net / 8; }")]
    [InlineData("[Verifiable] public interface ISales : IRule { long Rate(); } [Verifiable] public sealed record Sales : ISales { public long Rate() => 1; public long TaxOn(long net) => net / 8; } [Verifiable] public static class A { public static IRule F(ISales s) => s; }")]
    [InlineData("[Verifiable] public interface ISales : IRule { long IRule.TaxOn(long net) => net / 3; } [Verifiable] public sealed record Sales : ISales;")]
    [InlineData("[Verifiable] public readonly record struct Pair(IRule Low, IRule High) { public long Both() => Low.TaxOn(3) + High.TaxOn(4); }")]
    [InlineData("[Verifiable] public readonly record struct Of<T>(T Rule) where T : IRule { public long Tax() => Rule.TaxOn(3); } [Verifiable] public static class A { public static Of<NoTax> F() => new(new NoTax()); }")]
    [InlineData("[Verifiable] public static class A { public static long G(IRule r) => r.TaxOn(1); public static long F<T>(T r) where T : IRule => G(r); }")]
    public async Task ProgramsThatKeepTheRules_AreAccepted(string code)
    {
        var errors = await ErrorsOf(Rule + code);
        Assert.True(errors.Length == 0, string.Join('\n', errors.Select(e => e.GetMessage(CultureInfo.InvariantCulture))));
    }

    [Theory]
    // A caller must keep the precondition, and knows no more than the postcondition.
    [InlineData("[Verifiable] public static class A { public static long F(IRule r, long n) => r.TaxOn(n); }", "VER102")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) { Spec.Ensures<long>(t => t <= 4); return r.TaxOn(5); } }", "VER102")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) { Spec.Ensures<long>(t => t == 0); return r.TaxOn(5) - r.TaxOn(5); } }", "VER102")]
    [InlineData("[Verifiable] public static class A { public static long F<T>(T r, long n) where T : IRule => r.TaxOn(n); }", "VER102")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule? r) => r!.TaxOn(5); }", "VER102")]
    // An implementation must keep the postcondition, and may not narrow the precondition.
    [InlineData("[Verifiable] public sealed record Bad : IRule { public long TaxOn(long net) => net + 1; }", "VER102")]
    [InlineData("[Verifiable] public sealed record Bad : IRule { long IRule.TaxOn(long net) => net + 1; }", "VER102")]
    [InlineData("[Verifiable] public readonly record struct Bad : IRule { public long TaxOn(long net) => -1; }", "VER102")]
    [InlineData("[Verifiable] public interface ISales : IRule { long IRule.TaxOn(long net) => -1; }", "VER102")]
    [InlineData("[Verifiable] public abstract record Part : IRule { public abstract long TaxOn(long net); } [Verifiable] public sealed record Bad : Part { public override long TaxOn(long net) => -1; }", "VER102")]
    [InlineData("[Verifiable] public sealed record Bad : IRule { public long TaxOn(long net) { Spec.Requires(net > 5); return 0; } }", "VER101")]
    // An implementation nobody proved.
    [InlineData("public sealed record Bad : IRule;", "VER006")]
    [InlineData("public sealed record Bad : IRule { public long TaxOn(long net) => 0; }", "VER006")]
    [InlineData("public struct Bad : IRule { public long TaxOn(long net) => 0; }", "VER006")]
    [InlineData("public class Host { private sealed class Bad : IRule { public long TaxOn(long net) => 0; } }", "VER006")]
    [InlineData("public interface ISales : IRule { }", "VER006")]
    [InlineData("[Verifiable] public record Good : IRule; public sealed record Bad : Good;", "VER006")]
    [InlineData("[VerifiableCandidate] public sealed record Bad : IRule { public long TaxOn(long net) => 0; }", "VER006")]
    [InlineData("[Verifiable] public sealed record Bad : IRule { [Unverifiable] public long TaxOn(long net) => 0; }", "VER006")]
    [InlineData("[Verifiable] public sealed record Bad : IRule { [PureAxiom] public long TaxOn(long net) => 0; }", "VER006")]
    [InlineData("public record Old { public long TaxOn(long net) => 0; } [Verifiable] public sealed record Bad : Old, IRule;", "VER006")]
    [InlineData("[Verifiable] public record Old { public long TaxOn(long net) => 0; } [Verifiable] public sealed record Bad : Old, IRule;", "VER006")]
    // What the type of the value does not say.
    [InlineData("[Verifiable] public static class A { public static NoTax F(IRule r) => (NoTax)r; }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static bool F(IRule r) => r is NoTax; }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static int F(IRule r) => r switch { NoTax => 1, _ => 2 }; }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static bool F(IRule a, IRule b) => a == b; }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static bool F(IRule a, IRule b) => a.Equals(b); }", "VER006")]
    [InlineData("[Verifiable] public sealed record Held(IRule R); [Verifiable] public static class A { public static bool F(Held a, Held b) => a == b; }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static string F(IRule a) => $\"{a}\"; }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static bool F(ImmutableArray<IRule> rs, IRule r) { Spec.Requires(!rs.IsDefault); return rs.Contains(r); } }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static bool F(ImmutableDictionary<IRule, int> rs, IRule r) => rs.ContainsKey(r); }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static long G(IRule r) => r.TaxOn(1); public static long F() => G(null!); }", "VER102")]
    // A contract may not call a method of an interface yet.
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) { Spec.Ensures<long>(t => t == r.TaxOn(5)); return r.TaxOn(5); } }", "VER101")]
    // A call that can come back.
    [InlineData("[Verifiable] public sealed record Loop(IRule Next) : IRule { public long TaxOn(long net) => Next.TaxOn(net); }", "VER101")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r, long n) { Spec.Requires(n >= 0 && n <= 1000); return r.TaxOn(n) / 2; } } [Verifiable] public sealed record Loop(IRule Next) : IRule { public long TaxOn(long net) => A.F(Next, net); }", "VER101")]
    public async Task ProgramsThatDoNot_AreRefused(string code, string id)
    {
        var errors = await ErrorsOf(Rule + code);
        Assert.True(errors.Any(e => string.Equals(e.Id, id, StringComparison.Ordinal)), $"No {id} in: " + string.Join('\n', errors.Select(e => e.GetMessage(CultureInfo.InvariantCulture))));
        Assert.DoesNotContain(errors, e => string.Equals(e.Id, "VER103", StringComparison.Ordinal));
    }

    /// <summary>Code that is not verified must keep the interface's precondition too, on the interface and on a type that implements it.</summary>
    [Theory]
    [InlineData("IRule")]
    [InlineData("Half")]
    public async Task ACallThatNobodyChecks_IsReportedAtTheBoundary(string receiver)
    {
        var code = $"public static class A {{ public static long F({receiver} r, long n) => r.TaxOn(n); }} [Verifiable] public sealed record Half : IRule {{ public long TaxOn(long net) => net / 2; }}";
        var all = await AnalyzerTestHarness.AnalyzeWithAdditionalFilesAsync(
            Rule + code, [], new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.VerifiableEnforceInboundBoundary"] = "true" }, new InboundBoundaryAnalyzer());
        Assert.Contains(all, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("long X { get; }", "", true)]
    [InlineData("long X { get { Spec.Ensures<long>(x => x > 0); return 1; } }", "", false)]
    [InlineData("string X { get; }", "?", false)]
    [InlineData("string? X { get; }", "", false)]
    public async Task AStoredProperty_ImplementsAGetterOnlyWhenThereIsNothingToProve(string member, string nullable, bool accepted)
    {
        var type = member.StartsWith("long", StringComparison.Ordinal) ? "long" : "string";
        var errors = await ErrorsOf($"#nullable enable\nusing Verifiable.Contracts; [Verifiable] public interface I {{ {member} }} [Verifiable] public sealed record R({type}{nullable} X) : I;");
        Assert.Equal(accepted, errors.Length == 0);
        Assert.All(errors, e => Assert.Equal("VER006", e.Id));
    }

    [Theory]
    [InlineData("string M(string? s)", "public string M(string s) => s;")]
    [InlineData("string M()", "public string? M() => null;")]
    [InlineData("int M(ImmutableArray<int> x)", "public int M([NonDefault] ImmutableArray<int> x) => x.Length;")]
    [InlineData("[ConsumesObligation] void M(int x)", "public void M(int x) { }")]
    [InlineData("[return: MaybeNull] string M()", "public string M() => \"\";")]
    public async Task ADeclarationThatDiffersInWhatMayBeNull_IsRefused(string member, string implementation)
    {
        var errors = await ErrorsOf($"#nullable enable\nusing System.Collections.Immutable; using System.Diagnostics.CodeAnalysis; using Verifiable.Contracts; [Verifiable] public interface I {{ {member}; }} [Verifiable] public sealed record R : I {{ {implementation} }}");
        Assert.Contains(errors, e => string.Equals(e.Id, "VER006", StringComparison.Ordinal) && e.GetMessage(CultureInfo.InvariantCulture).Contains("not declared the same way", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public interface I<T> { T M(); }")]
    [InlineData("public interface I { T M<T>(T x); }")]
    [InlineData("public interface I { static abstract int M(); }")]
    [InlineData("public interface I { int X { get; set; } }")]
    [InlineData("public interface I { int this[int i] { get; } }")]
    [InlineData("public interface I { [Invariant] bool Ok { get; } }")]
    [InlineData("public interface I { event System.Action E; }")]
    [InlineData("public interface I { int M(ref int x); }")]
    public async Task AnInterfaceTheProverCannotFollow_MayNotBeMarked(string code)
    {
        var errors = await ErrorsOf("using Verifiable.Contracts; [Verifiable] " + code);
        Assert.Contains(errors, e => string.Equals(e.Id, "VER006", StringComparison.Ordinal) && e.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be `[Verifiable]`", StringComparison.Ordinal));
    }

    private const string Library = """
        #nullable enable
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        namespace Lib;
        [Verifiable]
        public interface IRule
        {
            string Name { get; }
            long TaxOn(long net)
            {
                Spec.Requires(net >= 0 && net <= 1000, "A sale.");
                Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
                return 0;
            }
        }
        [Verifiable]
        public interface IPriced
        {
            long Cents { get { Spec.Ensures<long>(c => c >= 0 && c <= 100, "A price."); return 0; } }
        }
        [Verifiable]
        public interface IHiddenRules
        {
            private static bool Fine(long c) => c >= 0;
            long Cents { get { Spec.Ensures<long>(c => Fine(c), "A price."); return 0; } }
            long Net(long n) { Spec.Ensures<long>(c => Fine(c), "A price."); return 0; }
            void Note(long n) { Spec.Requires(n == 0, "Nothing."); Spec.Ensures(n >= 0, "A price."); }
            long Late(bool b) { if (b) { Spec.Ensures<long>(c => Fine(c), "A price."); } return 0; }
        }
        [Verifiable]
        public interface ICount { int Of(ImmutableArray<int> items); }
        [Verifiable]
        public sealed record Third(string Name) : IRule { public long TaxOn(long net) => net / 3; }
        [Verifiable]
        public sealed record Held(IRule Rule);
        [Verifiable]
        public sealed record Money(long Cents);
        [Verifiable]
        public static class Taxes
        {
            public static long Of(IRule rule, long net)
            {
                Spec.Requires(net >= 0 && net <= 1000, "A sale.");
                Spec.Ensures<long>(tax => tax <= net, "Never more than the sale.");
                return rule.TaxOn(net);
            }

            public static long OfHeld(Held held) => held.Rule.TaxOn(5);

            public static long OfAny<T>(T rule) where T : IRule => rule.TaxOn(5);

            public static long Price(IPriced item) { Spec.Ensures<long>(c => c >= 0, "Never negative."); return item.Cents; }

            public static long Half(Money money) => money.Cents / 2;
        }
        """;

    [Theory]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) { Spec.Ensures<long>(t => t <= 5); return r.TaxOn(5); } }")]
    [InlineData("[Verifiable] public static class A { public static long F() { Spec.Ensures<long>(t => t <= 5); return Taxes.Of(new Half(\"\"), 5) + 0; } } [Verifiable] public sealed record Half(string Name) : IRule { public long TaxOn(long net) => net / 2; }")]
    [InlineData("[Verifiable] public static class A { public static long F() => Taxes.OfHeld(new Held(new None(\"\"))) / 2 + Taxes.Of(new Third(\"\"), 6) / 2; } [Verifiable] public sealed record None(string Name) : IRule;")]
    [InlineData("[Verifiable] public sealed record Fixed(string Name) : IRule { public long TaxOn(long net) => Taxes.Half(new Money(0)) == 0 ? 0 : net; }")]
    [InlineData("[Verifiable] public static class A { public static string F(IRule r) => r.Name; }")]
    [InlineData("[Verifiable] public static class A { public static long F(IPriced p) { Spec.Ensures<long>(c => c >= 0 && c <= 100); return p.Cents; } }")]
    [InlineData("[Verifiable] public sealed record Item : IPriced { public long Cents => 5; }")]
    [InlineData("[Verifiable] public sealed record Item : IPriced;")]
    [InlineData("[Verifiable] public sealed record Item : IHiddenRules;")]
    public async Task AnInterfaceOfAnotherProject_WorksTheSame(string code)
    {
        var errors = await ErrorsWithLibrary(code);
        Assert.True(errors.Length == 0, string.Join('\n', errors.Select(e => e.GetMessage(CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("[Verifiable] public sealed record Bad(string Name) : IRule { public long TaxOn(long net) => net + 1; }", "VER102")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r, long n) => r.TaxOn(n); }", "VER102")]
    [InlineData("[Verifiable] public static class A { public static long F(IRule r) { Spec.Ensures<long>(t => t == 0); return r.TaxOn(5); } }", "VER102")]
    [InlineData("public sealed record Bad(string Name) : IRule;", "VER006")]
    [InlineData("[Verifiable] public sealed record Item : IPriced { public long Cents => -5; }", "VER102")]
    [InlineData("[Verifiable] public sealed record Item(long Cents) : IPriced;", "VER006")]
    [InlineData("[Verifiable] public static class A { public static long F(IPriced p) { Spec.Ensures<long>(c => c == 0); return p.Cents; } }", "VER102")]
    // A rule this project cannot read is one it cannot prove.
    [InlineData("[Verifiable] public sealed record Item : IHiddenRules { public long Cents => 5; }", "VER006")]
    [InlineData("[Verifiable] public sealed record Item : IHiddenRules { public long Net(long n) => 5; }", "VER006")]
    [InlineData("[Verifiable] public sealed record Item : IHiddenRules { public void Note(long n) { } }", "VER006")]
    [InlineData("[Verifiable] public sealed record Item : IHiddenRules { public long Late(bool b) => 5; }", "VER006")]
    // The other project calls back into this one, which it cannot know and this one cannot see.
    [InlineData("[Verifiable] public sealed record Loop(string Name) : IRule { public long TaxOn(long net) => Taxes.Of(this, net); }", "VER101")]
    [InlineData("[Verifiable] public sealed record Loop(string Name) : IRule { public long TaxOn(long net) => Taxes.OfHeld(new Held(this)) == 0 ? 0 : 0; }", "VER101")]
    [InlineData("[Verifiable] public sealed record Loop(string Name) : IRule { public long TaxOn(long net) => Taxes.OfAny(this) == 0 ? 0 : 0; }", "VER101")]
    public async Task AnInterfaceOfAnotherProject_IsCheckedTheSame(string code, string id)
    {
        var errors = await ErrorsWithLibrary(code);
        Assert.True(errors.Any(e => string.Equals(e.Id, id, StringComparison.Ordinal)), $"No {id} in: " + string.Join('\n', errors.Select(e => e.GetMessage(CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("build_property.VerifiableNonDefaultImmutableArrays", true)]
    [InlineData("build_property.VerifiableClosedEnums", true)]
    [InlineData("build_property.Other", false)]
    public async Task ASettingTheOtherProjectDoesNotCheck_IsRefusedOnAnImplementation(string setting, bool refused)
    {
        var errors = await ErrorsWithLibrary("[Verifiable] public sealed record C : ICount { public int Of(ImmutableArray<int> items) => 1; }", setting);
        Assert.Equal(refused, errors.Any(e => string.Equals(e.Id, "VER101", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AnInterfaceOfAProjectThatNobodyChecked_IsNotReliedOn()
    {
        var notChecked = AnalyzerTestHarness.CompileLibraryReference(Library, "ReferencedLibrary", buildProperties: null, generators: []);
        var all = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            "using Lib;\nusing Verifiable.Contracts;\n[Verifiable] public static class A { public static string F(IRule r) => r.Name; }",
            [notChecked], buildProperties: null, extraGenerators: null, new VerifiableSmtAnalyzer());
        Assert.Contains(all, d => string.Equals(d.Id, "VER101", StringComparison.Ordinal));
    }

    private static async Task<Diagnostic[]> ErrorsWithLibrary(string code, string setting = "build_property.Other") =>
        [.. (await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            "#nullable enable\nusing System.Collections.Immutable;\nusing Lib;\nusing Verifiable.Contracts;\n" + code,
            [AnalyzerTestHarness.CompileLibraryReference(Library)],
            new Dictionary<string, string>(StringComparer.Ordinal) { [setting] = "true" }, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false)).Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static async Task<Diagnostic[]> ErrorsOf(string source)
    {
        var all = await AnalyzerTestHarness.AnalyzeReportingSuppressedAsync(
            source, [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer()], CancellationToken.None).ConfigureAwait(false);
        return [.. all.Where(d => d.Severity == DiagnosticSeverity.Error)];
    }
}
