using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #411: a static virtual or static abstract member called through a type parameter runs the type argument's member, which
/// nothing has checked. It is refused, by the rule of an instance call on a value of a type parameter. Each program of
/// <see cref="Unsound"/> claims that <c>P.Use()</c> returns 7.
/// </summary>
public class StaticInterfaceDispatchTests
{
    private static string Program(string member, string implementer, string through, string use = "return G<S>();") => $$"""
        using Verifiable.Contracts;
        public interface I<T> where T : I<T>
        {
            {{member}}
        }
        {{implementer}}
        [Verifiable] public static class P
        {
            public static int G<T>() where T : struct, I<T> { Spec.Ensures<int>(r => r == 7, "g"); {{through}} }
            public static int Use() { Spec.Ensures<int>(r => r == 7, "u"); {{use}} }
        }
        """;

    private const string Virtual = """[Verifiable] static virtual int Seven() { Spec.Ensures<int>(r => r == 7, "s"); return 7; }""";
    private const string Abstract = "[Verifiable] static abstract int Seven();";

    public static TheoryData<string, string> Unsound => new()
    {
        { "virtual, lying override", Program(Virtual, "public readonly record struct S : I<S> { public static int Seven() => 0; }", "return T.Seven();") },
        {
            "abstract, throwing static constructor",
            Program(Abstract, "public struct S : I<S> { static S() { throw new System.InvalidOperationException(); } public static int Seven() => 7; }", "T.Seven(); return 7;")
        },
        { "abstract, throwing body", Program(Abstract, "public struct S : I<S> { public static int Seven() => throw new System.InvalidOperationException(); }", "T.Seven(); return 7;") },
        {
            "virtual operator",
            Program(
                """[Verifiable] static virtual int operator +(T a, T b) { Spec.Ensures<int>(r => r == 7, "s"); return 7; }""",
                "public struct S : I<S> { static int I<S>.operator +(S a, S b) => 0; }",
                "return default(T) + default(T);")
        },
        {
            "reabstracted",
            """
            using Verifiable.Contracts;
            public interface I<T> where T : I<T> { [Verifiable] static virtual int Seven() { Spec.Ensures<int>(r => r == 7, "s"); return 7; } }
            public interface J<T> : I<T> where T : J<T> { static abstract int I<T>.Seven(); }
            public struct S : J<S> { static int I<S>.Seven() => 0; }
            [Verifiable] public static class P
            {
                public static int G<T>() where T : J<T> { Spec.Ensures<int>(r => r == 7, "g"); return T.Seven(); }
                public static int Use() { Spec.Ensures<int>(r => r == 7, "u"); return G<S>(); }
            }
            """
        },
    };

    /// <summary>A compound assignment converts its target and its result back with operators that C# shows as no operation.</summary>
    private static string Compound(string assignment, string toInterface, string toNumber) => Program(
        """
        static abstract implicit operator T(int a);
            static abstract implicit operator int(T a);
        """,
        $$"""
        public struct S : I<S>
        {
            public static implicit operator S(int a) => {{toInterface}};
            public static implicit operator int(S a) => {{toNumber}};
        }
        """,
        $"var a = default(T); a {assignment}; return 7;");

    private const string Throws = "throw new System.InvalidOperationException()";

