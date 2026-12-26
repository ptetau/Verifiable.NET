using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Verifiable.Analyzers.Subset;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #368: <see cref="SubsetTable"/> is closed (a Roslyn kind with no row fails here) and true in both directions: each
/// refused construct is refused with the stated id and reason, and proved programs show the supported ones.
/// </summary>
public class SubsetTableTests
{
    [Fact]
    public void Every_operation_syntax_and_type_kind_has_a_row()
    {
        AssertRows(Enum.GetNames<OperationKind>(), SubsetTable.Operations);
        AssertRows(Enum.GetNames<TypeKind>(), SubsetTable.Types);
        AssertRows(NodeKinds().Select(k => k.ToString()).ToArray(), SubsetTable.Syntax);
    }

    private static void AssertRows(IReadOnlyCollection<string> kinds, IReadOnlyDictionary<string, SubsetRow> rows)
    {
        var missing = kinds.Distinct().Where(k => !rows.ContainsKey(k)).ToArray();
        Assert.True(missing.Length == 0, "Outside the subset until someone decides, and listed in SubsetTable: " + string.Join(' ', missing));
    }

    private static IEnumerable<SyntaxKind> NodeKinds() => Enum.GetValues<SyntaxKind>().Distinct()
        .Where(k => !SyntaxFacts.IsAnyToken(k) && !SyntaxFacts.IsTrivia(k) && !SyntaxFacts.IsPreprocessorDirective(k));

