using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The third review of #339 (#343, #348): more false proofs where generated code was trusted for more than it does, each
/// with its CLR witness, and the controls that still prove.
/// <list type="bullet">
/// <item>#343: the template's <c>ToString(format)</c> overloads, and its <c>ToString()</c> over a date or time type, may
/// throw where a direct call is refused.</item>
/// <item>#348.1: an alias's <c>==</c> over <see langword="double"/> is its record <c>Equals</c>, where NaN equals NaN.</item>
/// <item>#348.2: a record with a field another source generator added, which the metadata generator did not see.</item>
/// <item>#348.3: an alias nested in an alias is not refused for the wrapper the inner template writes.</item>
/// <item>#348.4: a type marker marked <c>NotExported</c> conflicts with the others.</item>
/// </list>
/// </summary>
public partial class ConstrainedTemplateReviewTests
{
    // ----- #343: the template's ToString overloads ------------------------------------------------------------------------

    private const string FormatLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<int>("any")]
        public readonly partial record struct QI
        {
            public static bool IsValid(int value) => true;
        }
        """;

    private const string FormatApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static string F(QI q)
            {
                Spec.Ensures<string>(r => r == r, "any");
                return q.ToString("Z");
            }

            public static string G(QI q)
            {
                Spec.Ensures<string>(r => r == r, "any");
                return q.ToString("Z", null);
            }
        }
        """;

    /// <summary>
    /// <c>ToString("Z")</c> of an <see langword="int"/> alias passes the format on to <c>int.ToString</c>, which throws
    /// <c>FormatException</c>; a direct <c>int.ToString("Z")</c> is refused. The overloads are not the generator's trusted
    /// template, in one compilation and from a library (no <c>Generated</c> entry).
    /// </summary>
    [Theory]
    [InlineData("same")]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task FormatOverloadsOfTheTemplate_AreNotTrusted(string setup)
    {
        var diags = await AnalyzeAppAsync(FormatLibrary, FormatApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(Refused(diags, "P.F"), Show(diags));
        Assert.True(Refused(diags, "P.G"), Show(diags));

        var library = AnalyzerTestHarness.LibraryCompilation(FormatLibrary, "FormatLib", buildProperties: null, generators: null, extraReferences: null);
        var generated = GeneratedIds(library);
        Assert.Contains(generated, id => string.Equals(id, "M:T.QI.From(System.Int32)", StringComparison.Ordinal));
        Assert.DoesNotContain(generated, id => id.StartsWith("M:T.QI.ToString", StringComparison.Ordinal));
    }

    [Fact]
    public void FormatOverloadsOfTheTemplate_Witness()
    {
        var library = Emit(AnalyzerTestHarness.LibraryCompilation(FormatLibrary, "FormatLib", buildProperties: null, generators: null, extraReferences: null));
        var p = Load(library, "FormatLib", FormatApp);
        var qi = Activator.CreateInstance(LoadedType(p, "T.QI"), 7)!;
        Assert.IsType<FormatException>(Invoke(p, "F", qi));
        Assert.IsType<FormatException>(Invoke(p, "G", qi));
    }

    private static string ToStringLibrary(string underlying) => $$"""
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<{{underlying}}>("any")]
        public readonly partial record struct A
        {
            public static bool IsValid({{underlying}} value) => true;
        }
        """;

    private const string ToStringApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static string S(A a)
            {
                Spec.Ensures<string>(r => r == r, "any");
                return a.ToString();
            }

            public static string C(A a)
            {
                Spec.Ensures<string>(r => r == r, "any");
                return "[" + a + "]";
            }
        }
        """;

    /// <summary>
    /// The parameterless <c>ToString()</c> of a date or time alias formats by the current culture, whose patterns can make
    /// it throw; a direct <c>DateTime.ToString()</c> is refused. So are a number's, which is culture-dependent too. The
    /// template's <c>ToString()</c> is trusted only where the underlying one is modelled as total.
    /// </summary>
    [Theory]
    [InlineData("System.DateTime", "same")]
    [InlineData("System.DateTime", "metadata")]
    [InlineData("System.DateTimeOffset", "same")]
    [InlineData("System.DateOnly", "same")]
    [InlineData("System.DateOnly", "source")]
    [InlineData("System.TimeOnly", "same")]
    [InlineData("int", "same")]
    [InlineData("double", "metadata")]
    public async Task CultureDependentToStringOfTheTemplate_IsNotTrusted(string underlying, string setup)
    {
        var diags = await AnalyzeAppAsync(ToStringLibrary(underlying), ToStringApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(Refused(diags, "P.S"), Show(diags));
        Assert.True(ToStringRefused(diags), Show(diags));
        Assert.DoesNotContain(GeneratedIds(AnalyzerTestHarness.LibraryCompilation(ToStringLibrary(underlying), "ToStringLib", buildProperties: null, generators: null, extraReferences: null)),
            id => id.StartsWith("M:T.A.ToString", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("System.DateTime")]
    [InlineData("System.DateTimeOffset")]
    [InlineData("System.DateOnly")]
    [InlineData("System.TimeOnly")]
    public void CultureDependentToStringOfTheTemplate_Witness(string underlying)
    {
        var library = Emit(AnalyzerTestHarness.LibraryCompilation(ToStringLibrary(underlying), "ToStringLib", buildProperties: null, generators: null, extraReferences: null));
        var p = Load(library, "ToStringLib", ToStringApp);
        var value = underlying switch
        {
            "System.DateTime" => (object)new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            "System.DateTimeOffset" => new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            "System.DateOnly" => new DateOnly(2026, 1, 2),
            _ => new TimeOnly(3, 4, 5),
        };
        var alias = Activator.CreateInstance(LoadedType(p, "T.A"), value)!;
        Assert.IsType<FormatException>(InCulture(BrokenPatterns(), () => Invoke(p, "S", alias)));
        Assert.IsType<FormatException>(InCulture(BrokenPatterns(), () => Invoke(p, "C", alias)));
    }

    /// <summary>Control: where the underlying <c>ToString()</c> is modelled as total, or the alias is a string's, the template's is still trusted.</summary>
    [Theory]
    [InlineData("bool", "same")]
    [InlineData("char", "same")]
    [InlineData("string", "same")]
    [InlineData("System.Guid", "metadata")]
    [InlineData("System.TimeSpan", "same")]
    [InlineData("System.TimeSpan", "metadata")]
    public async Task TotalToStringOfTheTemplate_IsTrusted(string underlying, string setup)
    {
        var diags = await AnalyzeAppAsync(ToStringLibrary(underlying), ToStringApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.False(ErrorIn(diags, "P.S"), Show(diags));
        // The concatenation is still refused, for the length of its result, which nothing bounds: not for the ToString it runs.
        Assert.False(ToStringRefused(diags), Show(diags));
        Assert.Contains(GeneratedIds(AnalyzerTestHarness.LibraryCompilation(ToStringLibrary(underlying), "ToStringLib", buildProperties: null, generators: null, extraReferences: null)), id => string.Equals(id, "M:T.A.ToString", StringComparison.Ordinal));
    }

    // ----- #348.1: == of an alias over double ------------------------------------------------------------------------------

    private const string FloatLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<double>("any")]
        public readonly partial record struct QD
        {
            public static bool IsValid(double value) => true;
        }
        [TypeAlias<float>("any")]
        public readonly partial record struct QF
        {
            public static bool IsValid(float value) => true;
        }
        """;

    private const string FloatApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int Div(QD a)
            {
                Spec.Requires(double.IsNaN(a.Value), "NaN");
                var zero = 0;
                if (a == a)
                {
                    return 1 / zero;
                }

                return 1;
            }

            public static int DivF(QF a)
            {
                Spec.Requires(float.IsNaN(a.Value), "NaN");
                var zero = 0;
                if (a != a)
                {
                    return 1;
                }

                return 1 / zero;
            }

            public static bool Reflexive(QD a)
            {
                Spec.Ensures<bool>(r => r, "a record struct's Equals is reflexive, NaN included");
                return a == a;
            }

            public static bool Zeros(QD a, QD b)
            {
                Spec.Requires(a.Value == 0.0 && b.Value == 0.0, "both zero, of either sign");
                Spec.Ensures<bool>(r => r, "0.0 and -0.0 are equal");
                return a == b;
            }
        }
        """;

    /// <summary>
    /// The alias's <c>==</c> is the compiler's record <c>==</c>, which compares <c>Value</c> with
    /// <c>EqualityComparer&lt;double&gt;.Default</c>: NaN equals NaN. Modelled as IEEE <c>==</c>, <c>Div</c> was proved.
    /// </summary>
    [Theory]
    [InlineData("same")]
    [InlineData("metadata")]
    public async Task AliasEqualityOverDouble_IsTheRecordsEquals(string setup)
    {
        var diags = await AnalyzeAppAsync(FloatLibrary, FloatApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(ErrorIn(diags, "P.Div"), Show(diags));
        Assert.True(ErrorIn(diags, "P.DivF"), Show(diags));
        Assert.False(ErrorIn(diags, "P.Reflexive"), Show(diags));
        Assert.False(ErrorIn(diags, "P.Zeros"), Show(diags));
    }

    [Fact]
    public void AliasEqualityOverDouble_Witness()
    {
        var p = Load(Emit(AnalyzerTestHarness.LibraryCompilation(FloatLibrary, "FloatLib", buildProperties: null, generators: null, extraReferences: null)), "FloatLib", FloatApp);
        var nan = Activator.CreateInstance(LoadedType(p, "T.QD"), double.NaN)!;
        Assert.IsType<DivideByZeroException>(Invoke(p, "Div", nan));
        Assert.IsType<DivideByZeroException>(Invoke(p, "DivF", Activator.CreateInstance(LoadedType(p, "T.QF"), float.NaN)!));
        Assert.True(Assert.IsType<bool>(Invoke(p, "Reflexive", nan)));
        Assert.True(Assert.IsType<bool>(Invoke(p, "Zeros", Activator.CreateInstance(LoadedType(p, "T.QD"), 0.0)!, Activator.CreateInstance(LoadedType(p, "T.QD"), -0.0)!)));
    }

    // ----- #348.2: a record with a part another generator added ------------------------------------------------------------

    private const string RecordPartsLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [Verifiable] public sealed partial record Sq(int Size);
        """;

    private const string RecordOtherParts = """
        namespace T;
        public sealed partial record Sq
        {
            private readonly int _h;
            public Sq(int size, int h) : this(size) => _h = h;
        }
        """;

    /// <summary>What another generator may add without shaping the state: a static partial method's body, a static field, a nested type.</summary>
    private const string RecordInertParts = """
        namespace T;
        public sealed partial record Sq
        {
            private static readonly int Zero = 0;
            private static int Twice(int x) => 2 * x + Zero;
            private sealed class Nested { public int N; }
        }
        """;

    private const string RecordPartsApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static bool Eq(Sq a, Sq b)
            {
                Spec.Requires(a is not null && b is not null && a.Size == b.Size, "the same size");
                Spec.Ensures<bool>(r => r, "equal sizes are equal");
                return a == b;
            }
        }
        """;

    /// <summary>
    /// The metadata generator sees only the project's part, so it writes <c>Equality Field=Size</c> and a positive
    /// <c>CheckedBuild</c>, while the compiler's <c>Equals</c> also compares the other generator's <c>_h</c>. The analyzer,
    /// which sees every part, fails the build (VER108).
    /// </summary>
    [Fact]
    public async Task RecordPartOfAnotherGenerator_FailsTheLibrarysBuild()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(RecordPartsLibrary, "RecordLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(RecordOtherParts)], extraReferences: null);
        Assert.Contains(GeneratedIds(library), id => string.Equals(id, "T:T.Sq", StringComparison.Ordinal));
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Single(diags, d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("for 'T.Sq' is not what the whole compilation gives (Equality entries)", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordPartOfAnotherGenerator_Witness()
    {
        var library = Emit(AnalyzerTestHarness.LibraryCompilation(RecordPartsLibrary, "RecordLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(RecordOtherParts)], extraReferences: null));
        var p = Load(library, "RecordLib", RecordPartsApp);
        var sq = LoadedType(p, "T.Sq");
        Assert.False(Assert.IsType<bool>(Invoke(p, "Eq", Activator.CreateInstance(sq, 1)!, Activator.CreateInstance(sq, 1, 2)!)));
    }

    /// <summary>
    /// The same holds for any type with <c>Construct</c> entries: another generator's instance initializer runs in every
    /// constructor the generator described, and a struct's <c>Equality</c> compares its fields.
    /// </summary>
    [Theory]
    [InlineData("[Verifiable] public sealed partial class Box { public int V { get; } public Box(int v) { V = v; } }",
        "public sealed partial class Box { public int W { get; } = 1; }", "Box")]
    [InlineData("[Verifiable] public readonly partial record struct Pair(int X, int Y);",
        "public readonly partial record struct Pair { private readonly int _z; }", "Pair")]
    public async Task TypeWithStateEntriesAndAPartOfAnotherGenerator_FailsTheLibrarysBuild(string declaration, string otherPart, string name)
    {
        var library = AnalyzerTestHarness.LibraryCompilation("using Verifiable.Contracts;\nnamespace T;\n" + declaration, "StateLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other("namespace T;\n" + otherPart)], extraReferences: null);
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Contains(diags, d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains($"for 'T.{name}", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("is not what the whole compilation gives", StringComparison.Ordinal));
    }

    /// <summary>
    /// Control: a part another generator adds with only static members and nested types shapes no state, so there is no
    /// VER108, and a caller compares the record by its fields.
    /// </summary>
    [Fact]
    public async Task RecordPartOfAnotherGeneratorThatShapesNoState_IsAccepted()
    {
        ISourceGenerator[] generators = [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(RecordInertParts)];
        var library = AnalyzerTestHarness.LibraryCompilation(RecordPartsLibrary, "RecordLib", buildProperties: null, generators, extraReferences: null);
        var own = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(own, d => d.Id is "VER108" or "AD0001");

        var reference = AnalyzerTestHarness.CompileLibraryReference(RecordPartsLibrary, "RecordLib", buildProperties: null, generators);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(RecordPartsApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(diags), Show(diags));
    }

    /// <summary>Control: without another generator, the entries are the ones the whole compilation gives, and there is no VER108.</summary>
    [Fact]
    public async Task TypesWithStateEntries_WithoutAnotherGenerator_AreAccepted()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace T;
            [Verifiable] public sealed partial record Sq(int Size);
            public sealed partial record Sq { public int Area => Size * Size; }
            [Verifiable] public sealed class Box { public int V { get; } public Box(int v) { V = v; } }
            [Verifiable] public readonly record struct Pair(int X, int Y);
            [TypeAlias<int>("any")]
            public readonly partial record struct Count
            {
                public static bool IsValid(int value) => value >= 0;
            }
            """;
        var library = AnalyzerTestHarness.LibraryCompilation(source, "StateLib", buildProperties: null, generators: null, extraReferences: null);
        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(diags, d => d.Id is "VER108" or "AD0001");
    }

    // ----- #348.2: another generator's output changes what a name or an overload binds to --------------------------------

    private const string BindingApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int Get()
            {
                Spec.Ensures<int>(r => r == 1, "one");
                return new Box(0).V;
            }
        }
        """;

    private const string SeedLibrary = """
        using Verifiable.Contracts;
        using static T.Cfg;
        namespace T;
        public static class Cfg { public const int Seed = 1; }
        [Verifiable] public readonly partial struct Box { public int V { get; } public Box(int v) { V = Seed; } }
        """;

    private const string QualifiedSeedLibrary = """
        using Verifiable.Contracts;
        namespace T;
        public static class Cfg { public const int Seed = 1; }
        [Verifiable] public readonly partial struct Box { public int V { get; } public Box(int v) { V = Cfg.Seed; } }
        """;

    private const string InitializerSeedLibrary = """
        using Verifiable.Contracts;
        using static T.Cfg;
        namespace T;
        public static class Cfg { public const int Seed = 1; }
        [Verifiable] public readonly partial struct Box { public int V { get; } = Seed; public Box(int v) { } }
        """;

    private const string BaseOverloadLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [Verifiable] public abstract partial record B { public int V { get; } protected B(long v) { V = 1; } }
        [Verifiable] public sealed record Box : B { public Box(int v) : base(0) { } }
        """;

    private const string NamespaceLibrary = """
        using Verifiable.Contracts;
        using Ext;
        namespace Ext
        {
            public static class Cfg { public const int Seed = 1; }
        }
        namespace T
        {
            [Verifiable] public readonly partial struct Box { public int V { get; } public Box(int v) { V = Cfg.Seed; } }
        }
        """;

    /// <summary>The six ways (#348 review) another generator's output changes what the project's code means without a field of its own.</summary>
    public static TheoryData<string, string, string> BindingCases => new()
    {
        { "const in the type", SeedLibrary, "namespace T;\npublic readonly partial struct Box { private const int Seed = 2; }" },
        { "static field in the type", SeedLibrary, "namespace T;\npublic readonly partial struct Box { private static readonly int Seed = 2; }" },
        { "nested type", QualifiedSeedLibrary, "namespace T;\npublic readonly partial struct Box { private static class Cfg { public const int Seed = 2; } }" },
        { "property initializer", InitializerSeedLibrary, "namespace T;\npublic readonly partial struct Box { private const int Seed = 2; }" },
        { "base constructor overload", BaseOverloadLibrary, "namespace T;\npublic abstract partial record B { protected B(int v) { V = 2; } }" },
        { "nearer namespace", NamespaceLibrary, "namespace T { public static class Cfg { public const int Seed = 2; } }" },
    };

    /// <summary>
    /// The metadata generator binds the project's code without the other generator's output, so it records that
    /// <c>new Box(0)</c> stores 1 in <c>V</c>; with that output the code binds to another constant, field, type or overload,
    /// and stores 2. A caller in another assembly would prove <c>Get() == 1</c>. The analyzer recomputes the entries on the
    /// whole compilation and fails the library's build (VER108).
    /// </summary>
    [Theory]
    [MemberData(nameof(BindingCases))]
    public async Task OutputThatChangesWhatTheCodeBindsTo_FailsTheLibrarysBuild(string name, string library, string otherPart)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(library, "BoxLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(otherPart)], extraReferences: null);
        var diags = await compilation.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.True(diags.Any(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("is not what the whole compilation gives", StringComparison.Ordinal)), name + ":\n" + Show(diags));
    }

    [Theory]
    [MemberData(nameof(BindingCases))]
    public void OutputThatChangesWhatTheCodeBindsTo_Witness(string name, string library, string otherPart)
    {
        var bytes = Emit(AnalyzerTestHarness.LibraryCompilation(library, "BoxLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(otherPart)], extraReferences: null));
        Assert.True(Invoke(Load(bytes, "BoxLib", BindingApp), "Get") is 2, name);
    }

    /// <summary>Control: without the other generator each library is accepted, and a caller proves <c>Get() == 1</c>, which holds.</summary>
    [Theory]
    [MemberData(nameof(BindingCases))]
    public async Task WithoutTheOtherGenerator_TheEntriesHold(string name, string library, string otherPart)
    {
        Assert.NotEmpty(otherPart);
        var own = await AnalyzerTestHarness.LibraryCompilation(library, "BoxLib", buildProperties: null, generators: null, extraReferences: null)
            .WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.False(own.Any(d => d.Id is "VER108" or "AD0001"), name + ":\n" + Show(own));

        var reference = AnalyzerTestHarness.CompileLibraryReference(library, "BoxLib", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators());
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(BindingApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(diags), name + ":\n" + Show(diags));
        var bytes = Emit(AnalyzerTestHarness.LibraryCompilation(library, "BoxLib", buildProperties: null, generators: null, extraReferences: null));
        Assert.True(Invoke(Load(bytes, "BoxLib", BindingApp), "Get") is 1, name);
    }

    // ----- #348.3: an alias nested in an alias -----------------------------------------------------------------------------

    private const string NestedAliases = """
        using Verifiable.Contracts;
        namespace L;
        [TypeAlias<int>("not negative")]
        public readonly partial record struct Outer
        {
            public static bool IsValid(int value) => value >= 0;

            [TypeAlias<int>("positive")]
            public readonly partial record struct Inner
            {
                public static bool IsValid(int value) => value > 0;
            }
        }
        [Verifiable]
        public static class P
        {
            public static int MakeOuter()
            {
                Spec.Ensures<int>(r => r == 3, "three");
                return Outer.From(3).Value;
            }

            public static int MakeInner()
            {
                Spec.Ensures<int>(r => r == 3, "three");
                return Outer.Inner.From(3).Value;
            }
        }
        """;

    /// <summary>
    /// The inner alias's template declares <c>Outer</c> too, as a wrapper with nothing but <c>Inner</c> in it. That is not a
    /// second template of <c>Outer</c>, nor a part its generator did not see: no VER108, and both templates are trusted.
    /// </summary>
    [Fact]
    public async Task AliasNestedInAnAlias_IsNotRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(NestedAliases, Analyzers());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER108");
        Assert.False(HasError(diags), Show(diags));

        var library = AnalyzerTestHarness.LibraryCompilation(NestedAliases, "Nested", buildProperties: null, generators: null, extraReferences: null);
        Assert.Contains(GeneratedIds(library), id => string.Equals(id, "M:L.Outer.From(System.Int32)", StringComparison.Ordinal));
        Assert.Contains(GeneratedIds(library), id => string.Equals(id, "M:L.Outer.Inner.From(System.Int32)", StringComparison.Ordinal));
        Assert.Null(VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(library.GetTypeByMetadataName("L.Outer")!));
    }

    /// <summary>The nested alias is no way around the parts check: another generator's part of the outer alias is still VER108.</summary>
    [Fact]
    public async Task AliasNestedInAnAlias_WithAPartOfAnotherGenerator_IsStillAnError()
    {
        const string other = """
            namespace L;
            public readonly partial record struct Outer
            {
                private readonly int _h;
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAndGeneratorsAsync(NestedAliases, null, [Other(other)], Analyzers());
        Assert.Contains(diags, d => d.Id == "VER108" && d.GetMessage(CultureInfo.InvariantCulture).Contains("'Outer' has a part the Verifiable generator did not see", StringComparison.Ordinal));
        Assert.True(Refused(diags, "P.MakeOuter"), Show(diags));
    }

    // ----- #348.4: a type marker marked NotExported ------------------------------------------------------------------------

    /// <summary>
    /// A marker the library marks <c>NotExported</c> says it could not describe the type that way: it conflicts with the
    /// generator's own, so the type has none. Before, it was dropped, and the other marker won.
    /// </summary>
    [Theory]
    [InlineData("Equality", "Size")]
    [InlineData("Copy", "X,Y")]
    [InlineData("Deconstruct", "X,Y")]
    public async Task NotExportedMarker_CountsAsAConflict(string kind, string fields)
    {
        var (library, app, type, refused) = kind switch
        {
            "Equality" => (RecordLibrary, EqualityApp, "T:L.Square", new[] { "App.Op", "App.Eq" }),
            "Copy" => (ShapeLibrary, ShapeApp, "T:L.Pt", new[] { "App.With" }),
            _ => (ShapeLibrary, ShapeApp, "T:L.Pt", new[] { "App.Split" }),
        };
        var marker = $$"""[assembly: Verifiable.Contracts.VerifiableContractMetadata("{{type}}", "{{kind}}", "true", Field = "{{fields}}", NotExported = "not described")]""";
        var reference = AnalyzerTestHarness.CompileLibraryReference(library, "MarkLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(marker)]);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(app, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        foreach (var method in refused)
        {
            Assert.True(Refused(diags, method), $"{method} was not refused:\n{Show(diags)}");
        }

        // Control: without the NotExported marker the generator's own is believed.
        var plain = AnalyzerTestHarness.CompileLibraryReference(library, "MarkLib", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators());
        var proved = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(app, [plain], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.False(HasError(proved), Show(proved));
    }

    private const string MarshalLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<System.DateTime>("after 2000")]
        public readonly partial record struct Stamp
        {
            public static bool IsValid(System.DateTime value) => value.Ticks > 630822816000000000;
        }
        """;

    private const string MarshalApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static bool V(System.DateTime d)
            {
                Spec.Ensures<bool>(r => r == r, "any");
                return Stamp.TryFrom(d).IsValid;
            }
        }
        """;

    /// <summary>
    /// The template's <c>TryFrom</c>/<c>TryMarshal</c> is trusted not to throw. Its failure message formats the value,
    /// and for a date that once used the current culture, whose patterns can make it throw (#343). It now formats with
    /// the invariant culture, so the trust holds whatever the current culture is.
    /// </summary>
    [Theory]
    [InlineData("same")]
    [InlineData("metadata")]
    public async Task TryFromOfADateAlias_IsTrusted(string setup)
    {
        var diags = await AnalyzeAppAsync(MarshalLibrary, MarshalApp, setup);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.False(ErrorIn(diags, "P.V"), Show(diags));
    }

    [Fact]
    public void TryFromOfADateAlias_DoesNotDependOnTheCulture()
    {
        var library = Emit(AnalyzerTestHarness.LibraryCompilation(MarshalLibrary, "MarshalLib", buildProperties: null, generators: null, extraReferences: null));
        var p = Load(library, "MarshalLib", MarshalApp);
        var early = new DateTime(1999, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        Assert.False(Assert.IsType<bool>(InCulture(BrokenPatterns(), () => Invoke(p, "V", early))));
        Assert.True(Assert.IsType<bool>(InCulture(BrokenPatterns(), () => Invoke(p, "V", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)))));
    }

    // ----- helpers ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Analyzes <paramref name="app"/> against <paramref name="library"/>: in one compilation (<c>same</c>), or as a
    /// metadata or source reference to the library's checked build.
    /// </summary>
    private static Task<System.Collections.Immutable.ImmutableArray<Diagnostic>> AnalyzeAppAsync(string library, string app, string setup)
    {
        if (string.Equals(setup, "same", StringComparison.Ordinal))
        {
            return AnalyzerTestHarness.AnalyzeAsync(SameCompilation(library, app), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        }

        IEnumerable<ISourceGenerator> generators = AnalyzerTestHarness.CreateLibraryGenerators();
        var reference = string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(library, "AppLib", buildProperties: null, generators)
            : AnalyzerTestHarness.CompileLibrarySourceReference(library, "AppLib", buildProperties: null, generators);
        return AnalyzerTestHarness.AnalyzeWithReferencesAsync(app, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
    }

    /// <summary>Whether an error (other than a missing Z3) names <paramref name="method"/>, and not a longer name that starts with it.</summary>
    private static bool ErrorIn(System.Collections.Immutable.ImmutableArray<Diagnostic> diags, string method) =>
        diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) &&
            System.Text.RegularExpressions.Regex.IsMatch(d.GetMessage(CultureInfo.InvariantCulture), System.Text.RegularExpressions.Regex.Escape(method) + @"\b",
                System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5)));

    /// <summary>Whether an error refuses the <c>ToString()</c> an alias runs (a call, or one a string concatenation adds).</summary>
    private static bool ToStringRefused(System.Collections.Immutable.ImmutableArray<Diagnostic> diags) =>
        diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id is "VER006" or "VER101" &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ToString", StringComparison.Ordinal));

    /// <summary>A culture whose short date and time patterns are a lone quote, which opens a literal that never closes (FormatException).</summary>
    private static CultureInfo BrokenPatterns()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortDatePattern = "'";
        culture.DateTimeFormat.ShortTimePattern = "'";
        return culture;
    }

    private static object? InCulture(CultureInfo culture, Func<object?> run)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            return run();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }
}