    public static TheoryData<string, string> Conversions => new()
    {
        { "+=, the conversion back throws", Compound("+= 1", Throws, "0") },
        { "+=, the conversion of the target throws", Compound("+= 1", "default", Throws) },
        { "<<=, the conversion back throws", Compound("<<= 1", Throws, "0") },
        { "<<=, the conversion of the target throws", Compound("<<= 1", "default", Throws) },
        { "++", Compound("++", Throws, "0") },
        { "--", Compound("--", "default", Throws) },
        { "unchecked, the conversion of the target throws", Concrete("a <<= 1;", "public static implicit operator int(U a) => " + Throws + ";", "[Verifiable] public static implicit operator U(int a) { return default; }") },
        { "unchecked, the conversion back throws", Concrete("a <<= 1;", "[Verifiable] public static implicit operator int(U a) { return 0; }", "public static implicit operator U(int a) => " + Throws + ";") },
        { "unchecked, ++", Concrete("a++;", "public static implicit operator int(U a) => 0;", "public static implicit operator U(int a) => " + Throws + ";") },
        { "checked, the precondition of the conversion of the target", Concrete("a <<= 1;", ThrowingIn, PlainOut) },
        { "checked, the precondition of the conversion back", Concrete("a <<= 1;", PlainIn, """[Verifiable] public static implicit operator U(int a) { Spec.Requires(a > 100, "p"); return new U(100 / a); }""") },
        { "checked, += whose value is ignored", Concrete("a += 1;", ThrowingIn, PlainOut) },
        { "checked, the precondition under ++", Concrete("a++;", ThrowingIn, PlainOut) },
        { "checked, the precondition under -- of a nullable", Concrete("U? n = a; n--;", ThrowingIn, PlainOut) },
        { "only the conversion of the target is user-defined, unchecked", OneSided("x += t;", "public static implicit operator T(X x) => " + Throws + ";", "[Verifiable] public static X operator +(T a, T b) { return new X(); }") },
        { "only the conversion of the target is user-defined, checked", OneSided("x += t;", """[Verifiable] public static implicit operator T(X x) { Spec.Requires(x is not null, "x"); Spec.Requires(x.Value > 0, "p"); return new T(100 / x.Value); }""", "[Verifiable] public static X operator +(T a, T b) { return new X(); }") },
        { "only the conversion back is user-defined, unchecked", OneSided("t += 1;", "public static implicit operator T(X x) => " + Throws + ";", "[Verifiable] public static X operator +(T a, int b) { return new X(); }") },
        { "only the conversion back is user-defined, checked", OneSided("t += 1;", """[Verifiable] public static implicit operator T(X x) { Spec.Requires(x is not null, "x"); Spec.Requires(x.Value > 0, "p"); return new T(100 / x.Value); }""", "[Verifiable] public static X operator +(T a, int b) { return new X(); }") },
    };

    /// <summary>A compound assignment with one user-defined conversion only, so each is looked at by itself.</summary>
    private static string OneSided(string statement, string conversion, string operation) => $$"""
        using Verifiable.Contracts;
        [Verifiable] public sealed record X
        {
            public int Value { get; init; }
        }
        public readonly struct T
        {
            public T(int v) { V = v; }
            public int V { get; }
            {{conversion}}
            {{operation}}
        }
        [Verifiable] public static class P
        {
            public static int G(X x, T t) { Spec.Requires(x is not null, "x"); Spec.Ensures<int>(r => r == 7, "g"); {{statement}} return 7; }
            public static int Use() { Spec.Ensures<int>(r => r == 7, "u"); return G(new X(), default); }
        }
        """;

    private const string ThrowingIn = """[Verifiable] public static implicit operator int(U a) { Spec.Requires(a.V > 0, "p"); return 100 / a.V; }""";
    private const string PlainIn = "[Verifiable] public static implicit operator int(U a) { return 0; }";
    private const string PlainOut = "[Verifiable] public static implicit operator U(int a) { return new U(a); }";

    private static string Concrete(string statement, string toNumber, string toType) => $$"""
        using Verifiable.Contracts;
        public readonly struct U
        {
            public U(int v) { V = v; }
            public int V { get; }
            {{toNumber}}
            {{toType}}
        }
        [Verifiable] public static class P
        {
            public static int G(U a) { Spec.Ensures<int>(r => r == 7, "g"); {{statement}} return 7; }
            public static int Use() { Spec.Ensures<int>(r => r == 7, "u"); return G(default); }
        }
        """;

