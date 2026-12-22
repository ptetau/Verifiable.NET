using System;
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
/// #410: an interface has a static constructor and static initializers like a class. Calling a static member, or a member
/// that has a body, runs them, so verified code relies on such a member only when they are checked.
/// </summary>
public class InterfaceStaticInitializationTests
{
    private const string Library = """
        using Verifiable.Contracts;
        namespace L;
        public interface ICtor
        {
            static int F;
            static ICtor() { throw new System.Exception(); }
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public interface IInit
        {
            public static readonly int K = int.Parse("x");
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public interface IDim
        {
            static int F;
            static IDim() { throw new System.Exception(); }
            [Verifiable] public int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
            public sealed int Eight { [Verifiable] get => 8; }
        }
        [Verifiable] public sealed record Dim : IDim;
        public interface IGen<T>
        {
            static int F;
            static IGen() { if (typeof(T) == typeof(int)) throw new System.Exception(); }
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public interface IOuter
        {
            static int F;
            static IOuter() { throw new System.Exception(); }
            [Verifiable] public static class Nested
            {
                public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
            }
        }
        public interface IVirtual<TSelf> where TSelf : IVirtual<TSelf>
        {
            static int F;
            static IVirtual() { throw new System.Exception(); }
            [Verifiable] static virtual int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        [Verifiable] public readonly record struct Virt : IVirtual<Virt>;
        public interface IData
        {
            public static readonly int K;
            static IData() { K = int.Parse("x"); }
        }
        """;

