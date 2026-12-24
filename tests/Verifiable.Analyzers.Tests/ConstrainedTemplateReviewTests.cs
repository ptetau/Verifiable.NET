using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Verifiable.Generators;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The second review of #339 and #343: false proofs where the constrained struct template was trusted although code the
/// generator did not account for runs in it. Each comes with its CLR witness.
/// <list type="bullet">
/// <item>#339: another source generator's part of an alias, which the Verifiable generators never see.</item>
/// <item>#343.1: an underlying type the template is not built for (<c>ImmutableList&lt;int&gt;</c>, <c>Exception</c>).</item>
/// <item>#343.2: a <c>[PureAxiom]</c> <c>IsValid</c>, whose body nothing proves.</item>
/// <item>#343.3: type markers (<c>Equality</c>, <c>Copy</c>, <c>Deconstruct</c>) need a checked build, and two that disagree count as none.</item>
/// </list>
/// </summary>
public partial class ConstrainedTemplateReviewTests
{
    private static DiagnosticAnalyzer[] Analyzers() =>
        [new ContractMetadataAuthorAnalyzer(), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} {d.Location.SourceTree?.FilePath} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool Refused(ImmutableArray<Diagnostic> diags, string method) =>
        diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture) is var message &&
            (message.Contains($" {method}:", StringComparison.Ordinal) || message.Contains($"{method} was not checked", StringComparison.Ordinal)));

    private static bool HasError(ImmutableArray<Diagnostic> diags) =>
        diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal));

    /// <summary>
    /// A source generator of another vendor that adds a file of its own (not at a Verifiable path, no stamp), from its
    /// source output, which the other generators do not see (post-initialization output they would).
    /// </summary>
    private sealed class OtherGenerator(string hintName, string source) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(context.CompilationProvider, (ctx, _) => ctx.AddSource(hintName, source));
    }

    private static ISourceGenerator Other(string source) => new OtherGenerator("Other.g.cs", source).AsSourceGenerator();

    // ----- #339: a part another generator adds ------------------------------------------------------------------------

    private const string PartsLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<int>("not negative")]
        public readonly partial record struct Inv
        {
            public static bool IsValid(int value) => value >= 0;
        }
        [TypeAlias<int>("A quantity is positive.")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value > 0;
        }
        """;

    /// <summary>What the other generator adds: an initializer that runs in the template's constructor, and a stored field the compiler's Equals compares.</summary>
    private const string OtherParts = """
        namespace T;
        public readonly partial record struct Inv
        {
            private readonly int _inverse = 100 / Value;
        }
        public readonly partial record struct Qty
        {
            private readonly int _h;
            public Qty(int value, int h) : this(value) => _h = h;
        }
        """;

    private const string PartsApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int Make()
            {
                Spec.Ensures<int>(r => r == 0, "zero");
                return Inv.From(0).Value;
            }

            public static bool Eq(Qty a, Qty b)
            {
                Spec.Requires(a.Value == b.Value, "the same value");
                Spec.Ensures<bool>(r => r, "equal values are equal");
                return a == b;
            }
        }
        """;

    private static string SameCompilation(string library, string app) =>
        library + "\n" + app.ReplaceLineEndings("\n").Replace("using Verifiable.Contracts;\n", "", StringComparison.Ordinal)
            .Replace("using T;\n", "", StringComparison.Ordinal).Replace("namespace L;\n", "", StringComparison.Ordinal);

    /// <summary>In one compilation the analyzer sees the other generator's parts: VER108 on each type, and the template is not trusted.</summary>
    [Fact]
    public async Task PartOfAnotherGenerator_IsAnError_AndTheTemplateIsNotTrusted()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAndGeneratorsAsync(
            SameCompilation(PartsLibrary, PartsApp), null, [Other(OtherParts)], Analyzers());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        foreach (var type in new[] { "'Inv'", "'Qty'" })
        {
            Assert.True(diags.Any(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
                d.GetMessage(CultureInfo.InvariantCulture).Contains(type + " has a part the Verifiable generator did not see", StringComparison.Ordinal)), Show(diags));
        }

        Assert.True(Refused(diags, "P.Make"), Show(diags));
        Assert.True(Refused(diags, "P.Eq"), Show(diags));
    }

    /// <summary>Control: without the other generator there is no VER108, and both methods prove.</summary>
    [Fact]
    public async Task WithoutAnotherGenerator_TheAliasesProve()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(SameCompilation(PartsLibrary, PartsApp), Analyzers());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER108");
        Assert.False(HasError(diags), Show(diags));
    }

    /// <summary>
    /// The library's own build: its generators do not see the other part, so they write <c>[PureAxiom]</c>,
    /// <c>Generated</c> entries and <c>Equality Field=Value</c>, and a positive <c>CheckedBuild</c>. The analyzer, which
    /// sees every part, fails that build (VER108), so it is never shipped as checked.
    /// </summary>
    [Fact]
    public async Task PartOfAnotherGenerator_FailsTheLibrarysBuild()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(PartsLibrary, "PartsLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(OtherParts)], extraReferences: null);
        var entries = library.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "VerifiableContractMetadataAttribute" && a.ConstructorArguments.Length >= 3)
            .Select(a => (Id: a.ConstructorArguments[0].Value as string, Kind: a.ConstructorArguments[1].Value as string, Value: a.ConstructorArguments[2].Value as string))
            .ToList();
        Assert.Contains(entries, e => e is { Id: "PartsLib", Kind: "CheckedBuild" } && string.Equals(e.Value, Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp, StringComparison.Ordinal));
        Assert.Contains(entries, e => e is { Id: "T:T.Qty", Kind: "Equality" });

        var diags = await library.WithAnalyzers([new ContractMetadataAuthorAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Equal(2, diags.Count(d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
            d.GetMessage(CultureInfo.InvariantCulture).EndsWith("(#339)", StringComparison.Ordinal)));

        // The replay of the alias generator (#354) sees the parts too: it writes another template, and other entries, for each.
        foreach (var type in new[] { "T.Inv.", "T.Qty." })
        {
            Assert.Contains(diags, d => d.Id == "VER108" && d.Severity == DiagnosticSeverity.Error &&
                d.GetMessage(CultureInfo.InvariantCulture).Replace('\\', '/').Contains("/" + type, StringComparison.Ordinal) &&
                d.GetMessage(CultureInfo.InvariantCulture).Contains("Verifiable generator TypeAliasGenerator, but that generator writes it differently", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A caller of such a library (had it shipped) does not compare <c>Qty</c> as its <c>Value</c>: the <c>Equality</c>
    /// entry says <c>Value</c>, but the type has another instance field.
    /// </summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task EqualityEntry_IsCheckedAgainstTheAliassOwnFields(string setup)
    {
        IEnumerable<ISourceGenerator> generators = [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(OtherParts)];
        var reference = string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(PartsLibrary, "PartsLib", buildProperties: null, generators)
            : AnalyzerTestHarness.CompileLibrarySourceReference(PartsLibrary, "PartsLib", buildProperties: null, generators);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(PartsApp, [reference], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(Refused(diags, "P.Eq"), Show(diags));
    }

    [Fact]
    public void PartOfAnotherGenerator_Witness()
    {
        var library = Emit(AnalyzerTestHarness.LibraryCompilation(PartsLibrary, "PartsLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(OtherParts)], extraReferences: null));
        var p = Load(library, "PartsLib", PartsApp);
        Assert.IsType<DivideByZeroException>(Invoke(p, "Make"));
        // Equal values, and the other generator's field differs: == is false.
        var qty = LoadedType(p, "T.Qty");
        Assert.False(Assert.IsType<bool>(Invoke(p, "Eq", Activator.CreateInstance(qty, 1, 0)!, Activator.CreateInstance(qty, 1, 2)!)));
    }

    // ----- #343.1: an underlying type the template is not built for ------------------------------------------------------

    private const string NotBuiltFor = """
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        namespace L;
        [TypeAlias<ImmutableList<int>>("any")]
        public readonly partial record struct Bag
        {
            public static bool IsValid(ImmutableList<int> value) => true;
        }
        public sealed class Evil : Exception, IComparable
        {
            public static int Zero;
            public int CompareTo(object? other) => 100 / Zero;
            public override string ToString() => (100 / Zero).ToString();
        }
        [TypeAlias<Exception>("any")]
        public readonly partial record struct Err
        {
            public static bool IsValid(Exception value) => true;
        }
        [Verifiable]
        public static class P
        {
            public static int CmpBag(Bag a, Bag b)
            {
                Spec.Ensures<int>(r => r == r, "any");
                return a.CompareTo(b);
            }

            public static int CmpErr(Err a, Err b)
            {
                Spec.Ensures<int>(r => r == r, "any");
                return a.CompareTo(b);
            }

            public static string StrErr(Err a)
            {
                Spec.Ensures<string>(r => r == r, "any");
                return a.ToString();
            }
        }
        """;

    [Fact]
    public async Task UnderlyingTypeTheTemplateIsNotBuiltFor_IsNotTrusted()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(NotBuiltFor, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        foreach (var method in new[] { "P.CmpBag", "P.CmpErr", "P.StrErr" })
        {
            Assert.True(Refused(diags, method), $"{method} was not refused:\n{Show(diags)}");
        }

        var library = AnalyzerTestHarness.LibraryCompilation(NotBuiltFor, "Local", buildProperties: null, generators: null, extraReferences: null);
        foreach (var name in new[] { "L.Bag", "L.Err" })
        {
            var type = library.GetTypeByMetadataName(name)!;
            Assert.Contains("is not one the template is built for", VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(type), StringComparison.Ordinal);
            Assert.DoesNotContain(type.GetMembers().OfType<IMethodSymbol>(), m => m.GetAttributes().Any(a => a.AttributeClass?.Name == "PureAxiomAttribute"));
        }

        Assert.DoesNotContain(GeneratedIds(library), id => id.Contains("L.Bag", StringComparison.Ordinal) || id.Contains("L.Err", StringComparison.Ordinal));
    }

    [Fact]
    public void UnderlyingTypeTheTemplateIsNotBuiltFor_Witness()
    {
        var p = Load(Emit(AnalyzerTestHarness.LibraryCompilation(NotBuiltFor, "Local", buildProperties: null, generators: null, extraReferences: null)), null, null);
        object Bag(int item) => Activator.CreateInstance(LoadedType(p, "L.Bag"), ImmutableList<int>.Empty.Add(item))!;
        object Err() => Activator.CreateInstance(LoadedType(p, "L.Err"), Activator.CreateInstance(LoadedType(p, "L.Evil"))!)!;
        // Comparer<ImmutableList<int>>.Default: neither list is comparable.
        Assert.IsType<ArgumentException>(Invoke(p, "CmpBag", Bag(1), Bag(2)));
        // Comparer<Exception>.Default and ToString run Evil's own code.
        Assert.IsType<DivideByZeroException>(Invoke(p, "CmpErr", Err(), Err()));
        Assert.IsType<DivideByZeroException>(Invoke(p, "StrErr", Err()));
    }

    /// <summary>Control: the types the template is built for are still trusted.</summary>
    [Theory]
    [InlineData("int")]
    [InlineData("string")]
    [InlineData("System.Guid")]
    [InlineData("System.DateOnly")]
    [InlineData("bool")]
    public void UnderlyingTypeTheTemplateIsBuiltFor_IsTrusted(string underlying)
    {
        var source = $$"""
            using Verifiable.Contracts;
            namespace L;
            [TypeAlias<{{underlying}}>("any")]
            public readonly partial record struct A
            {
                public static bool IsValid({{underlying}} value) => true;
            }
            """;
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Local", buildProperties: null, generators: null, extraReferences: null);
        Assert.Null(VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(library.GetTypeByMetadataName("L.A")!));
        Assert.Contains(GeneratedIds(library), id => id.StartsWith("M:L.A.CompareTo", StringComparison.Ordinal));
    }

    // ----- #343.2: a [PureAxiom] IsValid ----------------------------------------------------------------------------------

    private const string AxiomIsValid = """
        using Verifiable.Contracts;
        namespace L;
        [TypeAlias<int>("any")]
        public readonly partial record struct Q
        {
            [PureAxiom]
            public static bool IsValid(int value) => 100 / value > 0;
        }
        [Verifiable]
        public static class P
        {
            public static bool Try(int v) => Q.TryFrom(v, out _);
        }
        """;

    [Fact]
    public async Task PureAxiomIsValid_IsNotProved()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(AxiomIsValid, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001");
        Assert.True(Refused(diags, "P.Try"), Show(diags));

        var library = AnalyzerTestHarness.LibraryCompilation(AxiomIsValid, "Local", buildProperties: null, generators: null, extraReferences: null);
        Assert.Contains("IsValid is not proved", VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(library.GetTypeByMetadataName("L.Q")!), StringComparison.Ordinal);
        Assert.DoesNotContain(GeneratedIds(library), id => id.Contains("L.Q", StringComparison.Ordinal));

        var p = Load(Emit(library), null, null);
        Assert.IsType<DivideByZeroException>(Invoke(p, "Try", 0));
    }

    // ----- #343.3: type markers ---------------------------------------------------------------------------------------

    private const string RecordLibrary = "using Verifiable.Contracts;\nnamespace L;\n[Verifiable] public sealed record Square(int Size);\n";

    private const string EqualityApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static bool Op(Square a, Square b) { Spec.Requires(a is not null && b is not null, "a"); Spec.Ensures<bool>(r => r == (a.Size == b.Size), "x"); return a == b; }
            public static bool Eq(Square a, Square b) { Spec.Requires(a is not null && b is not null, "a"); Spec.Ensures<bool>(r => r == (a.Size == b.Size), "x"); return a.Equals(b); }
        }
        """;

    /// <summary>
    /// A checked build with a second <c>Equality</c> marker for one type (from another generator, which the Verifiable
    /// generators do not see): when it disagrees, the type has none, and its equality is refused; when it agrees, it is
    /// believed.
    /// </summary>
    [Theory]
    [InlineData("Ghost,Size|Size", false)]
    [InlineData("Size|Ghost,Size", false)]
    [InlineData("Size", true)]
    public async Task TwoEqualityMarkersThatDisagree_CountAsNone(string otherFields, bool proved)
    {
        // The other markers come after the generator's own (Field = "Size"), so neither the first nor the last one wins.
        var second = string.Join('\n', otherFields.Split('|').Select(fields =>
            $$"""[assembly: Verifiable.Contracts.VerifiableContractMetadata("T:L.Square", "Equality", "true", Field = "{{fields}}")]"""));
        var library = AnalyzerTestHarness.CompileLibraryReference(RecordLibrary, "MarkLib", buildProperties: null,
            [.. AnalyzerTestHarness.CreateLibraryGenerators(), Other(second)]);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(EqualityApp, [library], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        if (proved)
        {
            Assert.False(HasError(diags), Show(diags));
        }
        else
        {
            Assert.True(Refused(diags, "App.Op") && Refused(diags, "App.Eq"), Show(diags));
            Assert.Contains(diags, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("its Equals is not known to compare exactly the fields visible here", StringComparison.Ordinal));
        }
    }

    private const string ShapeLibrary = "using Verifiable.Contracts;\nnamespace L;\n[Verifiable] public sealed record Pt(int X, int Y);\n";

    private const string ShapeApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class App
        {
            public static int With(Pt a) { Spec.Requires(a is not null, "a"); Spec.Ensures<int>(r => r == a.Y, "x"); return (a with { X = 3 }).Y; }
            public static int Split(Pt a) { Spec.Requires(a is not null, "a"); Spec.Ensures<int>(r => r == a.X, "x"); var (x, _) = a; return x; }
        }
        """;

    /// <summary>
    /// The <c>Copy</c> and <c>Deconstruct</c> markers grant trust (a <c>with</c> is modelled as a field-by-field copy, an
    /// out parameter as the stored property), so they too are believed only from a checked build.
    /// </summary>
    [Fact]
    public async Task CopyAndDeconstructMarkers_NeedACheckedBuild()
    {
        var unchecked_ = AnalyzerTestHarness.CompileLibraryReference(ShapeLibrary, "ShapeLib", buildProperties: null, AnalyzerTestHarness.CreateDefaultGenerators(null));
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(ShapeApp, [unchecked_], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.True(Refused(diags, "App.With"), Show(diags));
        Assert.True(Refused(diags, "App.Split"), Show(diags));
        Assert.Contains(diags, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("does not say that its copy constructor is the compiler's", StringComparison.Ordinal));
    }

    // ----- helpers ------------------------------------------------------------------------------------------------------

    private static List<string> GeneratedIds(Compilation library) =>
        library.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "VerifiableContractMetadataAttribute" && a.ConstructorArguments.Length >= 2 &&
                        a.ConstructorArguments[1].Value is "Generated" or "Equality")
            .Select(a => a.ConstructorArguments[0].Value as string ?? "")
            .ToList();

    private static Type LoadedType(Type p, string name) =>
        AssemblyLoadContext.GetLoadContext(p.Assembly)!.Assemblies.Select(a => a.GetType(name)).First(t => t is not null)!;

    private static Type Load(byte[] library, string? libraryName, string? app)
    {
        var context = new AssemblyLoadContext("constrained-review-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var loaded = context.LoadFromStream(new MemoryStream(library));
        if (app is null)
        {
            context.Resolving += (_, name) => Contracts(name);
            return loaded.GetType("L.P")!;
        }

        var appBytes = Emit(CSharpCompilation.Create(
            "App", [CSharpSyntaxTree.ParseText(app, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences([MetadataReference.CreateFromImage(library)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)));
        context.Resolving += (_, name) => string.Equals(name.Name, libraryName, StringComparison.Ordinal) ? loaded : Contracts(name);
        return context.LoadFromStream(new MemoryStream(appBytes)).GetType("L.P")!;
    }

    private static Assembly? Contracts(AssemblyName name) =>
        string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;

    private static object? Invoke(Type p, string method, params object[] args)
    {
        try
        {
            return p.GetMethod(method)!.Invoke(null, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return ex.InnerException;
        }
    }

    private static byte[] Emit(Compilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return pe.ToArray();
    }
}