    [Fact]
    public void A_refused_row_says_why_what_to_use_and_which_id()
    {
        var rows = SubsetTable.Operations.Concat(SubsetTable.Syntax).Concat(SubsetTable.Types).Concat(SubsetTable.Declarations);
        Assert.All(rows.Where(r => r.Value.Class == SubsetClass.Refused), r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Value.Reason), r.Key);
            Assert.False(string.IsNullOrWhiteSpace(r.Value.Instead), r.Key);
            Assert.StartsWith("VER", r.Value.Id, StringComparison.Ordinal);
        });
    }

    private const string Header = """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;
        public sealed class Ev { public event Action? Changed { add { } remove { } } }
        public readonly record struct Op(int V);
        """;

    private static string Program(string member, string mark = "[Verifiable]") =>
        Header + "\n" + mark + "\npublic static class V\n{\n    public static int Ok(int a) => a;\n    " + member + "\n}\n";

    private static int MemberLine(string source) => source.Split('\n').ToList().FindIndex(l => l.Contains("public static int Ok", StringComparison.Ordinal)) + 1;

    private static async Task<List<Diagnostic>> Errors(string source)
    {
        // With no solver: what the subset refuses is said by lowering alone.
        Z3SolverRunner.SimulateMissingSolver.Value = true;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new VerifiableSubsetAnalyzer());
        return diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Id != "VER104").ToList();
    }

    private static string Shown(IEnumerable<Diagnostic> diags) =>
        string.Join('\n', diags.Select(d => $"{d.Id} {d.Severity.ToString()} line {(d.Location.GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}: {d.GetMessage(CultureInfo.InvariantCulture)}"));

    // Row name, then a member that has the construct. The rows the prover refuses (VER101) are also reported in candidate code.
    public static TheoryData<string, string> Refused() => new()
    {
        { "Spread", "public static int G(ImmutableArray<int> xs) { ImmutableArray<int> ys = [.. xs]; return 1; }" },
        { "EventAssignment", "public static int G(Ev e) { e.Changed += null; return 1; }" },
        { "TypeParameterObjectCreation", "public static int G<T>() where T : new() { var t = new T(); return 1; }" },
        { "SizeOf", "public static int G() => sizeof(long);" },
        { "TypeOf", "public static int G() { var t = typeof(int); return 1; }" },
        { "Utf8String", "public static int G() { var u = \"ab\"u8; return 1; }" },
        { "TranslatedQuery", "public static int G(ImmutableArray<int> xs) { var q = from v in xs where v > 0 select v; return q.Count(); }" },
        { "InterpolatedString", "public static string G(string a) => $\"v={a}\";" },
        { "Loop", "public static int G(int n) { var s = 0; for (var i = 0; i < n && i < 9; i++) { s = i; } return s; }" },
        { "Loop", "public static int G(int n) { var i = 0; while (i < n) { Spec.LoopInvariant(i >= 0, \"x\"); i++; } return i; }" },
        { "Loop", "public static int G(int n) { var i = 0; do { Spec.LoopInvariant(i >= 0, \"x\"); i++; } while (i < n); return i; }" },
        { "Recursion", "public static int G(int n) => n <= 0 ? 0 : G(n - 1);" },
        { "Await", "public static async System.Threading.Tasks.Task<int> G(System.Threading.Tasks.Task<int> t) => await t;" },
        { "Throw", "public static int G(int x) => x < 0 ? throw new Exception() : x;" },
        { "Try", "public static int G() { try { return 1; } finally { } }" },
        { "Lock", "public static int G(string o) { lock (o) { return 1; } }" },
        { "LocalFunction", "public static int G() { int F() => 1; return F(); }" },
        { "DynamicMemberReference", "public static int G(dynamic d) => d.X;" },
        { "ArrayCreation", "public static int G() { var a = new int[] { 1 }; return 1; }" },
        { "AnonymousObjectCreation", "public static int G() { var a = new { X = 1 }; return a.X; }" },
    };

    private static SubsetRow Row(string name) => name == "Recursion" ? SubsetTable.RecursiveMethod : SubsetTable.Operations[name];

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_refused_construct_is_an_error_in_verifiable_code_and_one_warning_in_candidate_code(string name, string member)
    {
        var row = Row(name);
        var proved = await Errors(Program(member));
        Assert.True(proved.Exists(d => d.Id == row.Id && d.Severity == DiagnosticSeverity.Error), name + " in [Verifiable] code:\n" + Shown(proved));
        Assert.DoesNotContain(proved, d => d.Severity == DiagnosticSeverity.Warning && d.Id == "VER101");

        var source = Program(member, "[VerifiableCandidate]");
        var candidate = await Errors(source);
        Assert.DoesNotContain(candidate, d => d.Severity == DiagnosticSeverity.Error);
        var same = candidate.Where(d => d.Id == row.Id).ToList();
        Assert.True(same.Count == 1, name + " in candidate code, one " + row.Id + ":\n" + Shown(candidate));
        Assert.True(same[0].Location.GetLineSpan().StartLinePosition.Line == MemberLine(source), Shown(candidate));
        if (row.Id == "VER101")
        {
            Assert.Contains(row.Reason, same[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains(row.Instead, same[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    // The control of each refused program: the same kind of member without the construct says nothing.
    [Theory]
    [InlineData("[Verifiable]")]
    [InlineData("[VerifiableCandidate]")]
    public async Task The_control_program_says_nothing(string mark)
    {
        var diags = await Errors(Program("public static int G(int n) { var s = 0; for (var i = 0; i < 9; i++) { Spec.Decreases(9 - i, \"x\"); s = i; } return s; }", mark));
        Assert.True(diags.Count == 0, Shown(diags));
    }

    public static TheoryData<string, string> Shapes() => new()
    {
        { "MutableClass", "public class S { }" },
        { "MutableStruct", "public struct S { }" },
        { "SettableProperty", "public sealed record S { public int P { get; set; } }" },
        { "MutableField", "public sealed record S { public int F; }" },
        { "MutableStaticField", "public static class S { public static int F; }" },
        { "Event", "public sealed record S { public event Action? E; }" },
        { "ExternMethod", "public static class S { [System.Runtime.InteropServices.DllImport(\"x\")] public static extern int F(); }" },
        { "AsyncMethod", "public static class S { public static async System.Threading.Tasks.Task F() { } }" },
        { "RefOrOutParameter", "public static class S { public static void F(ref int a) { } }" },
        { "RefReturn", "public static class S { public static ref int F(ref int a) => ref a; }" },
        { "UnsafeMember", "public static class S { public static unsafe void F() { } }" },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task A_refused_declaration_shape_gets_its_id(string shape, string declaration)
    {
        var diags = await Errors(Header + "\n[Verifiable]\n" + declaration + "\n");
        Assert.True(diags.Exists(d => d.Id == SubsetTable.Declarations[shape].Id), shape + ":\n" + Shown(diags));
    }

    [Fact]
    public void Every_refused_declaration_shape_has_a_program()
    {
        var shown = Shapes().Select(row => (string)row[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(SubsetTable.Declarations.Where(r => r.Value.Class == SubsetClass.Refused && !shown.Contains(r.Key)).Select(r => r.Key));
    }

    [Theory]
    [InlineData("[assembly: Verifiable.Contracts.VerifiableCandidate]", "", "")]
    [InlineData("", "[Verifiable.Contracts.VerifiableCandidate]", "")]
    [InlineData("", "", "[Verifiable.Contracts.VerifiableCandidate]")]
    public async Task A_candidate_mark_at_any_level_turns_the_warnings_on(string assembly, string type, string member)
    {
        var diags = await Errors($$"""
            {{assembly}}
            {{type}}
            public static class V
            {
                {{member}}
                public static int G() => sizeof(long);
                [Verifiable.Contracts.Unverifiable]
                public static int Skipped() => sizeof(long);
            }
            """);
        var warning = Assert.Single(diags, d => d.Id == "VER101");
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
    }

    [Fact]
    public async Task Unmarked_code_gets_nothing()
    {
        Assert.Empty(await Errors("public static class V { public static int G() => sizeof(long); }"));
    }
}