    private const string App = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Ctor() { Spec.Ensures<int>(r => r == 7, "Wrong: ICtor throws."); return ICtor.Seven(); }
            public static int Init() { Spec.Ensures<int>(r => r == 7, "Wrong: IInit throws."); return IInit.Seven(); }
            public static int Default() { Spec.Ensures<int>(r => r == 7, "Wrong: IDim throws."); return ((IDim)new Dim()).Seven(); }
            public static int DefaultProperty() { Spec.Ensures<int>(r => r == 8, "Wrong: IDim throws."); return ((IDim)new Dim()).Eight; }
            public static int Generic() { Spec.Ensures<int>(r => r == 7, "Wrong: IGen of int throws."); return IGen<int>.Seven(); }
            private static int Through<T>() where T : IVirtual<T> { Spec.Ensures<int>(r => r == 7, "Wrong: IVirtual throws."); return T.Seven(); }
            public static int StaticVirtual() { Spec.Ensures<int>(r => r == 7, "Wrong: IVirtual throws."); return Through<Virt>(); }
            public static int ReadInit() { Spec.Ensures<int>(r => r == 1, "Wrong: IInit throws."); return IInit.K == 0 ? 1 : 1; }
            public static int Read() { Spec.Ensures<int>(r => r == 1, "Wrong: IData throws."); return IData.K == 0 ? 1 : 1; }
        }
        """;

    /// <summary>A nested type does not run its outer interface's static constructor; it is refused as one in a class is.</summary>
    private const string NestedApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Nested() { Spec.Ensures<int>(r => r == 7, "Refused as in a class."); return IOuter.Nested.Seven(); }
        }
        """;

    private const string CleanLibrary = """
        using Verifiable.Contracts;
        namespace L;
        public interface IPlain
        {
            const int C = 5;
            static int Count;
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
            [Verifiable] public int Eight() { Spec.Ensures<int>(r => r == 8, "Eight."); return 8; }
        }
        public interface IGenericPlain<T>
        {
            [Verifiable] public static int One() { Spec.Ensures<int>(r => r == 1, "One."); return 1; }
        }
        public interface IDerived : IThrowingBase
        {
            [Verifiable] public static int Two() { Spec.Ensures<int>(r => r == 2, "Two."); return 2; }
        }
        public interface IThrowingBase
        {
            static int F;
            static IThrowingBase() { throw new System.Exception(); }
        }
        [Verifiable] public sealed record Plain : IPlain;
        """;

    private const string CleanApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Static() { Spec.Ensures<int>(r => r == 7, "ok"); return IPlain.Seven(); }
            public static int Default() { Spec.Ensures<int>(r => r == 8, "ok"); return ((IPlain)new Plain()).Eight(); }
            public static int Constant() { Spec.Ensures<int>(r => r == 5, "ok"); return IPlain.C; }
            public static int Generic() { Spec.Ensures<int>(r => r == 1, "ok"); return IGenericPlain<int>.One(); }
            public static int Derived() { Spec.Ensures<int>(r => r == 2, "A base interface is not initialized."); return IDerived.Two(); }
        }
        """;

    /// <summary>The library and the application as one source file: the usings first, the library's namespace as a block.</summary>
    private static string InOneAssembly(string library, string app)
    {
        static string WithoutUsings(string source) =>
            source.Replace("using Verifiable.Contracts;", "", StringComparison.Ordinal).Replace("using L;", "", StringComparison.Ordinal);

        return "using Verifiable.Contracts;\nusing L;\n" +
            WithoutUsings(library).Replace("namespace L;", "namespace L {", StringComparison.Ordinal) + "\n}\n" + WithoutUsings(app);
    }

    public static TheoryData<string> Setups => ["metadata", "source"];

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static MetadataReference Reference(string setup, string library) =>
        string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibrarySourceReference(library, "IfaceLib")
            : AnalyzerTestHarness.CompileLibraryReference(library, "IfaceLib");

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsError(Diagnostic d) => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal);

    /// <summary>One VER101 about static initialization on the line that declares <paramref name="method"/>.</summary>
    private static void AssertRefused(ImmutableArray<Diagnostic> diags, string source, params string[] methods)
    {
        var lines = source.Split('\n');
        var missing = methods.Where(method =>
        {
            var line = Array.FindIndex(lines, l => l.Contains(" " + method, StringComparison.Ordinal));
            return !diags.Any(d => IsError(d) && string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
                d.Location.GetLineSpan().StartLinePosition.Line == line &&
                d.GetMessage(CultureInfo.InvariantCulture).Contains("static initialization of", StringComparison.Ordinal));
        }).ToList();
        Assert.True(missing.Count == 0, $"Not refused: {string.Join(", ", missing)}\n{Show(diags)}");
    }

    private static readonly string[] Wrong = ["Ctor()", "Init()", "Default()", "Generic()", "Through<T>()", "ReadInit()", "Read()"];

    [Fact]
    public async Task OneAssembly_UncheckedInterfaceInitialization_IsRefused()
    {
        var source = InOneAssembly(Library, App);
        AssertRefused(await Analyze(source), source, Wrong);
    }

    /// <summary>The members of the interfaces themselves can throw before their first line.</summary>
    [Fact]
    public async Task OneAssembly_MembersOfTheInterfaceItself_AreRefused()
    {
        var diags = await Analyze(Library);
        var lines = Library.Split('\n');
        foreach (var type in new[] { "ICtor", "IInit", "IDim", "IGen" })
        {
            var from = Array.FindIndex(lines, l => l.Contains("interface " + type, StringComparison.Ordinal));
            var at = Array.FindIndex(lines, from, l => l.Contains("int Seven()", StringComparison.Ordinal));
            Assert.True(diags.Any(d => IsError(d) && string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Location.GetLineSpan().StartLinePosition.Line == at),
                $"{type} was not refused:\n{Show(diags)}");
        }
    }

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AcrossAssemblies_UncheckedInterfaceInitialization_IsRefused(string setup) =>
        AssertRefused(await Analyze(App, Reference(setup, Library)), App, Wrong);

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AcrossAssemblies_ATypeNestedInTheInterface_IsRefusedAsInAClass(string setup) =>
        AssertRefused(await Analyze(NestedApp, Reference(setup, Library)), NestedApp, "Nested()");

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AcrossAssemblies_InterfaceWithNothingToCheck_IsAccepted(string setup)
    {
        var diags = await Analyze(CleanApp, Reference(setup, CleanLibrary));
        Assert.False(diags.Any(d => IsError(d) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal)), Show(diags));
    }

    private const string ConstantLibrary = """
        using Verifiable.Contracts;
        namespace L;
        public interface IConstant
        {
            public static readonly int K = 3;
            [Verifiable] public static int Three() { Spec.Ensures<int>(r => r == 3, "Three."); return 3; }
        }
        """;

    private const string ConstantApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Three() { Spec.Ensures<int>(r => r == 3, "ok"); return IConstant.Three(); }
        }
        """;

    /// <summary>
    /// A constant initializer is code the library's build records only when it is checked, for an interface as for a class.
    /// An interface takes no [Verifiable], so the assembly's is what records it.
    /// </summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("[assembly: Verifiable]\n", true)]
    public async Task AcrossAssemblies_ConstantInitializer_NeedsTheAssemblyToCheckIt(string attribute, bool accepted)
    {
        var library = ConstantLibrary.Replace("namespace L;", attribute + "namespace L;", StringComparison.Ordinal);
        var diags = await Analyze(ConstantApp, Reference("metadata", library));
        Assert.Equal(!accepted, diags.Any(IsError));
    }

    [Fact]
    public async Task OneAssembly_InterfaceWithNothingToCheck_IsAccepted()
    {
        var source = InOneAssembly(CleanLibrary, CleanApp);
        var diags = await Analyze(source);
        Assert.False(diags.Any(d => IsError(d) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal)), Show(diags));
    }

    /// <summary>An initializer that only computes values is proved where the interface is used, as a class's is (#350).</summary>
    [Theory]
    [InlineData("1", false)]
    [InlineData("5", true)]
    public async Task OneAssembly_ComputingInitializer_IsProvedWhereItIsRelied(string start, bool refused)
    {
        var diags = await Analyze($$"""
            using Verifiable.Contracts;
            public interface IComputed
            {
                public static readonly string S = "ab".Substring({{start}});
                [Verifiable] public static int One() { Spec.Ensures<int>(r => r == 1, "One."); return 1; }
            }
            [Verifiable] public static class P
            {
                public static int Use() { Spec.Ensures<int>(r => r == 1, "One."); return IComputed.One(); }
            }
            """);
        Assert.True(refused == diags.Any(IsError), Show(diags));
    }

    /// <summary>In a [Verifiable] assembly an interface's initializer is proved, as a class's is: a failing one fails the build.</summary>
    [Fact]
    public async Task VerifiableInterface_WithAThrowingInitializer_IsNotProved()
    {
        var diags = await Analyze("""
            using Verifiable.Contracts;
            [assembly: Verifiable]
            public interface IBad
            {
                static readonly int Z = 0;
                static readonly int K = 10 / Z;
                public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
            }
            """);
        Assert.True(diags.Any(IsError), Show(diags));
    }

    private const string AbstractCaller = """
        [Verifiable] public static class P
        {
            public static int Through<T>() where T : IShape<T> { Spec.Ensures<int>(r => r == 1, "One."); var k = T.M(); return 1; }
        }
        """;

    /// <summary>
    /// A static abstract member has no body: the implementer's code runs, so the call is refused for that (#411), and the
    /// interface's static initialization, which does not run
    /// (<see cref="Witness_AStaticAbstractCall_DoesNotRunTheInterfacesStaticConstructor"/>), is not asked for.
    /// </summary>
    [Theory]
    [InlineData("static readonly int K = Make(); static int Make() => 3;")]
    [InlineData("static int F; static IShape() { throw new System.Exception(); }")]
    public async Task OneAssembly_StaticAbstractCall_IsRefusedAsADispatch(string initialization)
    {
        var diags = await Analyze($$"""
            using Verifiable.Contracts;
            public interface IShape<T> where T : IShape<T>
            {
                {{initialization}}
                [Verifiable] static abstract int M();
            }
            {{AbstractCaller}}
            """);
        AssertRefusedAsADispatch(diags);
    }

    /// <summary>A [PureAxiom] static abstract member of a library that records nothing about the interface.</summary>
    [Fact]
    public async Task AcrossAssemblies_PureAxiomStaticAbstractCall_IsRefused()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference("""
            using Verifiable.Contracts;
            namespace L;
            public interface IShape<T> where T : IShape<T>
            {
                [PureAxiom] static abstract int M();
            }
            """, "IfaceLib", buildProperties: null, generators: []);
        AssertRefusedAsADispatch(await Analyze("using Verifiable.Contracts;\nusing L;\n" + AbstractCaller, library));
    }

    private static void AssertRefusedAsADispatch(ImmutableArray<Diagnostic> diags)
    {
        var errors = diags.Where(d => IsError(d) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal)).ToList();
        Assert.True(errors.Count == 1 && errors[0].GetMessage(CultureInfo.InvariantCulture).Contains("static abstract member 'IShape.M' through a type parameter", StringComparison.Ordinal), Show(diags));
        Assert.DoesNotContain("static initialization of", Show(diags), StringComparison.Ordinal);
    }

    [Fact]
    public void Witness_AStaticAbstractCall_DoesNotRunTheInterfacesStaticConstructor()
    {
        const string library = """
            public interface IShape<T> where T : IShape<T>
            {
                static int F;
                static IShape() { throw new System.Exception(); }
                static abstract int M();
            }
            public struct Three : IShape<Three> { public static int M() => 3; }
            """;
        const string app = """
            public static class P
            {
                private static int Through<T>() where T : IShape<T> => T.M();
                public static int Go() => Through<Three>();
            }
            """;
        Assert.Equal(3, Run(library, app, "Go"));
    }

    /// <summary>An abstract property runs no code of the interface, so its read is refused as a virtual read, as before.</summary>
    [Fact]
    public async Task AbstractPropertyRead_IsRefusedAsAVirtualRead()
    {
        var diags = await Analyze("""
            using Verifiable.Contracts;
            public interface ISized { static readonly int K = Make(); static int Make() => 3; int Size { get; } }
            [Verifiable] public static class P
            {
                public static int Read(ISized s) { Spec.Requires(s is not null, "s"); return s.Size; }
            }
            """);
        Assert.True(diags.Any(d => IsError(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Virtual property read of 'ISized.Size'", StringComparison.Ordinal)), Show(diags));
    }

    /// <summary>The CLR witnesses: every refused program that claims to return throws, and every accepted one returns.</summary>
    [Fact]
    public void Witnesses()
    {
        foreach (var method in new[] { "Ctor", "Default", "DefaultProperty", "Generic", "StaticVirtual", "ReadInit", "Read" })
        {
            Assert.IsType<TypeInitializationException>(Run(Library, App, method));
        }

        // IInit has no static constructor, only an initializer, so the runtime may run it late: this call returns today.
        // It is refused all the same, as the same class is.
        Assert.Equal(7, Run(Library, App, "Init"));
        Assert.Equal(7, Run(Library, NestedApp, "Nested"));
        foreach (var (method, value) in new[] { ("Static", 7), ("Default", 8), ("Constant", 5), ("Generic", 1), ("Derived", 2) })
        {
            Assert.Equal(value, Run(CleanLibrary, CleanApp, method));
        }
    }

    private static object? Run(string library, string app, string method)
    {
        var lib = Emit(AnalyzerTestHarness.LibraryCompilation(library, "IfaceLib", buildProperties: null, generators: [], extraReferences: null));
        var exe = Emit(CSharpCompilation.Create(
            "App", [CSharpSyntaxTree.ParseText(app, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences([MetadataReference.CreateFromImage(lib)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)));
        var context = new AssemblyLoadContext("iface-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var loaded = context.LoadFromStream(new MemoryStream(lib));
        context.Resolving += (_, name) => Resolve(name, loaded);
        try
        {
            return context.LoadFromStream(new MemoryStream(exe)).GetType("P")!.GetMethod(method)!.Invoke(obj: null, parameters: null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return ex.InnerException;
        }
    }

    private static Assembly? Resolve(AssemblyName name, Assembly library)
    {
        if (string.Equals(name.Name, "IfaceLib", StringComparison.Ordinal))
        {
            return library;
        }

        return string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
    }

    private static byte[] Emit(Compilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return pe.ToArray();
    }
}