    [Theory]
    [MemberData(nameof(Conversions))]
    public async Task AConversionNoOperationShows_IsNotProved(string name, string source)
    {
        var diags = await Analyze(source);
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        // VER103 is Z3 failing on an ill-sorted script, not a verdict: it must be a refusal.
        Assert.True(diags.Any(d => IsError(d) && d.Id is "VER006" or "VER101"), $"{name}\n{Show(diags)}");
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "VER103", StringComparison.Ordinal));
    }

    /// <summary>The CLR witnesses: each of these throws.</summary>
    [Theory]
    [MemberData(nameof(Conversions))]
    public void ConversionWitness(string name, string source) => Witness(name, source);

    [Theory]
    [MemberData(nameof(Unsound))]
    public async Task ACallWhoseCalleeNothingChecked_IsNotProved(string name, string source)
    {
        var diags = await Analyze(source);
        Assert.True(diags.Any(d => IsDispatchRefusal(d)), $"{name}\n{Show(diags)}");
    }

    /// <summary>Every shape of the call, each in a method of its own so that each must be refused by itself.</summary>
    private const string ShapeInterface = """
        using Verifiable.Contracts;
        namespace L;
        public interface I<T> where T : I<T>
        {
            [Verifiable] static virtual int V() { Spec.Ensures<int>(r => r == 7, "s"); return 7; }
            [Verifiable] static abstract int A();
            [PureAxiom] static abstract int X();
            static abstract int Plain();
            [Verifiable] static abstract string Text();
            static virtual int Prop { [PureAxiom] get => 7; }
            static abstract int Settable { [PureAxiom] get; [PureAxiom] set; }
            [PureAxiom] static abstract T operator +(T a, T b);
            [PureAxiom] static abstract T operator -(T a);
            [PureAxiom] static abstract T operator ++(T a);
            [PureAxiom] static abstract bool operator ==(T a, T b);
            [PureAxiom] static abstract bool operator !=(T a, T b);
            [PureAxiom] static abstract bool operator <(T a, T b);
            [PureAxiom] static abstract bool operator >(T a, T b);
            [PureAxiom] static abstract bool operator true(T a);
            [PureAxiom] static abstract bool operator false(T a);
            [PureAxiom] static abstract implicit operator int(T a);
            [PureAxiom] static abstract explicit operator long(T a);
            [PureAxiom] static abstract implicit operator T(int a);
        }
        public interface J<T> : I<T> where T : J<T>
        {
            static abstract int I<T>.V();
        }
        """;

    private static readonly (string Name, string Method)[] Shapes =
    [
        ("Virtual", "public static int Virtual<T>() where T : I<T> => T.V();"),
        ("Abstract", "public static int Abstract<T>() where T : I<T> => T.A();"),
        ("Axiom", "public static int Axiom<T>() where T : I<T> => T.X();"),
        ("Unmarked", "public static int Unmarked<T>() where T : I<T> => T.Plain();"),
        ("Text", "public static string Text<T>() where T : I<T> => T.Text();"),
        ("Getter", "public static int Getter<T>() where T : I<T> => T.Prop;"),
        ("Setter", "public static void Setter<T>() where T : I<T> { T.Settable = 1; }"),
        ("Plus", "public static void Plus<T>(T a) where T : struct, I<T> { var x = a + a; }"),
        ("CompoundPlus", "public static void CompoundPlus<T>(T a) where T : struct, I<T> { a += a; }"),
        ("Negate", "public static void Negate<T>(T a) where T : struct, I<T> { var x = -a; }"),
        ("Increment", "public static void Increment<T>(T a) where T : struct, I<T> { a++; }"),
        ("Equal", "public static bool Equal<T>(T a) where T : struct, I<T> => a == a;"),
        ("Less", "public static bool Less<T>(T a) where T : struct, I<T> => a < a;"),
        ("Truth", "public static int Truth<T>(T a) where T : struct, I<T> { if (a) { return 1; } return 0; }"),
        ("Implicit", "public static int Implicit<T>(T a) where T : struct, I<T> => a;"),
        ("Explicit", "public static long Explicit<T>(T a) where T : struct, I<T> => (long)a;"),
        ("Reabstracted", "public static int Reabstracted<T>() where T : J<T> => T.V();"),
        ("CompoundShift", "public static void CompoundShift<T>(T a) where T : struct, I<T> { a <<= 1; }"),
        ("CompoundXor", "public static void CompoundXor<T>(T a) where T : struct, I<T> { a ^= 1; }"),
        ("PassedOn", "public static int PassedOn<U>() where U : struct, I<U> => Inner<U>(); private static int Inner<W>() where W : I<W> => W.A();"),
        ("InSpecification", "public static int InSpecification<T>() where T : I<T> { Spec.Ensures<int>(r => r == T.Prop, \"p\"); return 7; }"),
    ];

    private static string ShapeApp => "using Verifiable.Contracts;\nusing L;\n[Verifiable] public static class P\n{\n" +
        string.Join('\n', Shapes.Select(s => "    " + s.Method)) + "\n}\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryShapeOfTheCall_IsRefused(bool acrossAssemblies)
    {
        var source = acrossAssemblies
            ? ShapeApp
            : ShapeApp + ShapeInterface.Replace("using Verifiable.Contracts;", "", StringComparison.Ordinal).Replace("namespace L;", "namespace L {", StringComparison.Ordinal) + "\n}\n";
        var diags = await Analyze(source, acrossAssemblies
            ? [AnalyzerTestHarness.CompileLibraryReference(ShapeInterface, "ShapeLib")]
            : []);
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        var lines = source.Split('\n');
        var proved = Shapes.Where(shape =>
        {
            var line = Array.FindIndex(lines, l => l.Contains(shape.Method, StringComparison.Ordinal));
            // A write of a static property is a mutation, which was already refused (VER001).
            return !diags.Any(d => d.Location.GetLineSpan().StartLinePosition.Line == line &&
                (IsDispatchRefusal(d) || string.Equals(shape.Name, "Setter", StringComparison.Ordinal) && string.Equals(d.Id, "VER001", StringComparison.Ordinal)));
        }).Select(s => s.Name).ToList();
        Assert.True(proved.Count == 0, $"Not refused: {string.Join(", ", proved)}\n{Show(diags)}");
    }

    /// <summary>
    /// What stays proved: an instance override on a receiver of a known type, a member of a named checked type, the interface's own static member with a body, an operator of a
    /// named checked type, and the members of .NET that the manifest models.
    /// </summary>
    private const string Named = """
        using System;
        using Verifiable.Contracts;
        public interface I<T> where T : I<T>
        {
            static abstract int A();
            [Verifiable] static virtual int V() { Spec.Ensures<int>(r => r == 7, "s"); return 7; }
            [Verifiable] static int Own() { Spec.Ensures<int>(r => r == 5, "o"); return 5; }
        }
        [Verifiable] public readonly record struct S : I<S>
        {
            public static int A() { Spec.Ensures<int>(r => r == 1, "a"); return 1; }
            public static int V() { Spec.Ensures<int>(r => r == 2, "v"); return 2; }
            public static int operator +(S a, S b) { Spec.Ensures<int>(r => r == 3, "p"); return 3; }
        }
        [Verifiable] public abstract record Shape
        {
            public abstract int Sides();
        }
        [Verifiable] public sealed record Triangle : Shape
        {
            public override int Sides() { Spec.Ensures<int>(r => r == 3, "three"); return 3; }
        }
        [Verifiable] public static class P
        {
            public static int Override() { Spec.Ensures<int>(r => r == 3, "three"); return new Triangle().Sides(); }
            public static int Abstract() { Spec.Ensures<int>(r => r == 1, "a"); return S.A(); }
            public static int Virtual() { Spec.Ensures<int>(r => r == 2, "v"); return S.V(); }
            public static int Interface() { Spec.Ensures<int>(r => r == 5, "o"); return I<S>.Own(); }
            public static int Numbers(byte b, char c, int i) { Spec.Requires(b < 100 && c > 'a' && c < 'x' && i > 0 && i < 100, "r"); Spec.Ensures<int>(r => r == 7, "n"); b++; c--; i++; i <<= 1; b += 1; return 7; }
            public static int Operator() { Spec.Ensures<int>(r => r == 3, "p"); return new S() + new S(); }
            public static int Net() { Spec.Ensures<int>(r => r == 4, "n"); return Math.Max(int.MinValue, Math.Abs(-4)); }
        }
        """;

    [Fact]
    public async Task ACallOnANamedType_StaysProved()
    {
        var diags = await Analyze(Named);
        Assert.False(diags.Any(d => IsError(d) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal)), Show(diags));
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static bool IsError(Diagnostic d) => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal);

    private static bool IsDispatchRefusal(Diagnostic d)
    {
        var message = d.GetMessage(CultureInfo.InvariantCulture);
        return IsError(d) && string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
            message.Contains("through a type parameter cannot be verified: any type may supply its own version", StringComparison.Ordinal) &&
            message.Contains("Pass the value in, or call the member on a named checked type", StringComparison.Ordinal);
    }

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => IsError(d) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    /// <summary>The CLR witnesses: each program above returns something other than 7, or throws.</summary>
    [Theory]
    [MemberData(nameof(Unsound))]
    public void Witness(string name, string source)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness411", buildProperties: null, generators: [], extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("static-dispatch-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, assembly) => string.Equals(assembly.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        var use = context.LoadFromStream(pe).GetType("P")!.GetMethod("Use")!;
        object? result;
        try
        {
            result = use.Invoke(obj: null, parameters: null);
        }
        catch (TargetInvocationException ex)
        {
            // It threw, which a proved method may not do.
            result = ex.InnerException;
        }

        Assert.False(Equals(7, result), name);
    }
}
