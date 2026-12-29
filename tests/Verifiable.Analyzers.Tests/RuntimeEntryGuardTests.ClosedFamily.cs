using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The prover assumes the rules of the case a value of a closed family of records is (#368), so the entry check looks at
/// the case: VER008 where code that is not proved passes one, the run-time guard, and the hand-off from another project.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    private const string Family = """
        [Verifiable] public abstract record Payment { internal abstract int Kind { get; } }
        [Verifiable] public sealed record Cash(PosInt Notes) : Payment { internal override int Kind => 1; }
        [Verifiable] public sealed record Card(Square Chip) : Payment { internal override int Kind => 2; }

        """;

    private const string ReadsCases = "return r is Cash c ? c.Notes.Value : r is Card k ? k.Chip.Size : 0;";

    /// <summary>
    /// A shell that has a payment but did not make it: a parameter may hold a case whose parts nothing checked, except
    /// where every case is made only by checked code.
    /// </summary>
    [Theory]
    [InlineData("", "`r.Notes` meets `PosInt.IsValid`")]
    [InlineData("", "`r.Chip` is not null")]
    [InlineData("[Verifiable]", null)]
    public async Task CaseOfAClosedFamily_PassedByUnprovedCode_IsCheckedUnlessCheckedCodeMadeIt(string attribute, string? fact)
    {
        var family = Family.Replace("[Verifiable]", attribute, StringComparison.Ordinal);
        var source = Reader("Payment", ReadsCases, family + "public static class Probe { public static int Run(Payment p) => Target.Read(p!); }");
        var errors = await Build(source).ConfigureAwait(true);
        var asked = errors.Where(e => string.Equals(e.Id, "VER008", StringComparison.Ordinal)).ToArray();
        Assert.True(fact is null ? !asked.Any(e => e.Message.Contains("`r.", StringComparison.Ordinal)) : asked.Any(e => e.Message.Contains(fact, StringComparison.Ordinal)), Shown(errors));
    }

    [Theory]
    [InlineData("new Cash(default)", "`r.Notes` meets `PosInt.IsValid`")]
    [InlineData("new Card(null!)", "`r.Chip` is not null")]
    public void CaseOfAClosedFamily_TheGuardChecksTheCaseItIs(string value, string fact)
    {
        var source = Reader("Payment", ReadsCases, Family + Passing(value));
        var thrown = Assert.Throws<PreconditionViolationException>(() => Load(Emit(Compile(source, Symbol)))());
        Assert.Contains(fact, thrown.Because, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("new Cash(new PosInt(3))", 3)]
    [InlineData("new Card(new Square(4))", 4)]
    public void CaseOfAClosedFamily_TheGuardPassesAValidCase(string value, int expected) =>
        Assert.Equal(expected, Load(Emit(Compile(Reader("Payment", ReadsCases, Family + Passing(value)), Symbol)))());

    private const string FamilyLibrary = Declarations + Family + """
        [Verifiable] public sealed record Cheque(int Number) : Payment
        {
            [Invariant("Numbered.")] public bool Numbered => Number > 0;
            internal override int Kind => 3;
        }
        [Verifiable] public sealed record Voucher : Payment { public PosInt Worth { get; init; } internal override int Kind => 4; }

        [Verifiable]
        public static class Till
        {
            public static int Take(Payment r)
            {
                Spec.Ensures<int>(x => x >= int.MinValue, "Any.");
                return r is Cash c ? 10 / c.Notes.Value : r is Card k ? k.Chip.Size : r is Cheque q ? 10 / q.Number : r is Voucher v ? 10 / v.Worth.Value : 0;
            }

            public static int First(ImmutableList<Payment> all)
            {
                Spec.Requires(all.Count > 0, "One at least.");
                Spec.Ensures<int>(x => x >= int.MinValue, "Any.");
                return all[0] is Cheque q ? 10 / q.Number : 0;
            }

            public static int Left((Payment Paid, int Count) pair)
            {
                Spec.Ensures<int>(x => x >= int.MinValue, "Any.");
                return pair.Paid is Cheque q ? 10 / q.Number : 0;
            }

            public static T Same<T>(T value) => value;
        }
        """;

    /// <summary>The code of another project assumes the rules of the case, so a proved caller proves them where it hands one over.</summary>
    [Theory]
    [InlineData("metadata", "Till.Take(new Cash(new PosInt(3)))", true)]
    [InlineData("metadata", "Till.Take(new Cash(default))", false)]
    [InlineData("metadata", "Till.Take(new Card(null!))", false)]
    [InlineData("metadata", "Till.Take(new Cash(new PosInt(3)) with { Notes = default })", false)]
    [InlineData("metadata", "Till.Take(new Cheque(7))", true)]
    [InlineData("metadata", "Till.Take(new Cheque(0))", false)]
    [InlineData("metadata", "Till.Take(new Voucher { Worth = new PosInt(2) })", true)]
    [InlineData("metadata", "Till.Take(new Voucher())", false)]
    [InlineData("source", "Till.Take(new Cash(new PosInt(3)))", true)]
    [InlineData("source", "Till.Take(new Cash(default))", false)]
    [InlineData("source", "Till.Take(new Card(null!))", false)]
    [InlineData("source", "Till.Take(new Cash(new PosInt(3)) with { Notes = default })", false)]
    [InlineData("source", "Till.Take(new Cheque(7))", true)]
    [InlineData("source", "Till.Take(new Cheque(0))", false)]
    [InlineData("source", "Till.Take(new Voucher { Worth = new PosInt(2) })", true)]
    [InlineData("source", "Till.Take(new Voucher())", false)]
    public async Task CaseOfAnotherProjectsFamily_IsProvedWhereItIsHandedOver(string setup, string call, bool proved)
    {
        var library = string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(FamilyLibrary, "Lib", AnalyzerTestHarness.CheckedBuild, generators: null)
            : AnalyzerTestHarness.CompileLibrarySourceReference(FamilyLibrary, "Lib");
        var source = $$"""
            #nullable enable
            using Verifiable.Contracts;
            [Verifiable] public static class App { public static int Run() => {{call}}; }
            """;
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, [library], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(true);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var shown = string.Join('\n', errors);
        Assert.DoesNotContain(errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id is "AD0001" or "VER103" or "VER104");
        Assert.True(proved == (errors.Count == 0), shown);
    }

    /// <summary>Every way a broken case can become a value of the family is refused, from this project and from another.</summary>
    [Theory]
    [InlineData("return Till.Take((Payment)(object)new Cheque(n));")]
    [InlineData("var c = new Cheque(n); return Till.Take(c);")]
    [InlineData("return Till.Take(n > 5 ? new Cheque(n) : new Cheque(0));")]
    [InlineData("return Till.Take(n switch { 1 => new Cheque(1), _ => new Cheque(0) });")]
    [InlineData("var t = (new Cheque(n), 1); return Till.Left(t);")]
    [InlineData("return Till.Left((new Cheque(n), 1));")]
    [InlineData("var t = (new Cheque(5) with { Number = n }, 1); return Till.Left(t);")]
    [InlineData("(Cheque, int)? t = (new Cheque(n), 1); (Payment, int)? p = t; return p is { } q ? Till.Left(q) : 0;")]
    [InlineData("object o = new Cheque(n); return Till.Take((Payment)o);")]
    [InlineData("ImmutableList<Payment> all = [new Cheque(n)]; return Till.First(all);")]
    [InlineData("var all = ImmutableList<Payment>.Empty.Add(new Cheque(n)); return Till.First(all);")]
    [InlineData("var c = new Cheque(n) as Payment; return c is null ? 0 : Till.Take(c);")]
    [InlineData("Payment p = new Cheque(1); p = new Cheque(n); return Till.Take(p);")]
    [InlineData("return Till.Take(Till.Same<Payment>(new Cheque(n)));")]
    [InlineData("Payment? p = n == 1 ? null : new Cheque(n); return p is null ? 0 : Till.Take(p);")]
    public async Task BrokenCase_IsRefusedByEveryRoute(string body)
    {
        var app = $$"""
            [Verifiable] public static class App { public static int Run(int n) { {{body}} } }
            """;
        const string Usings = "#nullable enable\nusing System.Collections.Immutable;\nusing Verifiable.Contracts;\n";
        var library = AnalyzerTestHarness.CompileLibraryReference(FamilyLibrary, "Lib", AnalyzerTestHarness.CheckedBuild, generators: null);
        foreach (var (source, references) in new (string, MetadataReference[])[] { (Usings + app, [library]), (FamilyLibrary + app, []) })
        {
            var diagnostics = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null,
                new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(true);
            var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.DoesNotContain(errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id is "AD0001" or "VER103" or "VER104");
            Assert.True(errors.Count > 0 && errors.TrueForAll(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("App.Run", StringComparison.Ordinal)),
                (references.Length == 0 ? "same project: " : "other project: ") + string.Join('\n', errors));
        }
    }

    /// <summary>What another project's code may assume is asked of a caller here that is not proved, too.</summary>
    [Fact]
    public async Task CaseOfAnotherProjectsFamily_PassedByUnprovedCode_IsVer008()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference(FamilyLibrary, "Lib", AnalyzerTestHarness.CheckedBuild, generators: null);
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            "#nullable enable\npublic static class App { public static int Run() => Till.Take(new Cash(default)); }",
            [library], InboundBoundaryCrossingTests.EnforceOpts, extraGenerators: null, new InboundBoundaryAnalyzer()).ConfigureAwait(true);
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }
}
