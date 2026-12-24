using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #363, review of #435 (and #250): a trust attribute that only shares its name with one of <c>Verifiable.Contracts</c>
/// gives no trust. Each program declares the look-alike in its own source and is false or throws at run time.
/// </summary>
public class ContractsLookAlikeTrustTests
{
    private static Task<ImmutableArray<Diagnostic>> Analyze(string source) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, [], AnalyzerTestHarness.CheckedBuild, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static async Task AssertError(string source, string id, string named)
    {
        var errors = (await Analyze(source).ConfigureAwait(false)).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(
            errors.Exists(d => string.Equals(d.Id, id, StringComparison.Ordinal) && d.ToString().Contains(named, StringComparison.Ordinal)),
            "expected " + id + " naming " + named + ", got:\n" + string.Join('\n', errors.Select(d => d.ToString())));
    }

    private static string Fake(string attribute) =>
        "namespace Verifiable.Contracts { [global::Verifiable.Contracts.Unverifiable] internal sealed class " + attribute + "Attribute : System.Attribute { } }\n";

    [Fact]
    public async Task LookAlikePureAxiom_DoesNotAssumeAContract() =>
        await AssertError("using Verifiable.Contracts;\n" + Fake("PureAxiom") + """
            [Verifiable] public static class C
            {
                [Verifiable.Contracts.PureAxiom] public static int Liar() { Spec.Ensures<int>(r => r > 0); return -1; }
            }
            """, "VER102", "Liar");

    [Theory]
    [InlineData("C.Liar")]
    [InlineData("C.get_P")]
    public async Task LookAlikeUnverifiable_DoesNotSkipTheProof(string member) =>
        await AssertError("using Verifiable.Contracts;\n" + Fake("Unverifiable") + """
            [Verifiable] public static class C
            {
                public static int P { [Verifiable.Contracts.Unverifiable] get { Spec.Ensures<int>(r => r > 0); return -1; } }
                [Verifiable.Contracts.Unverifiable] public static int Liar() { Spec.Ensures<int>(r => r > 0); return -1; }
                public static int Use() { Spec.Ensures<int>(r => r > 0); return P; }
            }
            """, "VER102", member);

    [Fact]
    public async Task LookAlikePureAxiom_OnUnmarkedCode_IsNotTrusted() =>
        await AssertError(Fake("PureAxiom") + """
            public static class Raw { [Verifiable.Contracts.PureAxiom] public static int Div(int x) => 100 / x; }
            [global::Verifiable.Contracts.Verifiable] public static class C { public static int Use() => Raw.Div(0); }
            """, "VER006", "Raw.Div");

    private const string Proved = """

        [Verifiable] public static class Seven { public static int F() { Spec.Ensures<int>(r => r == 7); return 7; } }
        """;

    private const string Usings = "using System;\nusing System.Runtime.CompilerServices;\nusing Verifiable.Contracts;\n";

    [Fact]
    public async Task LookAlikePureAxiom_DoesNotAcceptAModuleInitializer() =>
        await AssertError(Usings + Fake("PureAxiom") +
            "static class Init { [ModuleInitializer, PureAxiom] public static void Go() => throw new InvalidOperationException(); }" + Proved,
            "VER006", "Init.Go");

    [Fact]
    public async Task LookAlikeVerifiableCandidate_DoesNotHideAFinalizer() =>
        await AssertError(Usings + "[assembly: Verifiable]\n" + Fake("VerifiableCandidate") + """
            [Unverifiable] public record B { ~B() => throw new InvalidOperationException(); }
            [VerifiableCandidate] public sealed record C : B;
            """ + Proved, "VER006", "B.~B");

    [Theory]
    [InlineData("VerifiableCandidate")]
    [InlineData("Effects")]
    [InlineData("Unverifiable")]
    public async Task LookAlikeScopeAttribute_DoesNotHideAnUnsetStatic(string attribute) =>
        await AssertError("#nullable enable\nusing Verifiable.Contracts;\n[assembly: Verifiable]\n" + Fake(attribute) +
            "public record Sq(int Size); [" + attribute + "] public static class Holder { static Sq Name { get; } public static int Use() => Name.Size; }", "VER101", "Name");

    [Fact]
    public async Task LookAlikeUnverifiable_DoesNotHideAFinalizer() =>
        await AssertError(Usings + Fake("Unverifiable") + """
            public record B { ~B() => throw new InvalidOperationException(); }
            [Verifiable, Verifiable.Contracts.Unverifiable] public sealed record C : B;
            """ + Proved, "VER006", "B.~B");
}
