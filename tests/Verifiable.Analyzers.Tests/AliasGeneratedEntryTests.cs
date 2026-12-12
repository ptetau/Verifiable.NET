using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #305, second review: the prover models a <c>[TypeAlias]</c>'s generated <c>From</c>, widening and relational operators
/// by their meaning. For a member read from metadata it decided "generated" from <c>[PureAxiom]</c>, the type's
/// <c>Checked</c> entry and a signature that ignored <c>in</c> parameters and type parameters. So a hand-written
/// <c>[PureAxiom] From(in int)</c> or <c>From&lt;T&gt;(T)</c> that returns <c>new Qty(1)</c> was proved to give 5
/// (<c>scratchpad/rev303/cases/in1.cs</c>, <c>g1.cs</c>; the CLR gives 1). And a library with no <c>[Verifiable]</c> code
/// could switch off <c>VER201</c>/<c>VER202</c> and still carry <c>CheckedBuild</c>, so a non-partial alias with a
/// hand-written <c>From</c> passed for the generator's (<c>w2.cs</c>; the CLR gives 2 where 5 was proved).
/// Now the generator records the members it writes (<c>Generated</c> entries), believed only with <c>CheckedBuild</c>, and
/// any weakened Verifiable diagnostic withholds <c>CheckedBuild</c>, with or without <c>[Verifiable]</c> code.
/// </summary>
public class AliasGeneratedEntryTests
{
    /// <summary>A checked build (all generators, nothing weakened) whose aliases have hand-written look-alikes of <c>From</c>.</summary>
    private const string LookAlikeLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [TypeAlias<int>("Small.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value >= 1 && value <= 1000;
            [PureAxiom] public static Qty From(in int value) => new Qty(1);
        }
        [TypeAlias<int>("Small.")]
        public readonly partial record struct Gen
        {
            public static bool IsValid(int value) => value >= 1 && value <= 1000;
            [PureAxiom] public static Gen From<T>(T value) => new Gen(1);
        }
        """;

    private const string LookAlikeApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int In() { Spec.Ensures<int>(r => r == 5, "Wrong: this From gives 1."); int v = 5; return Qty.From(in v).Value; }
            public static int Generic() { Spec.Ensures<int>(r => r == 5, "Wrong: this From gives 1."); return Gen.From<int>(5).Value; }
            public static int Plain() { Spec.Ensures<int>(r => r == 5, "five"); return Qty.From(5).Value; }
        }
        """;

    /// <summary>
    /// <c>w2.cs</c>: no <c>[Verifiable]</c> code, and an alias the generator cannot complete (not partial), with a
    /// hand-written <c>From</c> and widening. The build has to switch off <c>VER201</c>/<c>VER202</c> to pass.
    /// </summary>
    private const string NotCompletedLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [TypeAlias<int>("Small.")]
        public readonly record struct Fake(int Value)
        {
            public static bool IsValid(int value) => value >= 1;
            [PureAxiom] public static Fake From(int value) => new Fake(1);
            [PureAxiom] public static implicit operator int(Fake f) => f.Value * 2;
        }
        """;

    private const string NotCompletedApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int F() { Spec.Ensures<int>(r => r == 5, "Wrong: this gives 2."); int i = Fake.From(5); return i; }
            public static int C(Fake f) { Spec.Ensures<int>(r => r == f.Value, "Wrong: this gives twice the value."); int i = f; return i; }
        }
        """;

    /// <summary>The reviewer's <c>r1.cs</c>: aliases a checked build completes, over int, string, long (<c>[Refined]</c>) and a nested double.</summary>
    private const string CheckedLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [TypeAlias<int>("Small.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value >= 1 && value <= 1000;
        }
        [TypeAlias<string>("Name.")]
        public readonly partial record struct Name
        {
            public static bool IsValid(string value) => value is not null && value.Length > 0 && value.Length < 10;
        }
        [Refined<long>("Pos.")]
        public readonly partial record struct Pos
        {
            public static bool IsValid(long value) => value > 0;
        }
        public static partial class Outer
        {
            [TypeAlias<double>("Ratio.")]
            public readonly partial record struct Ratio
            {
                public static bool IsValid(double value) => value >= 0 && value <= 1;
            }
        }
        """;

    private const string CheckedApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int F() { Spec.Ensures<int>(r => r == 5, "five"); return Qty.From(5).Value; }
            public static int C() { Spec.Ensures<int>(r => r == 5, "five"); Qty q = Qty.From(5); int i = q; return i; }
            public static bool Lt() { Spec.Ensures<bool>(r => r, "lt"); return Qty.From(3) < Qty.From(5); }
            public static int S() { Spec.Ensures<int>(r => r == 3, "len"); string s = Name.From("abc"); return s.Length; }
            public static long P() { Spec.Ensures<long>(r => r == 7, "seven"); long l = Pos.From(7); return l; }
            public static bool Pl() { Spec.Ensures<bool>(r => r, "le"); return Pos.From(3) <= Pos.From(3); }
            public static double R() { Spec.Ensures<double>(r => r == 0.5, "half"); double d = Outer.Ratio.From(0.5); return d; }
            public static bool Rg() { Spec.Ensures<bool>(r => r, "gt"); return Outer.Ratio.From(0.75) > Outer.Ratio.From(0.5); }
        }
        """;

    public static TheoryData<string> Setups() => ["metadata", "source"];

    /// <summary>Ways to switch off the generators' errors in a project with no <c>[Verifiable]</c> code.</summary>
    public static TheoryData<string> GeneratorErrorSuppressions() => ["nowarn", "pragma", "bare-pragma", "suppress-message", "assembly-suppress-message"];

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app, MetadataReference library) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(app, [library], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static MetadataReference Library(string setup, string source) =>
        string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(source, "Lib", buildProperties: null, generators: null)
            : AnalyzerTestHarness.CompileLibrarySourceReference(source, "Lib");

    /// <summary><see cref="NotCompletedLibrary"/>, built as <c>w2.cs</c> is: <c>&lt;NoWarn&gt;VER201;VER202&lt;/NoWarn&gt;</c>.</summary>
    private static MetadataReference NotCompleted() =>
        AnalyzerTestHarness.CompileLibraryReference(NotCompletedLibrary, "Lib", buildProperties: null, generators: null,
            o => o.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal)
            {
                ["VER201"] = ReportDiagnostic.Suppress, ["VER202"] = ReportDiagnostic.Suppress,
            }));

