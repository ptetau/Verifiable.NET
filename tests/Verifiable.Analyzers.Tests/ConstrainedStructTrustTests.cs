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
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #318 (#332): a <c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c> attribute only adds requirements; it skips none.
/// <c>StructuralModel</c> used to compare such a struct as its <c>Value</c> before it looked at a hand-written
/// <c>operator ==</c>, at the fields of a type of another assembly or at its static initialization, so a tuple
/// <c>(a, 1) == (b, 1)</c> on a struct of an assembly built without Verifiable's generators was proved while its
/// <c>==</c> threw, and <c>a.Equals(b)</c> was proved from <c>a.Value == b.Value</c> while a hidden field told them
/// apart. Each refusal below comes with its CLR witness: the program really misbehaves.
/// </summary>
public class ConstrainedStructTrustTests
{
    /// <summary>Built as the issue's <c>Third</c> is: no Verifiable generator or analyzer ran on it.</summary>
    private const string Third = """
        using Verifiable.Contracts;
        namespace T;

        [TypeAlias<int>("anything")]
        public readonly struct Fake
        {
            public int Value { get; }
            public Fake(int v) => Value = v;
            public static bool operator ==(Fake a, Fake b) => 100 / a.Value == b.Value;
            public static bool operator !=(Fake a, Fake b) => !(a == b);
            public override bool Equals(object? o) => o is Fake f && f.Value == Value;
            public override int GetHashCode() => Value;
        }

        [TypeAlias<int>("anything")]
        public readonly record struct Hidden(int Value)
        {
            private readonly int _hidden;
            public Hidden(int v, int h) : this(v) => _hidden = h;
        }

        [TypeAlias<int>("anything")]
        public readonly record struct Boom(int Value)
        {
            static Boom() { throw new System.InvalidOperationException("static initialization"); }
        }
        """;

    private const string App = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static bool TupleEq(Fake a, Fake b)
            {
                Spec.Ensures<bool>(r => r == (a.Value == b.Value), "structural");
                return (a, 1) == (b, 1);
            }

            public static bool SameHidden(Hidden a, Hidden b)
            {
                Spec.Requires(a.Value == b.Value, "the same value");
                Spec.Ensures<bool>(r => r, "equal values are equal");
                return a.Equals(b);
            }

