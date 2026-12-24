using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #394. Every kind of member that can be <c>[Verifiable]</c> gets the same verdict from a caller in the same assembly,
/// through a source reference and through a binary reference; where it does not, the row pins the gap. A kind with no
/// row fails.
/// </summary>
public class MemberKindCrossAssemblyTests
{
    public enum MemberKind
    {
        Method,
        PropertyAccessor,
        PropertySetter,
        Indexer,
        EventAccessor,
        Operator,
        Conversion,
        Constructor,
        Finalizer,
        ExtensionMethod,
        ExtensionBlockMember,
        ExplicitInterfaceImplementation,
        PartialMethod,
        StaticInitializer,
    }

    /// <summary>
    /// A kind's library (the declarations inside <c>namespace L</c>) and a caller's expression that is 7; the verdict in
    /// one assembly on the caller that claims 7, and through a source and a binary reference when it is not the same.
    /// </summary>
    private sealed class Row
    {
        public Row(string library, string use, string Local = "proved", (string Source, string Binary)? Referenced = null, string build = "proved")
        {
            Build = build;
            Library = library;
            Use = use;
            this.Local = Local;
            this.Referenced = Referenced;
        }

        public string Library { get; }

        public string Use { get; }

        /// <summary>The verdict on the library alone: anything but "proved" means no such member can be referenced.</summary>
        public string Build { get; }

        public string Local { get; }

        public (string Source, string Binary)? Referenced { get; }
    }

    private const string Seven = """{ Spec.Ensures<int>(r => r == 7, "seven"); return 7; }""";

    private static readonly Dictionary<MemberKind, Row> Rows = new()
    {
        [MemberKind.Method] = new($$"""[Verifiable] public static class Lib { public static int Get() {{Seven}} }""", "Lib.Get()"),
        // Gap: a getter's contract is not used from another assembly (a needless refusal).
        [MemberKind.PropertyAccessor] = new($$"""[Verifiable] public static class Lib { public static int Value { get {{Seven}} } }""", "Lib.Value",
            Referenced: ("VER102", "VER102")),
        [MemberKind.PropertySetter] = new("""[Verifiable] public sealed record Lib { public int Value { get; init; } }""", "new Lib { Value = 7 }.Value"),
        // Gap: nor an indexer's.
        [MemberKind.Indexer] = new($$"""[Verifiable] public sealed record Lib { public int this[int i] { get {{Seven}} } }""", "new Lib()[0]",
            Referenced: ("VER102", "VER102")),
        // A [Verifiable] type cannot declare an event with written accessors, so no library that builds has one.
        [MemberKind.EventAccessor] = new($$"""[Verifiable] public static class Lib { public static event System.Action Changed { add { } remove { } } public static int Get() {{Seven}} }""", "Lib.Get()",
            build: "VER006"),
        [MemberKind.Operator] = new($$"""[Verifiable] public sealed record Lib { public static int operator +(Lib a, Lib b) {{Seven}} }""", "new Lib() + new Lib()"),
        [MemberKind.Conversion] = new($$"""[Verifiable] public sealed record Lib { public static explicit operator int(Lib a) {{Seven}} }""", "(int)new Lib()"),
        [MemberKind.Constructor] = new("""[Verifiable] public sealed record Lib { public Lib(int value) { Spec.Requires(value > 0, "positive"); Value = value; } public int Value { get; } }""", "new Lib(7).Value"),
        [MemberKind.Finalizer] = new($$"""[Verifiable] public sealed record Lib { ~Lib() { } public int Get() {{Seven}} }""", "new Lib().Get()"),
        [MemberKind.ExtensionMethod] = new($$"""[Verifiable] public static class Lib { public static int Get(this int x) {{Seven}} }""", "1.Get()"),
        // #421, open: no extension block member's contract is used from another assembly.
        [MemberKind.ExtensionBlockMember] = new($$"""[Verifiable] public static class Lib { extension(int x) { public int Get() {{Seven}} } }""", "1.Get()",
            Referenced: ("VER102", "VER101")),
        // A call through the interface is refused everywhere (VER006): its member is chosen at run time.
        [MemberKind.ExplicitInterfaceImplementation] = new($$"""public interface IGet { int Get(); } [Verifiable] public sealed record Lib : IGet { int IGet.Get() {{Seven}} }""", "((IGet)new Lib()).Get()",
            Local: "VER006", Referenced: ("VER006+VER102", "VER006+VER102")),
        [MemberKind.PartialMethod] = new($$"""[Verifiable] public static partial class Lib { public static partial int Get(); public static partial int Get() {{Seven}} }""", "Lib.Get()"),
        [MemberKind.StaticInitializer] = new($$"""[Verifiable] public static class Lib { private static readonly int Start = 7; public static int Get() {{Seven}} }""", "Lib.Get()"),
    };

