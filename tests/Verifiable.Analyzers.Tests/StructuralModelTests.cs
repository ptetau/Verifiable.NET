using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// One table of what the prover does with each shape of C# type, for each thing it does with a value (#131, step B1):
/// construct it, compare it, copy it with <c>with</c>, deconstruct it, match its properties, test its type. Two things are
/// checked against that table: the analyzer run end to end on a small program (does it refuse with VER101, and why), and
/// <see cref="StructuralModel.Classify"/> (the verdict every call site asks, patterns and deconstruction included since B2). A cell reads <c>ok</c>, <c>n/a</c> (the
/// program does not compile, so the operation does not exist on that shape), or the text a refusal must contain.
/// </summary>
/// <remarks>
/// The table records what the analyzer does today, not what is right. A cell tagged <c>[B3]</c> is a known inconsistency:
/// the behaviour is kept here and a later step (B3 of #131) is to decide it. Set <c>VER131_DUMP</c> to a file path to
/// write what the run observes instead of asserting, which is how a cell is first filled in.
/// </remarks>
public class StructuralModelTests
{
    private const string Ok = "ok";
    private const string NotApplicable = "n/a";

    private enum Op { Construct, Equate, EquateOperator, Copy, Deconstruct, PropertyMatch, TypeTest, PositionalMatch }

    /// <summary>
    /// One cell of the table. <see cref="E2E"/> is what the analyzer does with a small program (<c>ok</c>, <c>n/a</c>, or
    /// text its VER101 must contain); <see cref="Classify"/> is the verdict of <see cref="StructuralModel.Classify"/> when it
    /// differs; <see cref="B3"/> says why a difference, or an odd answer, is a known inconsistency for step B3.
    /// </summary>
    private sealed record Cell(string E2E, string? Classify = null, string? B3 = null);

    /// <summary>A shape: the declarations, how to build one, and the expected cell for each operation.</summary>
    private sealed record Shape(
        string Name,
        string Declarations,
        string Type,
        string New,
        Cell[] Expected,
        string? Library = null,
        string Member = "A")
    {
        /// <summary>
        /// The cell for <paramref name="op"/>. A positional pattern is modelled on tuples only, so on every shape that can be
        /// written as one (it has a <c>Deconstruct</c>) it is refused, and on every other shape it does not compile.
        /// </summary>
        public Cell Cell(Op op) => op == Op.PositionalMatch
            ? (Expected[(int)Op.Deconstruct].E2E == NotApplicable ? No : Refused("only tuple patterns are supported"))
            : Expected[(int)op];
    }

    private static Cell Yes => new(Ok);

    private static Cell No => new(NotApplicable);

    private static Cell Refused(string text, string? classify = null, string? b3 = null) => new(text, classify, b3);

    private static Cell Differs(string e2e, string classify, string b3) => new(e2e, classify, b3);

    private static readonly string LibPlain = """
        namespace LibPlain;
        public sealed record R(int A, int B);
        """;

    private static readonly string LibVerifiable = """
        using Verifiable.Contracts;
        namespace LibVer;
        [Verifiable] public sealed record R(int A, int B);
        """;

    private static readonly Dictionary<string, MetadataReference> Libraries = new();

    private static MetadataReference Library(string name, string source)
    {
        lock (Libraries)
        {
            if (!Libraries.TryGetValue(name, out var reference))
            {
                reference = AnalyzerTestHarness.CompileLibraryReference(source, name);
                Libraries[name] = reference;
            }
            return reference;
        }
    }

    private static Cell[] Row(params Cell[] cells) => cells;

    // Order of cells: Construct, Equate, EquateOperator, Copy, Deconstruct, PropertyMatch, TypeTest (PositionalMatch follows from Deconstruct, see Shape.Cell).
    private const string BoxedStruct = "Reference equality via Equals on non-record class 'Object'";
    private const string ByReference = "is compared by reference";
    private const string OtherAssembly = "is declared in another assembly";
    private const string OwnDeconstruct = "which is not modelled: only a tuple and a record's own Deconstruct are";
    private const string CustomCtor = "has custom logic and cannot be lowered as a pure projection";
    private const string NotStored = "it is not a stored field, so its accessor's effect is not known";

