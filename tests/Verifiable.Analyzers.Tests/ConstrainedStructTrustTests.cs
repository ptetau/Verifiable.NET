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
        context.Resolving += (_, name) =>
            name.Name == "Third" ? thirdAssembly : name.Name == typeof(Spec).Assembly.GetName().Name ? typeof(Spec).Assembly : null;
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

    private static byte[] Emit(Compilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return pe.ToArray();
    }
}