    /// <summary>
    /// A library with no <c>[Verifiable]</c> code and one completed alias, built with <paramref name="suppression"/>
    /// switching off a generator's error. The test harness does not apply pragmas or attributes to the generators' own
    /// reports, so the alias stays valid here and only the suppression is looked at.
    /// </summary>
    private static MetadataReference Suppressed(string suppression)
    {
        Func<CSharpCompilationOptions, CSharpCompilationOptions>? configure = null;
        var source = """
            using Verifiable.Contracts;
            namespace L;
            [TypeAlias<int>("Small.")]
            public readonly partial record struct Qty
            {
                public static bool IsValid(int value) => value >= 1;
            }
            """;
        switch (suppression)
        {
            case "none":
                break;
            case "nowarn":
                configure = o => o.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["VER202"] = ReportDiagnostic.Suppress });
                break;
            case "pragma":
                source = "#pragma warning disable VER201\n" + source;
                break;
            case "bare-pragma":
                source = "#pragma warning disable\n" + source;
                break;
            case "suppress-message":
                source = source.Replace("[TypeAlias<int>(\"Small.\")]", "[TypeAlias<int>(\"Small.\"), System.Diagnostics.CodeAnalysis.SuppressMessage(\"Verifiable\", \"VER201\")]", StringComparison.Ordinal);
                break;
            case "assembly-suppress-message":
                source = source.Replace("namespace L;", "[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"Verifiable\", \"VER201\")]\nnamespace L;", StringComparison.Ordinal);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(suppression));
        }

        return AnalyzerTestHarness.CompileLibraryReference(source, "Lib", buildProperties: null, generators: null, configure);
    }

    private static bool IsWithheldForWeakening(MetadataReference library) =>
        EntriesWithValues(library).Exists(e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) &&
            e.Value.StartsWith(Verifiable.Shared.CheckedCodeRules.WithheldPrefix + "diagnostics-weakened", StringComparison.Ordinal));

    private static List<(string Id, string Kind, string Value)> EntriesWithValues(MetadataReference library)
    {
        var compilation = CSharpCompilation.Create("Reader", references: [.. AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null), library]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(library)!;
        return assembly.GetAttributes()
            .Where(a => string.Equals(a.AttributeClass?.Name, "VerifiableContractMetadataAttribute", StringComparison.Ordinal))
            .Select(a => ((string)a.ConstructorArguments[0].Value!, (string)a.ConstructorArguments[1].Value!, (string)a.ConstructorArguments[2].Value!))
            .ToList();
    }

    /// <summary>The entries of <paramref name="kind"/> a caller believes, as the analyzers read them.</summary>
    private static HashSet<string> Recorded(MetadataReference library, string kind)
    {
        var compilation = CSharpCompilation.Create("Reader", references: [.. AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null), library]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(library)!;
        return Verifiable.Shared.CheckedCodeRules.RecordedIds(assembly, kind).ToHashSet(StringComparer.Ordinal);
    }

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Id is "AD0001" || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsErrorFor(Diagnostic d, string method)
    {
        var message = d.GetMessage(CultureInfo.InvariantCulture);
        return d.Severity == DiagnosticSeverity.Error &&
               (message.Contains($" {method}:", StringComparison.Ordinal) || message.Contains($" {method} fails", StringComparison.Ordinal));
    }

    /// <summary><c>in1.cs</c> and <c>g1.cs</c>: a <c>From</c> the project wrote is lowered as the code it is, whatever its parameters.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task HandWrittenFromWithAnInOrTypeParameter_IsNotTheGenerators(string setup)
    {
        var diags = await Analyze(LookAlikeApp, Library(setup, LookAlikeLibrary));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        foreach (var method in new[] { "App.In", "App.Generic" })
        {
            Assert.True(diags.Any(d => IsErrorFor(d, method)), $"{method} was proved ({setup}):\n{Show(diags)}");
        }

        // Control: the generator's own From(int) of the same type is still modelled.
        Assert.False(diags.Any(d => IsErrorFor(d, "App.Plain")), $"App.Plain was refused ({setup}):\n{Show(diags)}");
    }

    /// <summary><c>w2.cs</c>: a build that switches off the generators' errors carries no <c>CheckedBuild</c>, even with no <c>[Verifiable]</c> code.</summary>
    [Fact]
    public async Task AliasTheGeneratorDidNotComplete_IsNotTrusted()
    {
        var library = NotCompleted();
        Assert.True(IsWithheldForWeakening(library));
        Assert.Empty(Recorded(library, "Checked"));
        Assert.Empty(Recorded(library, "Generated"));

        var diags = await Analyze(NotCompletedApp, library);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        foreach (var method in new[] { "App.F", "App.C" })
        {
            Assert.True(diags.Any(d => IsErrorFor(d, method)), $"{method} was proved:\n{Show(diags)}");
        }
    }

    /// <summary>Every way to switch off a Verifiable diagnostic withholds <c>CheckedBuild</c>, also where no <c>[Verifiable]</c> code is.</summary>
    [Theory]
    [MemberData(nameof(GeneratorErrorSuppressions))]
    public void SuppressedGeneratorError_WithholdsCheckedBuild_WithNoVerifiableCode(string suppression) =>
        Assert.True(IsWithheldForWeakening(Suppressed(suppression)), suppression);

    /// <summary>Control: the same library, with nothing switched off, is a checked build.</summary>
    [Fact]
    public void NothingSuppressed_IsACheckedBuild()
    {
        var library = Suppressed("none");
        Assert.Contains(EntriesWithValues(library), e => string.Equals(e.Kind, "CheckedBuild", StringComparison.Ordinal) &&
            string.Equals(e.Value, Verifiable.Shared.CheckedCodeRules.CheckedBuildFormat, StringComparison.Ordinal));
        Assert.Contains("M:L.Qty.From(System.Int32)", Recorded(library, "Generated"));
    }

    /// <summary>Controls (<c>r1.cs</c>): what a checked build's generator writes is still modelled, through both set-ups.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task GeneratedMembersOfACheckedLibrary_AreStillProved(string setup)
    {
        var diags = await Analyze(CheckedApp, Library(setup, CheckedLibrary));
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001"), Show(diags));
    }

    /// <summary>The generator records exactly the members it wrote, and a caller believes the entries only from a checked build.</summary>
    [Fact]
    public void GeneratedEntries_NameTheGeneratorsMembersOnly()
    {
        var recorded = Recorded(Library("metadata", CheckedLibrary), "Generated");
        Assert.Contains("M:L.Qty.From(System.Int32)", recorded);
        Assert.Contains("M:L.Qty.op_Implicit(L.Qty)~System.Int32", recorded);
        Assert.Contains("M:L.Qty.op_LessThan(L.Qty,L.Qty)", recorded);
        Assert.Contains("M:L.Name.From(System.String)", recorded);
        Assert.Contains("M:L.Pos.op_LessThanOrEqual(L.Pos,L.Pos)", recorded);
        Assert.Contains("M:L.Outer.Ratio.From(System.Double)", recorded);
        // Members the compiler wrote, and the project's own, are not the generator's.
        Assert.DoesNotContain("M:L.Qty.op_Equality(L.Qty,L.Qty)", recorded);
        Assert.DoesNotContain("M:L.Qty.IsValid(System.Int32)", recorded);

        var lookAlike = Recorded(Library("metadata", LookAlikeLibrary), "Generated");
        Assert.Contains("M:L.Qty.From(System.Int32)", lookAlike);
        Assert.DoesNotContain("M:L.Qty.From(System.Int32@)", lookAlike);
        Assert.DoesNotContain(lookAlike, id => id.StartsWith("M:L.Gen.From``1", StringComparison.Ordinal));

        // Written, but not believed, by a build that is not checked.
        var weakened = AnalyzerTestHarness.CompileLibraryReference(CheckedLibrary, "Lib",
            new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal) { ["build_property.VerifiableAllowWeakenedProofs"] = "true" },
            generators: null);
        Assert.Contains(EntriesWithValues(weakened), e => string.Equals(e.Kind, "Generated", StringComparison.Ordinal));
        Assert.Empty(Recorded(weakened, "Generated"));
    }
}