            public static bool BoomEq(Boom a, Boom b)
            {
                Spec.Ensures<bool>(r => r == (a.Value == b.Value), "structural");
                return a == b;
            }
        }
        """;

    public static TheoryData<string> Setups() => ["metadata", "source"];

    private static MetadataReference ThirdReference(string setup) =>
        string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(Third, "Third", buildProperties: null, generators: [])
            : AnalyzerTestHarness.CompileLibrarySourceReference(Third, "Third", buildProperties: null, generators: []);

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app, MetadataReference library) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(app, [library], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    /// <summary>Whether an error is reported inside the method <paramref name="name"/> of the app.</summary>
    private static bool RefusedIn(ImmutableArray<Diagnostic> diags, string name)
    {
        var tree = CSharpSyntaxTree.ParseText(App);
        var method = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
            .First(m => m.Identifier.ValueText == name);
        var lines = tree.GetLineSpan(method.Span);
        bool Inside(Location location)
        {
            if (location.SourceTree is not { FilePath: "TestInput.cs" })
            {
                return false;
            }

            var line = location.GetLineSpan().StartLinePosition.Line;
            return line >= lines.StartLinePosition.Line && line <= lines.EndLinePosition.Line;
        }

        return diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("VER", StringComparison.Ordinal) && Inside(d.Location));
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task UncheckedConstrainedStructs_AreNotComparedAsTheirValue(string setup)
    {
        var diags = await Analyze(App, ThirdReference(setup));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        foreach (var method in new[] { "TupleEq", "SameHidden", "BoomEq" })
        {
            Assert.True(RefusedIn(diags, method), $"P.{method} was not refused ({setup}):\n{Show(diags)}");
        }
    }

    /// <summary>The CLR witnesses: each of the three methods breaks its postcondition, or throws.</summary>
    [Fact]
    public void Witnesses_TheProgramsReallyMisbehave()
    {
        var third = Emit(AnalyzerTestHarness.LibraryCompilation(Third, "Third", buildProperties: null, generators: [], extraReferences: null));
        var app = Emit(CSharpCompilation.Create(
            "App", [CSharpSyntaxTree.ParseText(App, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences([MetadataReference.CreateFromImage(third)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)));

        var context = new AssemblyLoadContext("constrained-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var thirdAssembly = context.LoadFromStream(new MemoryStream(third));
        context.Resolving += (_, name) => Resolve(name, "Third", thirdAssembly);
        var p = context.LoadFromStream(new MemoryStream(app)).GetType("L.P")!;
        object Make(string type, params object[] args) => Activator.CreateInstance(thirdAssembly.GetType("T." + type)!, args)!;
        object? Run(string method, params object[] args)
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

        // `(a, 1) == (b, 1)` runs Fake's own ==, which divides by Value.
        Assert.IsType<DivideByZeroException>(Run("TupleEq", Make("Fake", 0), Make("Fake", 0)));
        // Equal values, a hidden field that differs: Equals is false.
        Assert.False(Assert.IsType<bool>(Run("SameHidden", Make("Hidden", 1, 0), Make("Hidden", 1, 2))));
        // The record's == runs the static constructor first, which throws.
        Assert.IsType<TypeInitializationException>(Run("BoomEq", Activator.CreateInstance(thirdAssembly.GetType("T.Boom")!)!, Activator.CreateInstance(thirdAssembly.GetType("T.Boom")!)!));
    }

    /// <summary>Controls: the generator's alias of a checked build is still compared as its value, in a tuple, by == and by Equals.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CheckedGeneratedAlias_IsStillComparedAsItsValue(string setup)
    {
        const string library = """
            using Verifiable.Contracts;
            namespace T;
            [TypeAlias<int>("A quantity is positive.")]
            public readonly partial record struct Qty
            {
                public static bool IsValid(int value) => value > 0;
            }
            """;
        const string app = """
            using Verifiable.Contracts;
            using T;
            namespace L;
            [Verifiable]
            public static class P
            {
                public static bool TupleEq(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value == b.Value), "x"); return (a, 1) == (b, 1); }
                public static bool Eq(Qty a, Qty b) { Spec.Ensures<bool>(r => r == (a.Value == b.Value), "x"); return a == b; }
                public static bool Same(Qty a, Qty b) { Spec.Requires(a.Value == b.Value, "same"); Spec.Ensures<bool>(r => r, "x"); return a.Equals(b); }
                public static int Make() { Spec.Ensures<int>(r => r == 3, "x"); return new Qty(3).Value; }
            }
            """;
        var reference = string.Equals(setup, "metadata", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibraryReference(library, "QtyLib")
            : AnalyzerTestHarness.CompileLibrarySourceReference(library, "QtyLib");
        var diags = await Analyze(app, reference);
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER104"), Show(diags));
    }

    /// <summary>
    /// In this compilation too: a field the project adds to its part of an alias is compared by the compiler's Equals,
    /// so the alias is not compared as its value; an alias without one still is.
    /// </summary>
    [Fact]
    public async Task LocalAliasWithAStoredFieldOfItsOwn_IsNotComparedAsItsValue()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace L;
            [TypeAlias<int>("A quantity is positive.")]
            public readonly partial record struct Qty
            {
                public static bool IsValid(int value) => value > 0;
                private readonly int _tag;
                public Qty(int value, int tag) : this(value) => _tag = tag;
            }
            [TypeAlias<int>("A count is not negative.")]
            public readonly partial record struct Count
            {
                public static bool IsValid(int value) => value >= 0;
            }
            [Verifiable]
            public static class P
            {
                public static bool Same(Qty a, Qty b) { Spec.Requires(a.Value == b.Value, "same"); Spec.Ensures<bool>(r => r, "x"); return a == b; }
                public static bool SameCount(Count a, Count b) { Spec.Requires(a.Value == b.Value, "same"); Spec.Ensures<bool>(r => r, "x"); return a == b; }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("_tag", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("SameCount", StringComparison.Ordinal));
    }

    /// <summary>
    /// #332 review: in a record struct every instance initializer runs in the positional constructor, which only the
    /// template declares, so an initializer of the project's part ran inside <c>new Qty(0)</c> and <c>Qty.From(0)</c>, which
    /// were modelled by their meaning as template code (and recorded as the generator's for other assemblies).
    /// </summary>
    private const string InitializerLibrary = """
        using Verifiable.Contracts;
        namespace T;
        [TypeAlias<int>("not negative")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(int value) => value >= 0;
            private readonly int _inverse = 100 / Value;
        }
        """;

    private const string InitializerApp = """
        using Verifiable.Contracts;
        using T;
        namespace L;
        [Verifiable]
        public static class P
        {
            public static int Make()
            {
                Spec.Ensures<int>(r => r == 0, "zero");
                return new Qty(0).Value;
            }

            public static int Make3()
            {
                Spec.Ensures<int>(r => r == 0, "zero");
                return Qty.From(0).Value;
            }
        }
        """;

    public static TheoryData<string> LibrarySetups() => ["metadata", "source", "same compilation"];

    [Theory]
    [MemberData(nameof(LibrarySetups))]
    public Task InitializerOfTheProjectsPart_IsNotTemplateCode(string setup) => InitializerOfTheProjectsPart_IsRefused(setup, InitializerLibrary);

    private static async Task InitializerOfTheProjectsPart_IsRefused(string setup, string library)
    {
        var diags = setup switch
        {
            "metadata" => await Analyze(InitializerApp, AnalyzerTestHarness.CompileLibraryReference(library, "QLib")).ConfigureAwait(false),
            "source" => await Analyze(InitializerApp, AnalyzerTestHarness.CompileLibrarySourceReference(library, "QLib")).ConfigureAwait(false),
            _ => await AnalyzerTestHarness.AnalyzeAsync(library + "\n" + InitializerApp.Replace("using T;\n", "", StringComparison.Ordinal).Replace("namespace L;", "", StringComparison.Ordinal)
                    .Replace("using Verifiable.Contracts;\n", "", StringComparison.Ordinal),
                new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false),
        };
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        foreach (var method in new[] { "P.Make", "P.Make3" })
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method}:", StringComparison.Ordinal)),
                $"{method} was not refused ({setup}):\n{Show(diags)}");
        }
    }

    /// <summary>#415: the same for the initializer of the implementing part of a partial property, which its symbol does not hold.</summary>
    [Theory]
    [MemberData(nameof(LibrarySetups))]
    public Task InitializerOfAPartialPropertysImplementingPart_IsNotTemplateCode(string setup) =>
        InitializerOfTheProjectsPart_IsRefused(setup, InitializerLibrary.Replace(
            "private readonly int _inverse = 100 / Value;",
            "private partial int Inverse { get; }\n}\npublic readonly partial record struct Qty\n{\n    private partial int Inverse { get => field; } = 100 / Value;",
            StringComparison.Ordinal));

    /// <summary>The library's own build records nothing of the template as the generator's, and writes no [PureAxiom] on it.</summary>
    [Fact]
    public void InitializerOfTheProjectsPart_WithholdsGeneratedEntriesAndAxioms()
    {
        var library = AnalyzerTestHarness.LibraryCompilation(InitializerLibrary, "QLib", buildProperties: null, generators: null, extraReferences: null);
        var generated = library.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "VerifiableContractMetadataAttribute" && a.ConstructorArguments.Length >= 2 &&
                        a.ConstructorArguments[1].Value is "Generated" or "Equality")
            .Select(a => a.ConstructorArguments[0].Value as string)
            .ToList();
        Assert.DoesNotContain(generated, id => id is not null && id.Contains("T.Qty", StringComparison.Ordinal));
        var qty = library.GetTypeByMetadataName("T.Qty")!;
        Assert.DoesNotContain(qty.GetMembers().OfType<IMethodSymbol>(), m => m.GetAttributes().Any(a => a.AttributeClass?.Name == "PureAxiomAttribute"));
        Assert.False(VerifiableSymbolHelpers.IsGeneratedConstrainedMember(qty.GetMembers("From").OfType<IMethodSymbol>().First()));
        Assert.Contains("_inverse", VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(qty), StringComparison.Ordinal);
    }

    [Fact]
    public void InitializerOfTheProjectsPart_Witness()
    {
        var library = Emit(AnalyzerTestHarness.LibraryCompilation(InitializerLibrary, "QLib", buildProperties: null, generators: null, extraReferences: null));
        var p = Load(library, "QLib", InitializerApp);
        Assert.IsType<DivideByZeroException>(Invoke(p, "Make"));
        Assert.IsType<DivideByZeroException>(Invoke(p, "Make3"));
    }

    /// <summary>#332 review: the template's CompareTo and ToString run the underlying type's own, which is not .NET's here.</summary>
    private const string UserUnderlying = """
        using System;
        using Verifiable.Contracts;
        namespace L;
        public readonly record struct Inner(int X) : IComparable<Inner>
        {
            public int CompareTo(Inner o) => 100 / X;
            public override string ToString() => (100 / X).ToString();
        }
        [TypeAlias<Inner>("any")]
        public readonly partial record struct Qty
        {
            public static bool IsValid(Inner value) => true;
        }
        [Verifiable]
        public static class P
        {
            public static int Cmp(Qty a, Qty b)
            {
                Spec.Ensures<int>(r => r == r, "any");
                return a.CompareTo(b);
            }

            public static string Str(Qty a)
            {
                Spec.Ensures<string>(r => r == r, "any");
                return a.ToString();
            }
        }
        """;

    [Fact]
    public async Task TemplateOverAUserUnderlyingType_IsNotTrusted()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(UserUnderlying, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        foreach (var method in new[] { "P.Cmp", "P.Str" })
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method}:", StringComparison.Ordinal)),
                $"{method} was not refused:\n{Show(diags)}");
        }

        var compilation = AnalyzerTestHarness.LibraryCompilation(UserUnderlying, "Local", buildProperties: null, generators: null, extraReferences: null);
        var p = Load(Emit(compilation), null, null);
        object Q() => Activator.CreateInstance(p.Assembly.GetType("L.Qty")!, Activator.CreateInstance(p.Assembly.GetType("L.Inner")!, 0)!)!;
        Assert.IsType<DivideByZeroException>(Invoke(p, "Cmp", Q(), Q()));
        Assert.IsType<DivideByZeroException>(Invoke(p, "Str", Q()));
    }

    /// <summary>An Equality marker of an assembly that is not a checked build is not believed (#332), forged or not.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task EqualityMarkerOfAnUncheckedBuild_IsNotBelieved(string setup)
    {
        const string forged = """
            using Verifiable.Contracts;
            [assembly: VerifiableContractMetadata("T:T.Hidden", "Equality", "true", Field = "Value")]
            namespace T;
            [TypeAlias<int>("anything")]
            public readonly record struct Hidden(int Value)
            {
                private readonly int _hidden;
                public Hidden(int v, int h) : this(v) => _hidden = h;
            }
            """;
        var diags = await Analyze(App.Replace("TupleEq(Fake a, Fake b)", "TupleEq(Hidden a, Hidden b)", StringComparison.Ordinal)
                .Replace("BoomEq(Boom a, Boom b)", "BoomEq(Hidden a, Hidden b)", StringComparison.Ordinal),
            string.Equals(setup, "metadata", StringComparison.Ordinal)
                ? AnalyzerTestHarness.CompileLibraryReference(forged, "Third", buildProperties: null, generators: [])
                : AnalyzerTestHarness.CompileLibrarySourceReference(forged, "Third", buildProperties: null, generators: []));
        Assert.True(RefusedIn(diags, "SameHidden"), Show(diags));
    }

    /// <summary>The gatekeeper finds the == a tuple comparison runs on its nearest base type too, and names that type.</summary>
    [Fact]
    public async Task TupleEqualityOfADerivedType_ReportsTheBaseOperator()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace L;
            public class B
            {
                public readonly int X;
                public B(int x) { X = x; }
                public static bool operator ==(B? a, B? b) => 100 / a!.X == 1;
                public static bool operator !=(B? a, B? b) => !(a == b);
                public override bool Equals(object? o) => ReferenceEquals(this, o);
                public override int GetHashCode() => 0;
            }
            public sealed class D : B { public D(int x) : base(x) { } }
            [Verifiable]
            public static class P
            {
                public static bool TupleBase(D a, D b)
                {
                    Spec.Ensures<bool>(r => r == r, "any");
                    return (a, 1) == (b, 1);
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer());
        Assert.True(diags.Any(d => d.Id == "VER006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("B.op_Equality", StringComparison.Ordinal)), Show(diags));
    }

    private static Type Load(byte[] library, string? libraryName, string? app)
    {
        var context = new AssemblyLoadContext("constrained-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var loaded = context.LoadFromStream(new MemoryStream(library));
        if (app is null)
        {
            context.Resolving += (_, name) => name.Name == typeof(Spec).Assembly.GetName().Name ? typeof(Spec).Assembly : null;
            return loaded.GetType("L.P")!;
        }

        var appBytes = Emit(CSharpCompilation.Create(
            "App", [CSharpSyntaxTree.ParseText(app, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences([MetadataReference.CreateFromImage(library)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)));
        context.Resolving += (_, name) => Resolve(name, libraryName, loaded);
        return context.LoadFromStream(new MemoryStream(appBytes)).GetType("L.P")!;
    }

    /// <summary>The library under its name, and the contracts library, to a load context that asks for them.</summary>
    private static Assembly? Resolve(AssemblyName name, string? libraryName, Assembly library)
    {
        if (string.Equals(name.Name, libraryName, StringComparison.Ordinal))
        {
            return library;
        }

        return string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
    }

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
