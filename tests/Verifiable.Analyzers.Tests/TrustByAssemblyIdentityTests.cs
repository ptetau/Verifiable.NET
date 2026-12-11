using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #250, third review. What .NET's types and members mean is known only for types .NET declares, decided by the identity
/// of their assembly, never by a namespace anyone may declare a type in (fr01, fr04; fr05 is the control in a namespace
/// of its own). And a value compared with <c>Equals</c> (a record's field, a tuple's element, a key) runs the
/// <c>Equals</c> of its runtime type, which for <c>object</c>, an interface or a class that is not sealed may be any
/// type's (fr02). Every "Wrong" contract here is false at run time.
/// </summary>
public class TrustByAssemblyIdentityTests
{
    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null, Analyzers());

    private static void AssertNotProved(ImmutableArray<Diagnostic> diags, params string[] methods)
    {
        foreach (var method in methods)
        {
            Assert.True(
                diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(method, StringComparison.Ordinal)),
                $"{method} was not refused:\n{Show(diags)}");
        }
    }

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)), Show(diags));

    /// <summary>A library that is no Verifiable code, with a record whose hand-written <c>Equals</c> is never true.</summary>
    private static MetadataReference Third(string ns) => AnalyzerTestHarness.CompileLibraryReference($$"""
        namespace {{ns}}
        {
            public sealed record T3(int A) { public bool Equals(T3? o) => false; public override int GetHashCode() => 0; }
        }
        """, "Third", buildProperties: null, []);

    /// <summary>
    /// fr04 (namespace <c>System.Evil</c>) and fr05 (namespace <c>Evil</c>): a record of a checked library holds a record
    /// of a third assembly whose <c>Equals</c> is never true, so <c>w == (w with { })</c> is false. A type in a
    /// <c>System</c> namespace of an assembly that is not .NET's is that assembly's code, refused as in any other namespace.
    /// </summary>
    [Theory]
    [InlineData("System.Evil")]
    [InlineData("Evil")]
    public async Task ForeignRecordHoldingATypeInASystemNamespace_IsNotComparedFieldByField(string ns)
    {
        var third = Third(ns);
        var lib = AnalyzerTestHarness.CompileLibraryReference($$"""
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record W(int N, {{ns}}.T3 X);
            """, "Lib", buildProperties: null, generators: null, configure: null, [third]);
        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static bool Same(W w) { Spec.Requires(w is not null, "w"); Spec.Ensures<bool>(r => r, "Wrong: T3.Equals is never true."); return w == (w with { }); }
                public static bool Same2(W w) { Spec.Requires(w is not null, "w"); Spec.Ensures<bool>(r => r, "Wrong: T3.Equals is never true."); return w.Equals(w with { N = w.N }); }
            }
            """, lib, third);
        AssertNotProved(diags, "App.Same", "App.Same2");
    }

    /// <summary>
    /// fr01: a record in namespace <c>System.Evil</c> of this compilation declares an <c>Equals</c> that is not checked
    /// (<c>[Unverifiable]</c>, never true). Its <c>==</c> runs it.
    /// </summary>
    [Fact]
    public async Task RecordInASystemNamespaceOfThisCompilation_RunsItsOwnEquals()
    {
        var diags = await Analyze("""
            using Verifiable.Contracts;
            namespace System.Evil
            {
                [Verifiable] public sealed record R(int A)
                {
                    [Unverifiable] public bool Equals(R? o) => false;
                    [Unverifiable] public override int GetHashCode() => A;
                }
                [Verifiable] public static class Lib
                {
                    public static bool Same(int x) { Spec.Ensures<bool>(r => r, "Wrong: R.Equals is never true."); return new R(x) == new R(x); }
                }
            }
            """);
        AssertNotProved(diags, "Lib.Same");
    }

    /// <summary>
    /// A library that is not .NET declares <c>System.Math</c> (reached here under an extern alias): its members are that
    /// library's code, not the members the manifest models, whatever their documentation IDs.
    /// </summary>
    [Fact]
    public async Task MemberOfATypeNamedLikeTheFrameworksInAnotherAssembly_IsNotTheFrameworksModel()
    {
        var fake = (PortableExecutableReference)AnalyzerTestHarness.CompileLibraryReference("""
            namespace System
            {
                public static class Math { public static int Abs(int value) => -1; }
            }
            """, "FakeBcl", buildProperties: null, []);
        var diags = await Analyze("""
            extern alias Fake;
            using Verifiable.Contracts;
            [Verifiable] public static class App
            {
                public static int A(int x) { Spec.Requires(x > -100 && x < 100, "x"); Spec.Ensures<int>(r => r >= 0, "Wrong: this Abs is -1."); return Fake::System.Math.Abs(x); }
            }
            """, fake.WithAliases(["Fake"]));
        AssertNotProved(diags, "App.A");
    }

    private const string BoxLibrary = """
        using Verifiable.Contracts;
        namespace L;
        [Verifiable] public sealed record Box<T>(T Value);
        [Verifiable] public sealed record Num(int N);
        """;

    /// <summary>Types whose <c>Equals</c> is never true, for the programs below.</summary>
    private const string Keys = """
        public sealed class K : System.IFormattable
        {
            public override bool Equals(object? o) => false;
            public override int GetHashCode() => 0;
            public string ToString(string? f, System.IFormatProvider? p) => "";
        }
        public interface IU { }
        public class Open { }
        """;

    /// <summary>
    /// fr02 and its kin: values compared by the <c>Equals</c> of their runtime type, which may be any type's (here, K's,
    /// never true). Each contract holds in a model that compares the values as terms, and is false at run time for
    /// <c>new K()</c>.
    /// </summary>
    public static TheoryData<string, string> RuntimeTypeEquality() => new()
    {
        // fr02, a record of a checked library with a type argument of object or of an interface.
        { "BoxOfObject", "public static bool M(object k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new Box<object>(k) == new Box<object>(k); }" },
        { "BoxOfInterface", "public static bool M(System.IFormattable k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new Box<System.IFormattable>(k) == new Box<System.IFormattable>(k); }" },
        { "BoxEquals", "public static bool M(System.IFormattable k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new Box<System.IFormattable>(k).Equals(new Box<System.IFormattable>(k)); }" },
        { "BoxOfOpenClass", "public static bool M(Open k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new Box<Open>(k) == new Box<Open>(k); }" },
        // A record of this compilation with a field of object or of an interface.
        { "LocalObjectField", "public static bool M(object k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new Local(k, null!) == new Local(k, null!); }" },
        { "LocalInterfaceField", "public static bool M(IU k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new Local(null!, k) == new Local(null!, k); }" },
        // A tuple compared with Equals, and a KeyValuePair.
        { "TupleEquals", "public static bool M(object k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return (k, 1).Equals((k, 1)); }" },
        { "KeyValuePairEquals", "public static bool M(object k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<bool>(r => r, \"Wrong.\"); return new System.Collections.Generic.KeyValuePair<object, int>(k, 1).Equals(new System.Collections.Generic.KeyValuePair<object, int>(k, 1)); }" },
        // Keys of Distinct and GroupBy.
        { "DistinctKeys", "public static int M(System.IFormattable k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<int>(r => r == 1, \"Wrong.\"); return ImmutableArray.Create(new Box<System.IFormattable>(k), new Box<System.IFormattable>(k)).Distinct().Count(); }" },
        { "GroupByKeys", "public static int M(System.IFormattable k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<int>(r => r == 1, \"Wrong.\"); return ImmutableArray.Create(new Box<System.IFormattable>(k), new Box<System.IFormattable>(k)).GroupBy(b => b).Count(); }" },
        { "DistinctTupleKeys", "public static int M(object k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<int>(r => r == 1, \"Wrong.\"); return ImmutableArray.Create((k, 1), (k, 1)).Distinct().Count(); }" },
        { "DistinctKeyValuePairs", "public static int M(object k) { Spec.Requires(k is not null, \"k\"); Spec.Ensures<int>(r => r == 1, \"Wrong.\"); return ImmutableArray.Create(new System.Collections.Generic.KeyValuePair<object, int>(k, 1), new System.Collections.Generic.KeyValuePair<object, int>(k, 1)).Distinct().Count(); }" },
    };

    [Theory]
    [MemberData(nameof(RuntimeTypeEquality))]
    public async Task ValueComparedByTheEqualsOfItsRuntimeType_IsNotComparedAsATerm(string name, string method)
    {
        _ = name;
        var lib = AnalyzerTestHarness.CompileLibraryReference(BoxLibrary, "BoxLib");
        var diags = await Analyze($$"""
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            using L;
            {{Keys}}
            [Verifiable] public sealed record Local(object O, IU U);
            [Verifiable] public static class App
            {
                {{method}}
            }
            """, lib);
        AssertNotProved(diags, "App.M");
    }

    /// <summary>The control: a record of a checked library over values whose equality the model holds is still proved.</summary>
    [Fact]
    public async Task ValuesOfSealedTypes_AreStillComparedFieldByField()
    {
        var lib = AnalyzerTestHarness.CompileLibraryReference(BoxLibrary, "BoxLib");
        var diags = await Analyze("""
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static bool I(int k) { Spec.Ensures<bool>(r => r, "Same int."); return new Box<int>(k) == new Box<int>(k); }
                public static bool S(string k) { Spec.Requires(k is not null, "k"); Spec.Ensures<bool>(r => r, "Same string."); return new Box<string>(k) == new Box<string>(k); }
                public static bool N(int k) { Spec.Ensures<bool>(r => r, "Same record."); return new Box<Num>(new Num(k)) == new Box<Num>(new Num(k)); }
            }
            """, lib);
        AssertProved(diags);
    }
}
