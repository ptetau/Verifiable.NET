using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #152, item 4: contract metadata of another assembly must reach the caller or fail closed. A documentation ID
/// that resolves to another symbol (the caller's own type of the same name, or nothing, for a library referenced
/// under an extern alias) dropped the library's contracts; a static property's accessor precondition was not
/// exported at all; and a construction projection read <c>A = x++; B = x;</c> as <c>B == x</c>.
/// </summary>
public class CrossAssemblyMetadataTests
{
    private const string Library = """
        using Verifiable.Contracts;

        namespace Shared;

        [Verifiable]
        public static class Calc
        {
            public static int Inverse(int x)
            {
                Spec.Requires(x != 0, "x must not be zero.");
                Spec.Ensures<int>(r => r == 100 / x, "A hundredth part.");
                return 100 / x;
            }
        }

        [Verifiable]
        public static class Settings
        {
            private static readonly int Base = 4;

            public static int Rate
            {
                get
                {
                    Spec.Requires(Base > 10, "Only read once configured.");
                    return Base;
                }
            }
        }

        [Verifiable]
        public sealed class Bumped
        {
            public Bumped(int x)
            {
                A = x++;
                B = x;
            }

            public int A { get; }
            public int B { get; }
        }

        [Verifiable]
        public sealed class Assigned
        {
            public Assigned(int x)
            {
                A = (x = 5);
                B = x;
            }

            public int A { get; }
            public int B { get; }
        }

        [Verifiable]
        public sealed class Plain
        {
            public Plain(int x)
            {
                A = x;
                B = x + 1;
            }

            public int A { get; }
            public int B { get; }
        }
        """;

    private static MetadataReference? _library;

    private static MetadataReference Lib() =>
        _library ??= AnalyzerTestHarness.CompileLibraryReference(Library, "SharedLib");

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, null, null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> d) =>
        string.Join("\n", d.Where(x => x.Severity >= DiagnosticSeverity.Warning).Select(x => x.ToString()));

    private static void AssertNoCrash(ImmutableArray<Diagnostic> d) =>
        Assert.DoesNotContain(d, x => x.Id is "AD0001" or "VER104");

    private static bool Rejected(ImmutableArray<Diagnostic> d) => d.Any(x => x.Severity == DiagnosticSeverity.Error);

    private static string Caller(string body, string usings = "using Shared;") => $$"""
        {{usings}}
        using Verifiable.Contracts;

        namespace App;

        [Verifiable]
        public static class Caller
        {
        {{body}}
        }
        """;

    private const string CallsInverseWithZero = """
            public static int Use()
            {
                Spec.Ensures<int>(r => true, "Anything.");
                return SharedLib::Shared.Calc.Inverse(0);
            }
        """;

    [Fact]
    public async Task ALibraryUnderAnExternAlias_KeepsItsPreconditions()
    {
        var lib = Lib().WithAliases(["SharedLib"]);
        var d = await AnalyzeAsync("extern alias SharedLib;\n" + Caller(CallsInverseWithZero, usings: ""), lib);
        AssertNoCrash(d);
        Assert.True(d.Any(x => x.Id == "VER102" && x.GetMessage().Contains("x must not be zero.")), Show(d));
    }

    [Fact]
    public async Task ACallerTypeWithTheSameId_DoesNotHideTheLibraryContract()
    {
        var lib = Lib().WithAliases(["SharedLib"]);
        var source = $$"""
            extern alias SharedLib;
            using Verifiable.Contracts;

            namespace Shared
            {
                public static class Calc
                {
                    public static int Inverse(int x) => 0;
                }
            }

            namespace App
            {
                [Verifiable]
                public static class Caller
                {
                {{CallsInverseWithZero}}
                }
            }
            """;
        var d = await AnalyzeAsync(source, lib);
        AssertNoCrash(d);
        Assert.True(d.Any(x => x.Id == "VER102" && x.GetMessage().Contains("x must not be zero.")), Show(d));
    }

    [Fact]
    public async Task TwoLibrariesWithTheSameId_EachKeepsItsOwnContract()
    {
        // OtherLib declares Shared.Calc.Inverse too, with a weaker precondition; each call is held to its own library's.
        var other = AnalyzerTestHarness.CompileLibraryReference("""
            using Verifiable.Contracts;

            namespace Shared;

            [Verifiable]
            public static class Calc
            {
                public static int Inverse(int x)
                {
                    Spec.Requires(x != 1, "x must not be one.");
                    return x;
                }
            }
            """, "OtherLib");
        var lib = Lib().WithAliases(["SharedLib"]);
        var d = await AnalyzeAsync("extern alias SharedLib;\n" + Caller("""
                public static int Use()
                {
                    Spec.Ensures<int>(r => true, "Anything.");
                    return SharedLib::Shared.Calc.Inverse(0) + global::Shared.Calc.Inverse(1);
                }
            """, usings: ""), lib, other);
        AssertNoCrash(d);
        Assert.True(d.Any(x => x.Id == "VER102" && x.GetMessage().Contains("x must not be zero.")), Show(d));
        Assert.True(d.Any(x => x.Id == "VER102" && x.GetMessage().Contains("x must not be one.")), Show(d));
    }

    [Fact]
    public async Task ALibraryUnderAnExternAlias_KeepsItsPostconditions()
    {
        var lib = Lib().WithAliases(["SharedLib"]);
        var d = await AnalyzeAsync("extern alias SharedLib;\n" + Caller("""
                public static int Use()
                {
                    Spec.Ensures<int>(r => r == 25, "A quarter of a hundred.");
                    return SharedLib::Shared.Calc.Inverse(4);
                }
            """, usings: ""), lib);
        AssertNoCrash(d);
        Assert.False(Rejected(d), Show(d));
    }

    [Fact]
    public async Task AStaticPropertyAccessorPrecondition_IsRefusedAcrossAssemblies()
    {
        var d = await AnalyzeAsync(Caller("""
                public static int Use()
                {
                    Spec.Ensures<int>(r => r > 10, "A configured rate.");
                    return Settings.Rate;
                }
            """), Lib());
        AssertNoCrash(d);
        var refusal = Assert.Single(d, x => x.Id == "VER006" && x.GetMessage().Contains("Settings.Rate"));
        Assert.Contains("Only read once configured.", refusal.GetMessage());
    }

    [Theory]
    [InlineData("Bumped")]
    [InlineData("Assigned")]
    public async Task AConstructorWhoseRightHandSideChangesAParameter_IsNotAProjection(string type)
    {
        // Bumped(1) sets A = 1, B = 2 and Assigned(1) sets A = 5, B = 5: B is not the argument.
        var d = await AnalyzeAsync(Caller($$"""
                public static int Use(int x)
                {
                    Spec.Ensures<int>(r => r == x, "Wrongly claims B is the argument.");
                    return new {{type}}(x).B;
                }
            """), Lib());
        AssertNoCrash(d);
        Assert.True(d.Any(x => x.Id == "VER102"), Show(d));
    }

    [Fact]
    public async Task APlainConstructor_IsStillAProjection()
    {
        var d = await AnalyzeAsync(Caller("""
                public static int Use(int x)
                {
                    Spec.Requires(x < 1000, "Small.");
                    Spec.Ensures<int>(r => r == x + 1, "B is one more.");
                    return new Plain(x).B;
                }
            """), Lib());
        AssertNoCrash(d);
        Assert.False(Rejected(d), Show(d));
    }
}