    /// <summary>Every analyzer of the package, as a project runs them.</summary>
    private static DiagnosticAnalyzer[] AllAnalyzers() =>
    [
        .. typeof(VerifiableGatekeeperAnalyzer).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsDefined(typeof(DiagnosticAnalyzerAttribute), inherit: false))
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!),
    ];

    public static TheoryData<MemberKind> Kinds() => [.. Enum.GetValues<MemberKind>()];

    private readonly ITestOutputHelper _output;

    public MemberKindCrossAssemblyTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void EveryKind_HasARow() => Assert.All(Enum.GetValues<MemberKind>(), k => Assert.True(Rows.ContainsKey(k), $"No row for {k}."));

    /// <summary>Closed against the compiler: a new kind of method must be given a row, or be said to need none.</summary>
    [Fact]
    public void EveryMethodKind_IsCovered()
    {
        // Ordinary covers Method, ExtensionMethod, ExtensionBlockMember and PartialMethod; PropertyGet, the indexer too.
        MethodKind[] covered =
        [
            MethodKind.Ordinary, MethodKind.PropertyGet, MethodKind.PropertySet, MethodKind.EventAdd, MethodKind.EventRemove,
            MethodKind.UserDefinedOperator, MethodKind.Conversion, MethodKind.Constructor, MethodKind.Destructor,
            MethodKind.ExplicitInterfaceImplementation, MethodKind.StaticConstructor,
        ];
        // Not a member another assembly calls by this kind.
        MethodKind[] none =
        [
            MethodKind.AnonymousFunction, MethodKind.DelegateInvoke, MethodKind.EventRaise, MethodKind.ReducedExtension,
            MethodKind.BuiltinOperator, MethodKind.DeclareMethod, MethodKind.LocalFunction, MethodKind.FunctionPointerSignature,
        ];
        Assert.Empty(Enum.GetValues<MethodKind>().Except(covered).Except(none));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task SameVerdict_InOneAssemblyAndAcrossAReference(MemberKind kind)
    {
        var row = Rows[kind];
        var library = $"using Verifiable.Contracts;\nnamespace L\n{{\n{row.Library}\n}}\n";
        static string Caller(Row row, int claim) =>
            $"[Verifiable] public static class App {{ public static int G() {{ Spec.Ensures<int>(r => r == {claim}, \"claim\"); return {row.Use}; }} }}";
        // A row about a library that does not build would say nothing.
        var build = await Verdict(library, []);
        Assert.Equal(row.Build, build);
        if (!string.Equals(row.Build, "proved", StringComparison.Ordinal))
        {
            return;
        }

        var actual = new List<string>();
        foreach (var claim in new[] { 7, 8 })
        {
            var local = await Verdict("using Verifiable.Contracts;\nusing L;\n" + library.Replace("using Verifiable.Contracts;\n", "", StringComparison.Ordinal) + Caller(row, claim), []);
            var source = await Verdict("using Verifiable.Contracts;\nusing L;\n" + Caller(row, claim), [AnalyzerTestHarness.CompileLibrarySourceReference(library, "KindLib")]);
            var binary = await Verdict("using Verifiable.Contracts;\nusing L;\n" + Caller(row, claim), [AnalyzerTestHarness.CompileLibraryReference(library, "KindLib")]);
            actual.Add($"claim {claim}: one assembly {local}, source {source}, binary {binary}");
        }

        var (refSource, refBinary) = row.Referenced ?? (row.Local, row.Local);
        _output.WriteLine(string.Join('\n', actual));
        // A false claim is never proved, so a row cannot pass because nothing was looked at.
        Assert.DoesNotContain("one assembly proved", actual[1], StringComparison.Ordinal);
        Assert.DoesNotContain("source proved", actual[1], StringComparison.Ordinal);
        Assert.DoesNotContain("binary proved", actual[1], StringComparison.Ordinal);
        Assert.Equal($"claim 7: one assembly {row.Local}, source {refSource}, binary {refBinary}", actual[0]);
    }

    private static async Task<string> Verdict(string program, IEnumerable<MetadataReference> references)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            program, references, buildProperties: null, extraGenerators: null, AllAnalyzers()).ConfigureAwait(false);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return errors.Count == 0 ? "proved" : string.Join('+', errors);
    }
}