    private static readonly Shape[] Shapes =
    [
        new("SealedRecord", "public sealed record R(int A, int B);", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes, Yes, Yes, Yes)),

        new("UnsealedRecord", "public record R(int A, int B);", "R", "new R(a, b)",
            Row(Yes,
                Refused("is a record class that is not sealed"),
                Refused("is a record class that is not sealed"),
                Refused("the record is not sealed"),
                Yes, Yes, Yes)),

        new("RecordStruct", "public readonly record struct R(int A, int B);", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes, Yes, Yes, Yes)),

        new("Class", "public sealed class R { public int A { get; init; } public int B { get; init; } }", "R", "new R { A = a, B = b }",
            Row(Yes,
                Refused("Reference equality via Equals on non-record class 'R'", classify: ByReference),
                Refused("Reference equality on non-record class 'Object'", classify: ByReference,
                    b3: "the message names 'Object', not the class: the check sees the operands of object's ==, and two checks (the call site and Classify) give two texts"),
                No, No, Yes, Yes)),

        new("Struct", "public struct R { public int A; public int B; }", "R", "new R { A = a, B = b }",
            Row(Yes,
                Differs(BoxedStruct, Ok,
                    "a.Equals(b) on a plain struct is refused because the argument is boxed to object and an object is compared by reference, " +
                    "though the struct's own Equals is what runs; Classify says the struct is fine"),
                No, Yes, No, Yes, Yes)),

        new("StructWithDouble", "public struct R { public double A; public int B; }", "R", "new R { A = a, B = b }",
            Row(Yes,
                Refused(BoxedStruct, classify: "is a struct holding a double or float",
                    b3: "refused for two different reasons: the call site's boxing rule answers first, Classify gives the floating-point rule"),
                No, Yes, No, Yes, Yes)),

        new("ForeignRecord", "", "R", "new R(a, b)",
            Row(Yes,
                Refused(OtherAssembly), Refused(OtherAssembly), Refused(OtherAssembly), Refused(OwnDeconstruct), Yes, Yes),
            Library: "LibPlain"),

        new("ForeignVerifiableRecord", "", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes,
                Refused(OwnDeconstruct, b3: "equality and `with` are field by field for a sealed record of a [Verifiable] library, but its compiler-written Deconstruct is refused: metadata does not mark it as the compiler's"),
                Yes, Yes),
            Library: "LibVer"),

        new("HandWrittenEquals",
            "public sealed record R(int A, int B) { public bool Equals(R? o) => o is not null && A == o.A; public override int GetHashCode() => A; }",
            "R", "new R(a, b)",
            Row(Yes,
                Differs(Ok, "declares its own Equals",
                    "x.Equals(y) is accepted by the prover (the gatekeeper's VER006 stops it, as the type is not [Verifiable]); " +
                    "the same Equals is refused when it is reached through a field, a tuple element or ==, which Classify reports"),
                Refused("declares its own Equals, so '=='", classify: "declares its own Equals, which is not modeled here"),
                Yes, Yes, Yes, Yes)),

        new("HandWrittenOperator",
            "public sealed class R { public int A { get; init; } public int B { get; init; } public static bool operator ==(R? l, R? r) => l is not null && r is not null && l.A == r.A; public static bool operator !=(R? l, R? r) => !(l == r); public override bool Equals(object? o) => o is R r && this == r; public override int GetHashCode() => A; }",
            "R", "new R { A = a, B = b }",
            Row(Yes,
                Differs(Ok, "declares its own Equals", "as for HandWrittenEquals: x.Equals(y) is left to the gatekeeper"),
                Refused("operator '==' is not [Verifiable]", classify: "declares its own operator =="),
                No, No, Yes, Yes)),

        new("HandWrittenCopyConstructor", "public sealed record R(int A, int B) { private R(R o) { A = o.A; B = 0; } }", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Refused("declares its own copy constructor"), Yes, Yes, Yes)),

        new("HandWrittenDeconstruct",
            "public readonly record struct R(int A, int B) { public void Deconstruct(out int b, out int a) { b = B; a = A; } }", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes, Refused(OwnDeconstruct), Yes, Yes)),

        new("HandWrittenInit",
            "public sealed record R(int A) { private int _b; public int B { get => _b; init => _b = Math.Max(0, value); } }",
            "R", "new R(a) { B = b }",
            Row(Differs(NotStored, Ok, "the check is on the member being assigned, so a verdict on the type alone cannot see it"),
                Yes, Yes,
                Differs(NotStored, Ok, "as for Construct: `with` assigns the member, and the verdict is on the type"),
                No, Yes, Yes),
            Member: "B"),

        new("ConstructorBodyClass",
            "public sealed class R { public int A { get; } public int B { get; } public R(int a, int b) { A = a; B = b; } }", "R", "new R(a, b)",
            Row(Refused(CustomCtor, b3: "a constructor of plain assignments is followed for a struct or a record (see StructConstructorBody), never for a class: a class is refused before the body is read"),
                Refused("Reference equality via Equals on non-record class 'R'", classify: ByReference),
                Refused("Reference equality on non-record class 'Object'", classify: ByReference),
                No, No, Yes, Yes)),

        new("ConstructorBranchClass",
            "public sealed class R { public int A { get; } public int B { get; } public R(int a, int b) { if (a > b) { A = b; B = a; } else { A = a; B = b; } } }", "R", "new R(a, b)",
            Row(Refused(CustomCtor),
                Refused("Reference equality via Equals on non-record class 'R'", classify: ByReference),
                Refused("Reference equality on non-record class 'Object'", classify: ByReference),
                No, No, Yes, Yes)),

        new("StructConstructorBody",
            "public struct R { public int A { get; } public int B { get; } public R(int a, int b) { A = a; B = b; } }", "R", "new R(a, b)",
            Row(Differs(Ok, CustomCtor, "Classify refuses a constructor that is not a pure projection; the lowerer then follows its body when it is plain assignments, and accepts"),
                Differs(BoxedStruct, Ok, "as for Struct"),
                No, No, No, Yes, Yes)),

        new("StructConstructorBranch",
            "public struct R { public int A { get; } public int B { get; } public R(int a, int b) { if (a > b) { A = b; B = a; } else { A = a; B = b; } } }", "R", "new R(a, b)",
            Row(Refused("A constructor is followed only when its body is plain", classify: CustomCtor),
                Differs(BoxedStruct, Ok, "as for Struct"),
                No, No, No, Yes, Yes)),

        new("DerivedRecord", "public record Base(int A); public sealed record R(int A, int B) : Base(A);", "R", "new R(a, b)",
            Row(Refused(CustomCtor, b3: "a derived record is refused at construction, though its equality, `with`, deconstruction and property patterns are all modelled"),
                Yes, Yes, Yes, Yes, Yes, Yes)),
    ];

    private static string Wrap(Shape shape, string method)
    {
        var usings = shape.Library is null ? "" : $"using {shape.Library};\n";
        return $$"""
            using System;
            using Verifiable.Contracts;
            {{usings}}namespace Sample;
            {{shape.Declarations}}
            [Verifiable]
            public static class X
            {
                {{method}}
            }
            """;
    }

    private static string Program(Shape shape, Op op)
    {
        var t = shape.Type;
        return op switch
        {
            Op.Construct => Wrap(shape, $"public static int M(int a, int b) {{ var v = {shape.New}; return a; }}"),
            Op.Equate => Wrap(shape, $"public static bool M({t} x, {t} y) {{ return x.Equals(y); }}"),
            Op.EquateOperator => Wrap(shape, $"public static bool M({t} x, {t} y) {{ return x == y; }}"),
            Op.Copy => Wrap(shape, $"public static int M({t} x, int a) {{ var y = x with {{ {shape.Member} = a }}; return a; }}"),
            Op.Deconstruct => Wrap(shape, $"public static int M({t} x) {{ var (p, q) = x; return 0; }}"),
            Op.PropertyMatch => Wrap(shape, $"public static bool M({t} x) {{ return x is {{ {shape.Member}: 1 }}; }}"),
            Op.TypeTest => Wrap(shape, $"public static bool M({t} x) {{ return x is {t}; }}"),
            Op.PositionalMatch => Wrap(shape, $"public static bool M({t} x) {{ return x is (1, _); }}"),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }

    private static CSharpCompilation Compile(Shape shape, string source)
    {
        var extra = new List<MetadataReference>();
        if (shape.Library == "LibPlain") extra.Add(Library("LibPlain", LibPlain));
        if (shape.Library == "LibVer") extra.Add(Library("LibVer", LibVerifiable));
        return CSharpCompilation.Create(
            "StructuralModelProbe",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            AnalyzerTestHarness.CollectDefaultReferences(extra),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static async Task<string> RunAnalyzer(Shape shape, Op op)
    {
        var source = Program(shape, op);
        if (Compile(shape, source).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return NotApplicable;
        }
        var extra = shape.Library switch
        {
            "LibPlain" => new[] { Library("LibPlain", LibPlain) },
            "LibVer" => new[] { Library("LibVer", LibVerifiable) },
            _ => Array.Empty<MetadataReference>(),
        };
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extra, null, null, new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        if (diags.FirstOrDefault(d => d.Id == "VER101") is { } refusal)
        {
            return Flatten(refusal.GetMessage());
        }
        return Ok;
    }

    /// <summary>The refusal's own text: the "Reason:" paragraph of a diagnostic, on one line.</summary>
    private static string Flatten(string message)
    {
        var at = message.IndexOf("Reason:", StringComparison.Ordinal);
        var text = at >= 0 ? message.Substring(at + "Reason:".Length) : message;
        var fix = text.IndexOf("\nFix:", StringComparison.Ordinal);
        if (fix >= 0) text = text.Substring(0, fix);
        return string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())).Trim();
    }

    private static string ClassifyCell(Shape shape, Op op)
    {
        var compilation = Compile(shape, Program(shape, Op.Construct));
        var type = compilation.GetTypeByMetadataName(shape.Library switch
        {
            "LibPlain" => "LibPlain.R",
            "LibVer" => "LibVer.R",
            _ => "Sample.R",
        })!;
        var types = new SmtTypeSystem(useBitVec: false);
        types.GetSort(type);
        var verdict = new StructuralModel(compilation, types).Classify(type);
        var v = op switch
        {
            Op.Construct => verdict.Construct,
            Op.Equate => verdict.Equate,
            Op.EquateOperator => verdict.EquateViaOperator,
            Op.Copy => verdict.Copy,
            Op.Deconstruct => verdict.Deconstruct,
            Op.PropertyMatch => verdict.PropertyMatch,
            Op.TypeTest => verdict.TypeTest,
            Op.PositionalMatch => verdict.PositionalMatch,
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
        return v.IsModelled ? Ok : v.Reason!;
    }

    public static IEnumerable<object[]> Cells() =>
        from shape in Shapes
        from op in Enum.GetValues<Op>()
        select new object[] { shape.Name, op.ToString() };

    private static void AssertCell(string expected, string actual, string what, string where)
    {
        var good = expected is Ok or NotApplicable ? actual == expected : actual.Contains(expected, StringComparison.Ordinal);
        Assert.True(good, $"{where}: {what} should be '{expected}' but is '{actual}'");
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task Table_MatchesTheAnalyzerAndTheVerdict(string shapeName, string opName)
    {
        var shape = Shapes.Single(s => s.Name == shapeName);
        var op = Enum.Parse<Op>(opName);
        var cell = shape.Cell(op);
        var where = $"{shape.Name} / {op}";

        AssertCell(cell.E2E, await RunAnalyzer(shape, op), "the analyzer", where);
        if (cell.E2E != NotApplicable)
        {
            AssertCell(cell.Classify ?? cell.E2E, ClassifyCell(shape, op), "Classify", where);
        }
    }

    [Fact]
    public void Table_FlagsEveryDisagreementBetweenTheAnalyzerAndTheVerdict()
    {
        foreach (var shape in Shapes)
        {
            foreach (var op in Enum.GetValues<Op>())
            {
                var cell = shape.Cell(op);
                var analyzerAccepts = cell.E2E == Ok;
                var verdictAccepts = (cell.Classify ?? cell.E2E) == Ok;
                if (cell.E2E != NotApplicable && analyzerAccepts != verdictAccepts)
                {
                    Assert.True(cell.B3 is { Length: > 0 }, $"{shape.Name} / {op}: the analyzer and Classify disagree, so the cell needs a B3 note.");
                }
            }
        }
    }

    [Fact]
    public void Table_CoversEveryOperationForEveryShape()
    {
        Assert.All(Shapes, s => Assert.Equal(Enum.GetValues<Op>().Length - 1, s.Expected.Length));
        Assert.Equal(Shapes.Length, Shapes.Select(s => s.Name).Distinct().Count());
    }

    [Fact]
    public void Classify_IsMemoizedPerType()
    {
        var shape = Shapes[0];
        var compilation = Compile(shape, Program(shape, Op.Construct));
        var type = compilation.GetTypeByMetadataName("Sample.R")!;
        var model = new StructuralModel(compilation, new SmtTypeSystem(useBitVec: false));
        Assert.Same(model.Classify(type), model.Classify(type));
    }

    [Fact]
    public void Classify_ReportsPositionalPatternsAsTupleOnly()
    {
        var compilation = Compile(Shapes[0], Program(Shapes[0], Op.Construct));
        var model = new StructuralModel(compilation, new SmtTypeSystem(useBitVec: false));
        var tuple = (INamedTypeSymbol)compilation.CreateTupleTypeSymbol(
            ImmutableArray.Create<ITypeSymbol>(compilation.GetSpecialType(SpecialType.System_Int32), compilation.GetSpecialType(SpecialType.System_Int32)));
        model.Types.GetSort(tuple);
        Assert.True(model.Classify(tuple).PositionalMatch.IsModelled);
        Assert.True(model.Classify(tuple).Deconstruct.IsModelled);

        var record = compilation.GetTypeByMetadataName("Sample.R")!;
        model.Types.GetSort(record);
        Assert.Contains("only tuple patterns", model.Classify(record).PositionalMatch.Reason);
    }

    [Fact]
    public async Task TypeTestAgainstADerivedRecord_IsRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            namespace Sample;
            public record Base(int A);
            public sealed record Derived(int A, int B) : Base(A);
            [Verifiable]
            public static class X
            {
                public static bool M(Base b) { Spec.Requires(b != null); return b is Derived; }
            }
            """, new VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("Unsupported type pattern"));
    }

    [Fact]
    public async Task PositionalPatternOnARecord_IsRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            namespace Sample;
            public sealed record R(int A, int B);
            [Verifiable]
            public static class X
            {
                public static bool M(R r) { Spec.Requires(r != null); return r is (1, _); }
            }
            """, new VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("only tuple patterns are supported"));
    }

    [Fact]
    public async Task Dump()
    {
        if (Environment.GetEnvironmentVariable("VER131_DUMP") is not { Length: > 0 } path)
        {
            return;
        }
        var lines = new List<string>();
        foreach (var shape in Shapes)
        {
            foreach (var op in Enum.GetValues<Op>())
            {
                var e2e = await RunAnalyzer(shape, op);
                var classify = e2e == NotApplicable ? NotApplicable : ClassifyCell(shape, op);
                lines.Add($"{shape.Name} | {op} | E2E: {e2e} | CLASSIFY: {classify}");
            }
        }
        File.WriteAllLines(path, lines);
    }
}
