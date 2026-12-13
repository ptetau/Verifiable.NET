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
/// Since B3 of #131 the call sites take the verdict and its text from <see cref="StructuralModel.Classify"/>. Where the
/// analyzer and the verdict still differ, the cell has a note saying why that is by design: a check on the member a
/// <c>new</c> or <c>with</c> assigns, a constructor body the lowerer follows, a verified <c>Equals</c> a direct call runs.
/// Set <c>VER131_DUMP</c> to a file path to write what the run observes instead of asserting.
/// </remarks>
public class StructuralModelTests
{
    private const string Ok = "ok";
    private const string NotApplicable = "n/a";

    private enum Op { Construct, Equate, EquateOperator, Copy, Deconstruct, PropertyMatch, TypeTest, PositionalMatch }

    /// <summary>
    /// One cell of the table. <see cref="E2E"/> is what the analyzer does with a small program (<c>ok</c>, <c>n/a</c>, or
    /// text its VER101 must contain); <see cref="Classify"/> is the verdict of <see cref="StructuralModel.Classify"/> when it
    /// differs; <see cref="Note"/> says why such a difference is by design.
    /// </summary>
    private sealed record Cell(string E2E, string? Classify = null, string? Note = null);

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
        /// The cell for <paramref name="op"/>. A positional pattern calls the same <c>Deconstruct</c> as
        /// <c>var (p, q) = x</c> (#203), so it is modelled, refused or not compiled exactly where deconstruction is.
        /// </summary>
        public Cell Cell(Op op) => op == Op.PositionalMatch ? Expected[(int)Op.Deconstruct] : Expected[(int)op];
    }

    private static Cell Yes => new(Ok);

    private static Cell No => new(NotApplicable);

    private static Cell Refused(string text, string? classify = null) => new(text, classify);

    private static Cell Differs(string e2e, string classify, string note) => new(e2e, classify, note);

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
    private const string ByReference = "'R' is compared by reference";
    private const string OtherAssembly = "is declared in another assembly";
    private const string OwnDeconstruct = "which is not modelled: only a tuple and a record's own Deconstruct are";
    private const string CustomCtor = "has custom logic and cannot be lowered as a pure projection";
    private const string UnverifiedEquals = "'R' declares its own Equals, which is not [Verifiable], so its body is not proved";
    private const string RunsOnlyDirectly = "'R' declares its own Equals, which the prover runs only where it is called directly";

    /// <summary>A constructor the verdict refuses as a projection, and the lowerer follows because its body is plain assignments.</summary>
    private const string FollowedBody =
        "Classify judges the type by its constructors and refuses one that is not a pure projection, with a conditional verdict; " +
        "the lowerer then follows the body of the constructor this `new` calls, which is plain assignments";

    /// <summary>
    /// A hand-written constructor of a type that is not <c>[Verifiable]</c>, and whose body does more than store its
    /// parameters, is code that was not checked, so nothing may rely on it (#315): the <c>new</c> is refused.
    /// </summary>
    private const string UncheckedCtor = "The constructor 'R.R(int, int)' is not [Verifiable] code, so it was not checked";

    /// <summary>A hand-written accessor of a type that is not <c>[Verifiable]</c> (#316).</summary>
    private static string UncheckedAccessor(string accessor) => $"'R.B.{accessor}' is not [Verifiable] code, so it was not checked";

    /// <summary>A verified hand-written Equals, which a direct call runs.</summary>
    private const string CalledDirectly =
        "a hand-written Equals is user code: the verdict refuses it for every route (a field, a tuple element, a collection) " +
        "with a conditional verdict, and a direct call x.Equals(y) to the verified method runs it";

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
            Row(Yes, Refused(ByReference), Refused(ByReference), No, No, Yes, Yes)),

        // ValueType.Equals compares the fields, each with its own Equals (#131).
        new("Struct", "public struct R { public int A; public int B; }", "R", "new R { A = a, B = b }",
            Row(Yes, Yes, No, Yes, No, Yes, Yes)),

        new("StructWithDouble", "public struct R { public double A; public int B; }", "R", "new R { A = a, B = b }",
            Row(Yes, Refused("is a struct holding a double or float"), No, Yes, No, Yes, Yes)),

        new("StructWithClassField", "public sealed class C { public int V { get; init; } } public struct R { public C A; public int B; }", "R", "new R { A = null!, B = b }",
            Row(Yes, Refused("field 'A': 'C' is compared by reference"), No, Yes, No, Yes, Yes),
            Member: "B"),

        // The library is not [Verifiable], so its build does not record the constructor as checked and nothing may rely on
        // it (#250): it may throw. The verdict is on the record's shape, which is the compiler's.
        new("ForeignRecord", "", "R", "new R(a, b)",
            Row(Differs("does not record it as checked", Ok, "the constructor is code of an assembly that does not record it as checked (#250); the verdict is on the type's shape"),
                Refused(OtherAssembly), Refused(OtherAssembly), Refused(OtherAssembly), Refused(OwnDeconstruct), Yes, Yes),
            Library: "LibPlain"),

        // The library exports that equality, `with` and Deconstruct are the compiler's.
        new("ForeignVerifiableRecord", "", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes, Yes, Yes, Yes),
            Library: "LibVer"),

        new("HandWrittenEquals",
            "public sealed record R(int A, int B) { public bool Equals(R? o) => o is not null && A == o.A; public override int GetHashCode() => A; }",
            "R", "new R(a, b)",
            Row(Yes, Refused(UnverifiedEquals), Refused(UnverifiedEquals), Yes, Yes, Yes, Yes)),

        new("VerifiedHandWrittenEquals",
            "[Verifiable] public sealed record R(int A, int B) { public bool Equals(R? o) => o is not null && A == o.A; public override int GetHashCode() => A; }",
            "R", "new R(a, b)",
            Row(Yes,
                Differs(Ok, RunsOnlyDirectly, CalledDirectly),
                Refused("and == on a record class compares the references before it calls Equals"),
                Yes, Yes, Yes, Yes)),

        new("VerifiedHandWrittenEqualsStruct",
            "[Verifiable] public readonly record struct R(int A, int B) { public bool Equals(R o) => A == o.A; public override int GetHashCode() => A; }",
            "R", "new R(a, b)",
            Row(Yes,
                Differs(Ok, RunsOnlyDirectly, CalledDirectly),
                Differs(Ok, RunsOnlyDirectly, "a record struct's == is its Equals, so x == y runs the verified method too; a tuple element does not"),
                Yes, Yes, Yes, Yes)),

        new("HandWrittenOperator",
            "public sealed class R { public int A { get; init; } public int B { get; init; } public static bool operator ==(R? l, R? r) => l is not null && r is not null && l.A == r.A; public static bool operator !=(R? l, R? r) => !(l == r); public override bool Equals(object? o) => o is R r && this == r; public override int GetHashCode() => A; }",
            "R", "new R { A = a, B = b }",
            Row(Yes,
                Refused(UnverifiedEquals),
                Refused("'R' declares its own operator ==, which is not [Verifiable]"),
                No, No, Yes, Yes)),

        new("HandWrittenCopyConstructor", "public sealed record R(int A, int B) { private R(R o) { A = o.A; B = 0; } }", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Refused("declares its own copy constructor"), Yes, Yes, Yes)),

        new("HandWrittenDeconstruct",
            "public readonly record struct R(int A, int B) { public void Deconstruct(out int b, out int a) { b = B; a = A; } }", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes, Refused(OwnDeconstruct), Yes, Yes)),

        // By design: an `init` body is checked on the member that a `new` or `with` assigns, which the verdict on the type cannot see.
        new("HandWrittenInit",
            "public sealed record R(int A) { private int _b; public int B { get => _b; init => _b = Math.Max(0, value); } }",
            "R", "new R(a) { B = b }",
            Row(Differs(UncheckedAccessor("init"), Ok, "the check is on the member being assigned (see StructuralModel's remarks), so the verdict on the type is ok"),
                Yes, Yes,
                Differs(UncheckedAccessor("init"), Ok, "as for Construct: `with` assigns the member, and the verdict is on the type"),
                No,
                Differs(UncheckedAccessor("get"), Ok, "the pattern reads the member through its hand-written getter, which was not checked (#250)"),
                Yes),
            Member: "B"),

        new("ConstructorBodyClass",
            "public sealed class R { public int A { get; } public int B { get; } public R(int a, int b) { A = a; B = b; } }", "R", "new R(a, b)",
            Row(Differs(Ok, CustomCtor, FollowedBody), Refused(ByReference), Refused(ByReference), No, No, Yes, Yes)),

        new("ConstructorBranchClass",
            "public sealed class R { public int A { get; } public int B { get; } public R(int a, int b) { if (a > b) { A = b; B = a; } else { A = a; B = b; } } }", "R", "new R(a, b)",
            Row(Refused(UncheckedCtor, classify: CustomCtor), Refused(ByReference), Refused(ByReference), No, No, Yes, Yes)),

        new("StructConstructorBody",
            "public struct R { public int A { get; } public int B { get; } public R(int a, int b) { A = a; B = b; } }", "R", "new R(a, b)",
            Row(Differs(Ok, CustomCtor, FollowedBody), Yes, No, No, No, Yes, Yes)),

        new("StructConstructorBranch",
            "public struct R { public int A { get; } public int B { get; } public R(int a, int b) { if (a > b) { A = b; B = a; } else { A = a; B = b; } } }", "R", "new R(a, b)",
            Row(Refused(UncheckedCtor, classify: CustomCtor), Yes, No, No, No, Yes, Yes)),

        // The base call passes A through to the base parameter of the same name, so every field is the argument named like it.
        new("DerivedRecord", "public record Base(int A); public sealed record R(int A, int B) : Base(A);", "R", "new R(a, b)",
            Row(Yes, Yes, Yes, Yes, Yes, Yes, Yes)),

        new("DerivedRecordReordered", "public record Base(int A); public sealed record R(int A, int B) : Base(B);", "R", "new R(a, b)",
            Row(Refused(CustomCtor), Yes, Yes, Yes, Yes, Yes, Yes)),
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

    private static OperationVerdict Verdict(Shape shape, Op op)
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
        return v;
    }

    private static string ClassifyCell(Shape shape, Op op) => Verdict(shape, op) is { IsModelled: false } v ? v.Reason! : Ok;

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
                    Assert.True(cell.Note is { Length: > 0 }, $"{shape.Name} / {op}: the analyzer and Classify disagree, so the cell needs a note saying why.");
                }
            }
        }
    }

    [Theory]
    [InlineData("ConstructorBodyClass", "Construct", true)]
    [InlineData("StructConstructorBody", "Construct", true)]
    [InlineData("ConstructorBranchClass", "Construct", true)]
    [InlineData("VerifiedHandWrittenEquals", "Equate", true)]
    [InlineData("VerifiedHandWrittenEquals", "EquateOperator", false)]
    [InlineData("VerifiedHandWrittenEqualsStruct", "Equate", true)]
    [InlineData("VerifiedHandWrittenEqualsStruct", "EquateOperator", true)]
    [InlineData("HandWrittenEquals", "Equate", false)]
    [InlineData("HandWrittenOperator", "EquateOperator", false)]
    [InlineData("Class", "EquateOperator", false)]
    public void Classify_MarksARefusalTheCallSiteMayStillLift(string shapeName, string opName, bool conditional)
    {
        var verdict = Verdict(Shapes.Single(s => s.Name == shapeName), Enum.Parse<Op>(opName));
        Assert.False(verdict.IsModelled);
        Assert.Equal(conditional, verdict.Conditional);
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
    public void Classify_ReportsPositionalPatternsAsDeconstruction()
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
        Assert.True(model.Classify(record).PositionalMatch.IsModelled);
        Assert.Equal(model.Classify(record).Deconstruct, model.Classify(record).PositionalMatch);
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
    public async Task PositionalPatternOnARecord_ReadsItsDeconstruct()
    {
        // #203: the pattern calls the record's own Deconstruct, so it is modelled as `var (p, q) = r` is.
        var diags = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            namespace Sample;
            public sealed record R(int A, int B);
            [Verifiable]
            public static class X
            {
                public static bool M(R r) { Spec.Requires(r != null); Spec.Ensures<bool>(b => b == (r.A == 1)); return r is (1, _); }
            }
            """, new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
    }

    private static readonly string LibDeconstruct = """
        using Verifiable.Contracts;
        namespace LibDec;
        [Verifiable] public sealed record R(int B, int A);
        [Verifiable] public readonly record struct S(int A, int B);
        [Verifiable] public sealed record H(int A, int B) { public void Deconstruct(out int b, out int a) { b = B; a = A; } }
        """;

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeWithLibDeconstruct(string method) =>
        await AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using Verifiable.Contracts;
            using LibDec;
            namespace Sample;
            [Verifiable]
            public static class X
            {
                {{method}}
            }
            """, [Library("LibDec", LibDeconstruct)], null, null, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer());

    [Fact]
    public async Task ForeignRecordDeconstruct_ReadsEachPartByName_WhenTheLibrarySaysItIsTheCompilers()
    {
        // R(int B, int A): the first part is B, whatever order the fields are stored in.
        var proved = await AnalyzeWithLibDeconstruct("""
            public static int First(R r) { Spec.Requires(r != null); Spec.Ensures<int>(x => x == r.B); var (p, q) = r; return p; }
            public static int Second(S s) { Spec.Ensures<int>(x => x == s.B); var (p, q) = s; return q; }
            """);
        Assert.DoesNotContain(proved, d => d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);

        var wrong = await AnalyzeWithLibDeconstruct("""
            public static int First(R r) { Spec.Requires(r != null); Spec.Ensures<int>(x => x == r.A); var (p, q) = r; return p; }
            """);
        Assert.Contains(wrong, d => d.Id == "VER102");
    }

    [Fact]
    public async Task ForeignHandWrittenDeconstruct_IsRefused()
    {
        var diags = await AnalyzeWithLibDeconstruct("""
            public static int First(H h) { Spec.Requires(h != null); var (p, q) = h; return p; }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains(OwnDeconstruct));
        var pattern = await AnalyzeWithLibDeconstruct("""
            public static bool First(H h) { Spec.Requires(h != null); return h is (1, _); }
            """);
        Assert.Contains(pattern, d => d.Id == "VER101" && d.GetMessage().Contains(OwnDeconstruct));
    }

    [Fact]
    public async Task ForeignRecordPositionalPattern_ReadsEachPartByName()
    {
        // #203: R(int B, int A) of a [Verifiable] library: the pattern's first part is B.
        var proved = await AnalyzeWithLibDeconstruct("""
            public static bool First(R r) { Spec.Requires(r != null); Spec.Ensures<bool>(x => x == (r.B == 1)); return r is (1, _); }
            public static bool Second(S s) { Spec.Ensures<bool>(x => x == (s.B > 0)); return s is (_, > 0); }
            """);
        Assert.DoesNotContain(proved, d => d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);

        var wrong = await AnalyzeWithLibDeconstruct("""
            public static bool First(R r) { Spec.Requires(r != null); Spec.Ensures<bool>(x => x == (r.A == 1)); return r is (1, _); }
            """);
        Assert.Contains(wrong, d => d.Id == "VER102");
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
