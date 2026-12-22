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
/// #412 and #415: two ways a proved call could run static initialization nothing checked. A member of a C# 14 extension
/// block runs the static constructor of its static class, and a field-like event has an initializer like a field.
/// </summary>
public class EventAndExtensionStaticInitializationTests
{
    private const string Library = """
        using System;
        using Verifiable.Contracts;
        namespace L;
        // An explicit static constructor: any static member runs the initializers first.
        public class CEvent
        {
            public static event Action E = Make();
            static CEvent() { }
            static Action Make() => throw new InvalidOperationException();
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public interface IEvent
        {
            static event Action E = Make();
            static IEvent() { }
            static Action Make() => throw new InvalidOperationException();
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        // No static constructor: a static field read runs the initializers, and another assembly's build records the type.
        public class CRead
        {
            public static readonly int K;
            public static event Action E = Make();
            static Action Make() => throw new InvalidOperationException();
        }
        public interface IRead
        {
            public static readonly int K;
            static event Action E = Make();
            static Action Make() => throw new InvalidOperationException();
        }
        public class CSeveral
        {
            public static readonly int K;
            public static event Action A, B = Make();
            static Action Make() => throw new InvalidOperationException();
        }
        public class CGeneric<T>
        {
            public static readonly int K;
            public static event Action E = Make();
            static Action Make() => throw new InvalidOperationException();
        }
        public partial class CParts
        {
            public static readonly int K;
        }
        public partial class CParts
        {
            public static event Action E = Make();
            static Action Make() => throw new InvalidOperationException();
        }
        // The initializer of a partial property is on its implementing part, which the property's symbol does not hold.
        public partial class CProperty
        {
            public static readonly int K;
            public static partial int P { get; }
        }
        public partial class CProperty
        {
            public static partial int P { get => field; } = int.Parse("x");
        }
        public class CInstance
        {
            public event Action E = Make();
            static Action Make() => throw new InvalidOperationException();
        }
        public partial class CInstanceProperty
        {
            public partial int P { get; }
        }
        public partial class CInstanceProperty
        {
            public partial int P { get => field; } = int.Parse("x");
        }
        public static class Ext
        {
            static int F;
            static Ext() { throw new Exception(); }
            extension(int x)
            {
                [Verifiable] public int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
                public int Eight { [Verifiable] get => 8; }
                [Verifiable] public static int Nine() { Spec.Ensures<int>(r => r == 9, "Nine."); return 9; }
                public static int Ten { [Verifiable] get => 10; }
            }
        }
        public static class Generic
        {
            static int F;
            static Generic() { throw new Exception(); }
            extension<T>(T x)
            {
                [Verifiable] public int Three() { Spec.Ensures<int>(r => r == 3, "Three."); return 3; }
            }
        }
        """;

    private const string App = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Class() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = CEvent.Seven(); return 1; }
            public static int Interface() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = IEvent.Seven(); return 1; }
            public static int Read() { Spec.Ensures<int>(r => r == 1, "Wrong."); return CRead.K == 0 ? 1 : 1; }
            public static int InterfaceRead() { Spec.Ensures<int>(r => r == 1, "Wrong."); return IRead.K == 0 ? 1 : 1; }
            public static int Several() { Spec.Ensures<int>(r => r == 1, "Wrong."); return CSeveral.K == 0 ? 1 : 1; }
            public static int OfGeneric() { Spec.Ensures<int>(r => r == 1, "Wrong."); return CGeneric<int>.K == 0 ? 1 : 1; }
            public static int Parts() { Spec.Ensures<int>(r => r == 1, "Wrong."); return CParts.K == 0 ? 1 : 1; }
            public static int Property() { Spec.Ensures<int>(r => r == 1, "Wrong."); return CProperty.K == 0 ? 1 : 1; }
            public static int Instance() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = new CInstance(); return 1; }
            public static int InstanceProperty() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = new CInstanceProperty(); return 1; }
            public static int Method() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = 1.Seven(); return 1; }
            public static int Getter() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = 1.Eight; return 1; }
            public static int StaticMethod() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = int.Nine(); return 1; }
            public static int StaticGetter() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = int.Ten; return 1; }
            public static int Classic() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = Ext.Seven(1); return 1; }
            public static int OfT() { Spec.Ensures<int>(r => r == 1, "Wrong."); _ = 1.Three(); return 1; }
        }
        """;

    private static readonly string[] Wrong =
    [
        "Class()", "Interface()", "Read()", "InterfaceRead()", "Several()", "OfGeneric()", "Parts()", "Property()", "Instance()",
        "InstanceProperty()", "Method()", "Getter()", "StaticMethod()", "StaticGetter()", "Classic()", "OfT()",
    ];

    private const string CleanLibrary = """
        using System;
        using Verifiable.Contracts;
        namespace L;
        public class CEvent
        {
            public static readonly int K;
            public static event Action E, F;
            public event Action I;
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public interface IEvent
        {
            static event Action E;
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public static class Ext
        {
            extension(int x)
            {
                [Verifiable] public int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
                public int Eight { [Verifiable] get => 8; }
                [Verifiable] public static int Nine() { Spec.Ensures<int>(r => r == 9, "Nine."); return 9; }
            }
        }
        """;

    private const string CleanApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Class() { Spec.Ensures<int>(r => r == 1, "ok"); _ = CEvent.Seven(); return 1; }
            public static int Read() { Spec.Ensures<int>(r => r == 1, "ok"); return CEvent.K == 0 ? 1 : 1; }
            public static int Instance() { Spec.Ensures<int>(r => r == 1, "ok"); _ = new CEvent(); return 1; }
            public static int Interface() { Spec.Ensures<int>(r => r == 1, "ok"); _ = IEvent.Seven(); return 1; }
            public static int Method() { Spec.Ensures<int>(r => r == 1, "ok"); _ = 1.Seven(); return 1; }
            public static int Getter() { Spec.Ensures<int>(r => r == 1, "ok"); _ = 1.Eight; return 1; }
            public static int StaticMethod() { Spec.Ensures<int>(r => r == 1, "ok"); _ = int.Nine(); return 1; }
        }
        """;

    /// <summary>An initializer that only computes a value: proved where the type is used, in one assembly.</summary>
    private const string ValueInitializer = """
        using System;
        using Verifiable.Contracts;
        public class CNull
        {
            public static event Action E = null;
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        [Verifiable] public static class P
        {
            public static int Go() { Spec.Ensures<int>(r => r == 7, "ok"); return CNull.Seven(); }
        }
        """;

    /// <summary>The library and the application as one source file: the usings first, the library's namespace as a block.</summary>
    private static string InOneAssembly(string library, string app)
    {
        static string WithoutUsings(string source) => source.Replace("using System;", "", StringComparison.Ordinal)
            .Replace("using Verifiable.Contracts;", "", StringComparison.Ordinal).Replace("using L;", "", StringComparison.Ordinal);

        return "using System;\nusing Verifiable.Contracts;\nusing L;\n" +
            WithoutUsings(library).Replace("namespace L;", "namespace L {", StringComparison.Ordinal) + "\n}\n" + WithoutUsings(app);
    }

    public static TheoryData<string> Setups => ["metadata", "source"];

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static MetadataReference Reference(string setup, string library) =>
        string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibrarySourceReference(library, "InitLib")
            : AnalyzerTestHarness.CompileLibraryReference(library, "InitLib");

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsError(Diagnostic d) => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal);

    /// <summary>A VER101 on the line that declares each of <paramref name="methods"/>.</summary>
    private static void AssertRefused(ImmutableArray<Diagnostic> diags, string source, params string[] methods)
    {
        var lines = source.Split('\n');
        var missing = methods.Where(method =>
        {
            var line = Array.FindIndex(lines, l => l.Contains("public static int " + method, StringComparison.Ordinal));
            return !diags.Any(d => IsError(d) && string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
                d.Location.GetLineSpan().StartLinePosition.Line == line);
        }).ToList();
        Assert.True(missing.Count == 0, $"Not refused: {string.Join(", ", missing)}\n{Show(diags)}");
    }

    private static void AssertAccepted(ImmutableArray<Diagnostic> diags) =>
        Assert.False(diags.Any(d => IsError(d) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal)), Show(diags));

    [Fact]
    public async Task OneAssembly_UncheckedInitialization_IsRefused()
    {
        var source = InOneAssembly(Library, App);
        AssertRefused(await Analyze(source), source, Wrong);
    }

    /// <summary>The members themselves can throw before their first line.</summary>
    [Fact]
    public async Task OneAssembly_TheMembersThemselves_AreRefused()
    {
        var diags = await Analyze(Library);
        var lines = Library.Split('\n');
        var accepted = new[]
        {
            (Type: "class CEvent", Member: "int Seven()"), (Type: "interface IEvent", Member: "int Seven()"),
            (Type: "class Ext", Member: "public int Seven()"), (Type: "class Ext", Member: "public int Eight"),
            (Type: "class Ext", Member: "static int Nine()"), (Type: "class Ext", Member: "static int Ten"), (Type: "class Generic", Member: "int Three()"),
        }.Where(c =>
        {
            var from = Array.FindIndex(lines, l => l.Contains(c.Type, StringComparison.Ordinal));
            var at = Array.FindIndex(lines, from, l => l.Contains(c.Member, StringComparison.Ordinal));
            return !diags.Any(d => IsError(d) && string.Equals(d.Id, "VER101", StringComparison.Ordinal) && d.Location.GetLineSpan().StartLinePosition.Line == at);
        }).Select(c => $"{c.Type} {c.Member}").ToList();
        Assert.True(accepted.Count == 0, $"Not refused: {string.Join(", ", accepted)}\n{Show(diags)}");
    }

    /// <summary>The refusal of a use of an extension member names its static class, not the block, which has no name.</summary>
    [Fact]
    public async Task OneAssembly_TheRefusalOfAnExtensionMember_NamesNoUnnamedType()
    {
        var shown = Show(await Analyze(InOneAssembly(Library, App)));
        Assert.DoesNotContain("before ''", shown, StringComparison.Ordinal);
    }

    /// <summary>The initializer of an explicit interface property is not one of a partial property of the same simple name.</summary>
    private const string ExplicitSameName = """
        using Verifiable.Contracts;
        namespace L;
        public interface IQ { int Q { get; } }
        public partial class C : IQ
        {
            public static readonly int K;
            static partial int Q { get; }
            int IQ.Q { get; } = int.Parse("1");
            [Verifiable] public static int Seven() { Spec.Ensures<int>(r => r == 7, "Seven."); return 7; }
        }
        public partial class C
        {
            static partial int Q { get => 3; }
        }
        """;

    private const string ExplicitSameNameApp = """
        using Verifiable.Contracts;
        using L;
        [Verifiable] public static class P
        {
            public static int Call() { Spec.Ensures<int>(r => r == 1, "ok"); _ = C.Seven(); return 1; }
            public static int Read() { Spec.Ensures<int>(r => r == 1, "ok"); return C.K == 0 ? 1 : 1; }
        }
        """;

    [Fact]
    public async Task OneAssembly_AnExplicitPropertyOfAPartialPropertysName_IsAccepted() =>
        AssertAccepted(await Analyze(InOneAssembly(ExplicitSameName, ExplicitSameNameApp)));

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AcrossAssemblies_AnExplicitPropertyOfAPartialPropertysName_IsAccepted(string setup) =>
        AssertAccepted(await Analyze(ExplicitSameNameApp, Reference(setup, ExplicitSameName)));

    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AcrossAssemblies_UncheckedInitialization_IsRefused(string setup) =>
        AssertRefused(await Analyze(App, Reference(setup, Library)), App, Wrong);

    [Fact]
    public async Task OneAssembly_NothingToCheck_IsAccepted() => AssertAccepted(await Analyze(InOneAssembly(CleanLibrary, CleanApp)));

    [Fact]
    public async Task OneAssembly_AnEventInitializerThatComputesAValue_IsAccepted() => AssertAccepted(await Analyze(ValueInitializer));

    /// <summary>
    /// A library's build records no extension block member (docs/trusted-core.md), so only a source reference, which shows
    /// them, can use one; the events are accepted through both.
    /// </summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AcrossAssemblies_NothingToCheck_IsAccepted(string setup)
    {
        var app = string.Equals(setup, "source", StringComparison.Ordinal)
            ? CleanApp
            : string.Join('\n', CleanApp.Split('\n').Where(l => !l.Contains("1.", StringComparison.Ordinal) && !l.Contains("int.", StringComparison.Ordinal)));
        AssertAccepted(await Analyze(app, Reference(setup, CleanLibrary)));
    }

    /// <summary>
    /// #413: the code of a type of a source-referenced compilation is not this compilation's to read. The gatekeeper threw
    /// there (AD0001) and lost the rest of the block; the code counts as unchecked, and the findings after it are reported.
    /// </summary>
    [Theory]
    [InlineData("public static readonly int K = int.Parse(\"x\");")]
    [InlineData("public static readonly int K; static H() { K = int.Parse(\"x\"); }")]
    public async Task SourceReference_AReadRunningAnInitializer_IsReportedWithTheRestOfItsBlock(string body)
    {
        var diags = await Analyze("""
            using System;
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class P
            {
                public static int Go()
                {
                    var k = H.K;
                    var now = DateTime.Now.Year;
                    return k + now;
                }
            }
            """, AnalyzerTestHarness.CompileLibrarySourceReference("namespace L; public static class H { " + body + " }", "InitLib"));

        Assert.False(diags.Any(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal)), Show(diags));
        var reported = diags.Where(d => IsError(d)).Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.True(reported.Exists(m => m.Contains("H.K", StringComparison.Ordinal)), Show(diags));
        Assert.True(reported.Exists(m => m.Contains("DateTime.Now", StringComparison.Ordinal)), Show(diags));
    }

    /// <summary>The CLR witnesses: every refused program that claims to return throws, and every accepted one returns.</summary>
    [Fact]
    public void Witnesses()
    {
        foreach (var method in Wrong)
        {
            var result = Run(Library, App, method[..^2]);
            Assert.True(result is TypeInitializationException or InvalidOperationException or FormatException, $"{method}: {result}");
        }

        foreach (var method in new[] { "Class", "Read", "Instance", "Interface", "Method", "Getter", "StaticMethod" })
        {
            Assert.Equal(1, Run(CleanLibrary, CleanApp, method));
        }
    }

    private static object? Run(string library, string app, string method)
    {
        var lib = Emit(AnalyzerTestHarness.LibraryCompilation(library, "InitLib", buildProperties: null, generators: [], extraReferences: null));
        var exe = Emit(CSharpCompilation.Create(
            "App", [CSharpSyntaxTree.ParseText(app, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences([MetadataReference.CreateFromImage(lib)]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)));
        var context = new AssemblyLoadContext("init-" + Guid.NewGuid().ToString("N"), isCollectible: true);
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
        if (string.Equals(name.Name, "InitLib", StringComparison.Ordinal))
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
