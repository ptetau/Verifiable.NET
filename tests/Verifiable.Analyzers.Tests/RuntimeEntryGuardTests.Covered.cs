using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The entry guard does not walk again what a construction check read (#366): at a class that passes <see cref="RuledShape"/>
/// it drops the checks that class's own construction ran, and nothing else. A type marked <c>[Serializable]</c> does not pass,
/// so the same program with that attribute has the guard that walks everything: the two must refuse the same values.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    /// <summary>Stands before each type with a rule: empty, or <c>[Serializable]</c> for the guard that walks everything.</summary>
    private const string Mark = "/*walk*/";

    private const string CoveredTypes = """
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        [TypeAlias<int>("Above zero.")]
        public readonly partial record struct Pos
        {
            public static bool IsValid(int value) => value > 0;
        }
        [Verifiable]
        public enum Color { Red = 1, Green = 2 }
        public sealed record Tag(int N);
        public sealed record Line(Tag Tag, Pos P);
        [Verifiable]
        public sealed record Odd(int N)
        {
            [Invariant("Odd.")] public bool IsOdd => N % 2 == 1;
        }
        public readonly record struct Plain(Pos P);
        /*walk*/[Verifiable]
        public readonly partial record struct St
        {
            [System.Text.Json.Serialization.JsonConstructor]
            public St(Tag tag, Pos p, int n) { Tag = tag; P = p; N = n; VerifiableEntry.Built(this); }
            public Tag Tag { get; }
            public Pos P { get; }
            public int N { get; }
            [Invariant("Not negative.")] public bool NotNegative() => N >= 0;
        }
        /*walk*/[Verifiable]
        public sealed partial record Inner
        {
            public Inner(Tag tag, Pos p, Color c, ImmutableArray<Pos> xs, Line line, St s, int n)
            {
                Tag = tag; P = p; C = c; Xs = xs; Line = line; S = s; N = n;
                VerifiableEntry.Built(this);
            }
            public Tag Tag { get; }
            public Pos P { get; }
            public Color C { get; }
            public ImmutableArray<Pos> Xs { get; }
            public Line Line { get; }
            public St S { get; }
            public int N { get; }
            [Invariant("Not negative.")] public bool NotNegative() => N >= 0;
        }
        /*walk*/[Verifiable]
        public sealed partial record Outer
        {
            public Outer(Inner one, Inner? maybe, Line line, St s, (Pos, int) pair, ImmutableArray<Inner> items, int n)
            {
                One = one; Maybe = maybe; Line = line; S = s; Pair = pair; Items = items; N = n;
                VerifiableEntry.Built(this);
            }
            public Inner One { get; }
            public Inner? Maybe { get; }
            public Line Line { get; }
            public St S { get; }
            public (Pos, int) Pair { get; }
            public ImmutableArray<Inner> Items { get; }
            public Line? Free { get; init; }
            public Odd? Extra { get; init; }
            public int N { get; }
            [Invariant("Not negative.")] public bool NotNegative() => N >= 0;
        }
        /// <summary>Its constructor lets it out, then goes on changing it.</summary>
        public sealed class Box
        {
            public Box(int n, Action<Box> seen) { N = n; seen(this); N = -1; }
            public Box(int n) { N = n; }
            public int N { get; }
        }
        /*walk*/[Verifiable]
        public sealed partial record Boxed
        {
            public Boxed(Box box) { Box = box; VerifiableEntry.Built(this); }
            public Box Box { get; }
            [Invariant("Above zero.")] public bool Above() => Box.N > 0;
        }
        /*walk*/[Verifiable]
        public sealed partial record Far
        {
            [System.Text.Json.Serialization.JsonConstructor]
            public Far(Tag tag, Lib.LibBox box, Lib.LibPos pos) { Tag = tag; Box = box; Pos = pos; VerifiableEntry.Built(this); }
            public Tag Tag { get; }
            public Lib.LibBox Box { get; }
            public Lib.LibPos Pos { get; }
            [System.Text.Json.Serialization.JsonInclude] public Odd? Written { get; private init; }
            [System.Text.Json.Serialization.JsonInclude] public Odd? Kept { get; }
            [Invariant("Present.")] public bool Present() => Tag is not null;
        }
        [Verifiable]
        public static partial class Target
        {
            public static int Boxes(Boxed b)
            {
                VerifiableEntry.Boxes(b);
                return 1;
            }
            public static int Away(Far far)
            {
                VerifiableEntry.Away(far);
                return 1;
            }
            public static int Run(Outer o)
            {
                VerifiableEntry.Run(o);
                return 1;
            }
        }

        """;

    private static string Walking(string source, bool everything) =>
        source.Replace(Mark, everything ? "[Serializable] " : string.Empty, StringComparison.Ordinal);

    /// <summary>A value built of parts, and every way to break one leaf of it that unproved code has without reflection.</summary>
    private sealed record Value(string Good, IReadOnlyList<string> Bad)
    {
        public static Value Of(string good, params string[] bad) => new(good, bad);

        public static Value Composed(Func<string[], string> make, IEnumerable<string> own, params Value[] parts)
        {
            var good = parts.Select(p => p.Good).ToArray();
            var bad = own.ToList();
            for (var i = 0; i < parts.Length; i++)
            {
                bad.AddRange(parts[i].Bad.Select(b => make(good.Select((g, j) => j == i ? b : g).ToArray())));
            }

            return new(make(good), bad);
        }
    }

    private static List<string> BrokenValues()
    {
        var pos = Value.Of("new Pos(1)", "default");
        var tag = Value.Of("new Tag(1)", "null!");
        var color = Value.Of("Color.Red", "(Color)9");
        var number = Value.Of("0", "-1");
        var xs = Value.Of("ImmutableArray.Create(new Pos(1))", "default", "ImmutableArray.Create(new Pos[1])");
        var line = Value.Composed(a => $"new Line({a[0]}, {a[1]})", ["null!"], tag, pos);
        var st = Value.Composed(a => $"new St({a[0]}, {a[1]}, {a[2]})", ["default"], tag, pos, number);
        var inner = Value.Composed(a => $"new Inner({string.Join(", ", a)})", ["null!"], tag, pos, color, xs, line, st, number);
        var maybe = inner with { Bad = inner.Bad.Where(b => !string.Equals(b, "null!", StringComparison.Ordinal)).ToList() };
        var pair = Value.Composed(a => $"({a[0]}, {a[1]})", ["default"], pos, Value.Of("0"));
        var items = Value.Composed(a => $"ImmutableArray.CreateRange(new Inner[] {{ {a[0]} }})", ["default", "ImmutableArray.CreateRange(new Inner[1])"], inner);
        var outer = Value.Composed(a => $"new Outer({string.Join(", ", a)})", ["null!"], inner, maybe, line, st, pair, items, number);
        var free = line.Bad.Where(b => !string.Equals(b, "null!", StringComparison.Ordinal)).Select(b => $"{outer.Good} with {{ Free = {b} }}");
        return [outer.Good, .. outer.Bad, .. free, $"{outer.Good} with {{ Extra = new Odd(2) }}"];
    }

    private static readonly string[] OtherRoutes =
    [
        "Target.Boxes(new Boxed(new Box(1)))",
        "Target.Boxes(Leaked())",
        "Target.Away(new Far(new Tag(1), new Lib.LibBox(1), new Lib.LibPos(1)))",
        "Target.Away(new Far(new Tag(1), null!, new Lib.LibPos(1)))",
        "Target.Away(new Far(new Tag(1), new Lib.LibBox(1), default))",
        "Target.Away(Read(\"{\\\"Tag\\\":{\\\"N\\\":1},\\\"Box\\\":{\\\"N\\\":1},\\\"Pos\\\":1,\\\"Written\\\":{\\\"N\\\":2}}\"))",
        "Target.Away(Read(\"{\\\"Tag\\\":{\\\"N\\\":1},\\\"Box\\\":{\\\"N\\\":1},\\\"Pos\\\":1,\\\"Kept\\\":{\\\"N\\\":2}}\"))",
    ];

    private const string LibraryTypes = """
        using Verifiable.Contracts;
        namespace Lib;
        [TypeAlias<int>("Above zero.")]
        public readonly partial record struct LibPos
        {
            public static bool IsValid(int value) => value > 0;
        }
        [Verifiable]
        public sealed partial record LibBox
        {
            public LibBox(int n) { N = n; VerifiableEntry.Built(this); }
            public int N { get; }
            [Invariant("Above zero.")] public bool Above() => N > 0;
        }
        [Verifiable]
        public sealed partial record LibFlag
        {
            public LibFlag(bool ok) { Ok = ok; VerifiableEntry.Built(this); }
            [Invariant("Set.")] public bool Ok { get; }
        }
        """;

    private static CSharpCompilation Compile(string source, MetadataReference library)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: [Symbol]);
        var compilation = CSharpCompilation.Create(
            "EntryGuards",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Target.cs")],
            AnalyzerTestHarness.CollectDefaultReferences([library]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse,
            optionsProvider: AnalyzerTestHarness.GeneratorOptions(NoProperties));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        return (CSharpCompilation)updated;
    }

    /// <summary>A class of another assembly is asked whole, also as a part of a class that stops.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Covered_ATypeOfAnotherAssemblyIsAskedWhole(bool asSource)
    {
        var library = asSource
            ? AnalyzerTestHarness.CompileLibrarySourceReference(LibraryTypes, "CoveredLibrary")
            : AnalyzerTestHarness.CompileLibraryReference(LibraryTypes, "CoveredLibrary", buildProperties: null, generators: null);
        const string source = "using Verifiable.Contracts;\n" +
            "[Verifiable] public sealed partial record Holder { public Holder(Lib.LibBox box, Lib.LibPos pos, Lib.LibFlag flag) { Box = box; Pos = pos; Flag = flag; VerifiableEntry.Built(this); } " +
            "public Lib.LibFlag Flag { get; } " +
            "public Lib.LibBox Box { get; } public Lib.LibPos Pos { get; } [Invariant(\"Present.\")] public bool Present() => Box is not null; }\n" +
            "[Verifiable] public static partial class Target { public static int Run(Holder h, Lib.LibBox box) { VerifiableEntry.Run(h, box); return 1; } }\n";

        var compilation = Compile(source, library);

        AssertPasses(compilation, "Holder");
        var guard = string.Concat(GuardFiles(compilation));
        var rules = guard.Split("v.Above()").Length - 1;
        Assert.True(rules == 2 && guard.Contains("Lib.LibPos.IsValid", StringComparison.Ordinal), guard);
        // A rule that only reads what the compiler stored: it could be followed, and is still asked of another assembly's type.
        Assert.True(guard.Contains("v.Ok", StringComparison.Ordinal), guard);
    }

    private static Assembly LoadAssembly(byte[] image, byte[] library)
    {
        var context = TestLoadContexts.Create("entry");
        context.LoadFromStream(new MemoryStream(library));
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        return context.LoadFromStream(new MemoryStream(image));
    }

    private static string Outcome(Assembly assembly, int number)
    {
        try
        {
            assembly.GetType("Probe")!.GetMethod("Case" + number.ToString(CultureInfo.InvariantCulture), BindingFlags.Public | BindingFlags.Static)!.Invoke(obj: null, parameters: null);
            return "passed";
        }
        catch (TargetInvocationException ex) when (ex.InnerException is PreconditionViolationException broken)
        {
            return "guard: " + broken.Because;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException refused)
        {
            return "constructor: " + refused.Message;
        }
    }

    [Fact]
    public void Covered_BreakingOneLeafAtATime_TheGuardRefusesExactlyWhatTheFullWalkRefuses()
    {
        var values = BrokenValues().Select(v => $"Target.Run({v})").ToList();
        values.AddRange(OtherRoutes);
        var probe = "public static class Probe {\n" +
            "static Boxed Leaked() { Boxed? h = null; _ = new Box(1, b => h = new Boxed(b)); return h!; }\n" +
            "static Far Read(string json) => System.Text.Json.JsonSerializer.Deserialize<Far>(json)!;\n" +
            string.Concat(values.Select((v, i) => string.Create(CultureInfo.InvariantCulture, $"public static int Case{i}() => {v};\n"))) + "}\n";
        using var image = new MemoryStream();
        Assert.True(AnalyzerTestHarness.LibraryCompilation(LibraryTypes, "CoveredLibrary", buildProperties: null, generators: null, extraReferences: null).Emit(image).Success);
        var library = MetadataReference.CreateFromImage(image.ToArray());
        var walk = Compile(Walking(CoveredTypes + probe, everything: true), library);
        var stop = Compile(Walking(CoveredTypes + probe, everything: false), library);
        AssertPasses(stop, "Outer", "Inner", "Far");
        var walked = LoadAssembly(Emit(walk), image.ToArray());
        var stopped = LoadAssembly(Emit(stop), image.ToArray());

        var expected = values.Select((v, i) => v + " => " + Outcome(walked, i)).ToList();
        var actual = values.Select((v, i) => v + " => " + Outcome(stopped, i)).ToList();

        Assert.Equal(expected, actual);
        Assert.EndsWith("=> passed", expected[0], StringComparison.Ordinal);
        Assert.True(expected.Where(line => line.Contains("=> guard: ", StringComparison.Ordinal)).Skip(15).Any(), string.Join('\n', expected));
        Assert.NotEqual(string.Concat(GuardFiles(walk)), string.Concat(GuardFiles(stop)), StringComparer.Ordinal);
    }

    private static void AssertPasses(CSharpCompilation compilation, params string[] types)
    {
        foreach (var name in types)
        {
            var answer = RuledShape.Of(compilation, compilation.GetTypeByMetadataName(name)!, CancellationToken.None);
            Assert.True(answer.Passes, name + ": " + string.Join("; ", answer.Reasons.Select(r => r.Text)));
        }
    }

    private const string ReadEverything = """
        using System;
        using Verifiable.Contracts;
        [TypeAlias<int>("Above zero.")]
        public readonly partial record struct Pos
        {
            public static bool IsValid(int value) => value > 0;
        }
        public sealed record Tag;
        /*walk*/[Verifiable]
        public sealed partial record Leaf
        {
            public Leaf(int n) { N = n; VerifiableEntry.Built(this); }
            public int N { get; }
            [Invariant("Not negative.")] public bool NotNegative() { VerifiableEntry.NotNegative(this); return N >= 0; }
        }
        /*walk*/[Verifiable]
        public sealed partial record Holder
        {
            public Holder(Tag tag, Pos p, Leaf leaf, Holder? next) { Tag = tag; P = p; Leaf = leaf; Next = next; VerifiableEntry.Built(this); }
            public Tag Tag { get; }
            public Pos P { get; }
            public Leaf Leaf { get; }
            public Holder? Next { get; }
            [Invariant("Present.")] public bool Present() { VerifiableEntry.Present(this); return P.Value > 0; }
        }
        [Verifiable]
        public static partial class Target
        {
            public static int Run(Holder holder)
            {
                VerifiableEntry.Run(holder);
                return 1;
            }
        }
        """;

    [Fact]
    public void Covered_TheGuardDoesNotAskAgainWhatTheConstructionCheckRead()
    {
        var stop = Compile(Walking(ReadEverything, everything: false), Symbol);
        AssertPasses(stop, "Holder", "Leaf");
        var guard = stop.SyntaxTrees.Where(t => t.FilePath.EndsWith("Target" + EntryGuardEmitter.HintSuffix, StringComparison.Ordinal))
            .Select(t => t.GetText().ToString()).Single();

        Assert.Contains("is not null", guard, StringComparison.Ordinal);
        Assert.True(guard.Split("private static void C").Length == 2, guard);
        Assert.DoesNotContain("Present()", guard, StringComparison.Ordinal);
        Assert.DoesNotContain("Pos.IsValid", guard, StringComparison.Ordinal);

        var walk = string.Concat(GuardFiles(Compile(Walking(ReadEverything, everything: true), Symbol)));
        Assert.Contains("Present()", walk, StringComparison.Ordinal);
        Assert.Contains("NotNegative()", walk, StringComparison.Ordinal);
        Assert.Contains("Pos.IsValid", walk, StringComparison.Ordinal);
    }

    /// <summary>Unproved code builds a value that no construction check saw whole: the guard of <c>Target.Run(T t)</c> still throws.</summary>
    private sealed record Asked(string Prelude, string Type, string Argument, string Message, string Helpers = "");

    private const string Ruled = "/*walk*/[Verifiable] public sealed partial record T { ";

    private const string Rule = " public int N { get; } [Invariant(\"Not negative.\")] public bool NotNegative() => N >= 0; }\n";

    private const string NumberStruct = "/*walk*/[Verifiable] public readonly partial record struct R { " +
        "[System.Text.Json.Serialization.JsonConstructor] public R(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } " +
        "[Invariant(\"Above zero.\")] public bool Above() => N > 0; }\n";

    private static string Holds(string type, string extra = "") =>
        Ruled + $"public T({type} x) {{ X = x; VerifiableEntry.Built(this); }} public {type} X {{ get; }} " + extra + Rule;

    private const string RuledStruct = "/*walk*/[Verifiable] public readonly partial record struct R { " +
        "[System.Text.Json.Serialization.JsonConstructor] public R(Tag tag, int n) { Tag = tag; N = n; VerifiableEntry.Built(this); } " +
        "public Tag Tag { get; } public int N { get; } ";

    private const string Raise = "static T Raise(T t) { Limits.Floor = 5; return t; }";

    private const string PartRule = "[Verifiable] [Invariant(\"Above zero.\")] public bool Above() => N > 0; }\n";

    private const string HoldsBox = "/*walk*/[Verifiable] public sealed partial record T { public T(Box x) { X = x; VerifiableEntry.Built(this); } public Box X { get; } " +
        "[Invariant(\"Above zero.\")] public bool Above() => X.N > 0; }\n";

    private const string Caught = "static T Leaked() { T? h = null; _ = new Box(1, b => h = new T(b)); return h!; }";

    private const string CaughtPart = "static T Leaked() { T? h = null; _ = new Part(1, p => h = new T(p)); return h!; }";

    /// <summary>A part that lets `this` out before it has finished changing: the holder is built and checked in between.</summary>
    private static void AddLeaks(Dictionary<string, Asked> rows)
    {
        foreach (var kind in new[] { "class", "record" })
        {
            rows.Add($"a {kind} part whose constructor lets it out", new(
                $"public sealed {kind} Box {{ public Box(int n, Action<Box> seen) {{ N = n; seen(this); N = -1; }} public int N {{ get; }} }}\n" + HoldsBox,
                "T", "Leaked()", "`t` keeps the `[Invariant]` rules of `T`", Caught));
            rows.Add($"a {kind} part with a rule whose constructor lets it out", new(
                $"public sealed partial {kind} Part {{ public Part(int n, Action<Part> seen) {{ N = n; seen(this); N = -1; }} public int N {{ get; }} " +
                PartRule + Holds("Part"), "T", "Leaked()", "`t.X` keeps the `[Invariant]` rules of `Part`", CaughtPart));
        }

        rows.Add("a record whose copy constructor lets the clone out", new(
            "public sealed partial record Part { public static Action<Part>? Hook; public Part() { N = 1; } private Part(Part other) { N = other.N; Hook?.Invoke(this); } " +
            "public int N { get; init; } " + PartRule + Holds("Part"), "T", "Leaked()", "`t.X` keeps the `[Invariant]` rules of `Part`",
            "static T Leaked() { T? h = null; Part.Hook = p => h = new T(p); _ = new Part() with { N = -1 }; return h!; }"));
        rows.Add("a class whose init accessor lets it out", new(
            "public sealed partial class Part { public static Action<Part>? Hook; public Part() { N = 1; } public int Trigger { init => Hook?.Invoke(this); } " +
            "public int N { get; init; } " + PartRule + Holds("Part"), "T", "Leaked()", "`t.X` keeps the `[Invariant]` rules of `Part`",
            "static T Leaked() { T? h = null; Part.Hook = p => h = new T(p); _ = new Part { Trigger = 0, N = -1 }; return h!; }"));
    }

    /// <summary>Members other than a constructor or a setter that run before an initializer or a serializer has finished.</summary>
    private static void AddReached(Dictionary<string, Asked> rows)
    {
        const string part = "public sealed class Part : System.Text.Json.Serialization.IJsonOnDeserializing { public static Action<Part>? Hook; public Part() { N = 1; } " +
            "public int N { get; init; } ";
        const string hook = "static T Leaked() { T? h = null; Part.Hook = p => h = new T(p); ";
        foreach (var (name, member, make) in new[]
        {
            ("getter", "public System.Collections.Immutable.ImmutableList<int> Tap { get { Hook?.Invoke(this); return System.Collections.Immutable.ImmutableList<int>.Empty; } } ",
                "_ = new Part { Tap = { 0 }, N = -1 };"),
            ("indexer getter", "public System.Collections.Immutable.ImmutableList<int> this[int i] { get { Hook?.Invoke(this); return System.Collections.Immutable.ImmutableList<int>.Empty; } } ",
                "_ = new Part { [0] = { 0 }, N = -1 };"),
            ("JSON callback", "void System.Text.Json.Serialization.IJsonOnDeserializing.OnDeserializing() => Hook?.Invoke(this); ",
                "_ = System.Text.Json.JsonSerializer.Deserialize<Part>(\"{\\\"N\\\":-1}\");"),
        })
        {
            var declared = member.Contains("OnDeserializing", StringComparison.Ordinal)
                ? part + member
                : part.Replace(" : System.Text.Json.Serialization.IJsonOnDeserializing", string.Empty, StringComparison.Ordinal) + member;
            rows.Add($"a part whose {name} lets it out", new(
                declared + "}\n" + HoldsPart, "T", "Leaked()", "`t` keeps the `[Invariant]` rules of `T`", hook + make + " return h!; }"));
        }
    }

    /// <summary>Calls on <see langword="this"/> whose code is not the plain method they look like.</summary>
    private static void AddCalls(Dictionary<string, Asked> rows)
    {
        const string hook = "public static Action<Part>? Hook; public int N { get; } ";
        const string leaked = "static T Leaked() { T? h = null; Part.Hook = p => h ??= new T(p); _ = new Part(); return h!; }";
        foreach (var (name, part) in new[]
        {
            ("an extension method", "public sealed class Part { " + hook + "public Part() { N = 1; this.Show(); N = -1; } } " +
                "public static class Ext { extension(Part part) { public void Show() => Part.Hook?.Invoke(part); } }"),
            ("an extension property", "public sealed class Part { " + hook + "public Part() { N = 1; _ = this.Shown; N = -1; } } " +
                "public static class Ext { extension(Part part) { public int Shown { get { Part.Hook?.Invoke(part); return 0; } } } }"),
            ("the compiler's ToString of a record", "public sealed record Part { " + hook + "public Part() { N = 1; _ = ToString(); N = -1; } " +
                "public int Shown { get { Hook?.Invoke(this); return 0; } } }"),
            ("the compiler's GetHashCode of a record", "public sealed record Part { " + hook + "public Part() { N = 1; _ = GetHashCode(); N = -1; } " +
                "private Type EqualityContract { get { Hook?.Invoke(this); return typeof(Part); } } }"),
            ("an interpolated string handler", "public sealed class Part { " + hook + "public Part() { N = 1; this.Log($\"x\"); N = -1; } " +
                "private void Log([System.Runtime.CompilerServices.InterpolatedStringHandlerArgument(\"\")] Handler message) { } } " +
                "[System.Runtime.CompilerServices.InterpolatedStringHandler] public ref struct Handler { " +
                "public Handler(int literal, int formatted, Part part) => Part.Hook?.Invoke(part); public void AppendLiteral(string s) { } }"),
            ("an iterator that runs later", "public sealed class Part { " + hook + "public Part() { N = 1; Run(this.Items()); N = -1; } " +
                "private System.Collections.Generic.IEnumerable<int> Items() { Hook?.Invoke(this); yield return 0; } " +
                "private static void Run(System.Collections.Generic.IEnumerable<int> items) { foreach (var item in items) { } } }"),
        })
        {
            rows.Add($"a part that lets `this` out through {name}", new(part + "\n" + HoldsPart, "T", "Leaked()", "`t` keeps the `[Invariant]` rules of `T`", leaked));
        }
    }

    /// <summary>
    /// The caller's own code gets hold of a part before it is finished, so nothing written in the part shows it: a rule that
    /// reads a member an initializer can still set is run again at entry.
    /// </summary>
    private static void AddCallers(Dictionary<string, Asked> rows)
    {
        const string part = "public sealed record Part { public int N { get; init; } = 1; }\n";
        const string ext = "public static class Ext { public static Action<Part>? Hook; extension(Part part) { public int Seen { set => Hook?.Invoke(part); } } }\n";
        const string through = "static T Leaked() { T? h = null; Ext.Hook = p => h ??= new T(p); ";
        const string message = "`t` keeps the `[Invariant]` rules of `T`";
        rows.Add("a caller's extension setter in an initializer", new(
            part + ext + HoldsPart, "T", "Leaked()", message, through + "_ = new Part { Seen = 0, N = -1 }; return h!; }"));
        rows.Add("a caller's extension setter in a with", new(
            part + ext + HoldsPart, "T", "Leaked()", message, through + "_ = new Part() with { Seen = 0, N = -1 }; return h!; }"));
        rows.Add("a caller's JSON resolver hook", new(
            part + HoldsPart, "T", "Leaked()", message,
            "static T Leaked() { T? h = null; var o = new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = " +
            "new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver { Modifiers = { ti => { if (ti.Type == typeof(Part)) " +
            "ti.OnDeserializing = x => h = new T((Part)x); } } } }; _ = System.Text.Json.JsonSerializer.Deserialize<Part>(\"{\\\"N\\\":-1}\", o); return h!; }"));
        rows.Add("a caller's extension setter, the rule on the part", new(
            "public sealed record Part { public int N { get; init; } = 1; [Verifiable] [Invariant(\"Above zero.\")] public bool Above() => N > 0; }\n" + ext + Holds("Part"),
            "T", "Leaked()", "`t.X` keeps the `[Invariant]` rules of `Part`", through + "_ = new Part { Seen = 0, N = -1 }; return h!; }"));
        rows.Add("a rule that compares the whole part", new(
            "public sealed record Part { public static readonly Part Bad = new(-1); public Part() { } private Part(int n) { N = n; } public int N { get; init; } = 1; }\n" + ext + "/*walk*/[Verifiable] public sealed partial record T { public T(Part x) { X = x; VerifiableEntry.Built(this); } public Part X { get; } " +
            "[Invariant(\"Above zero.\")] public bool Above() => X != Part.Bad; }\n",
            "T", "Leaked()", message, through + "_ = new Part { Seen = 0, N = -1 }; return h!; }"));
    }

    /// <summary>A rule that reads a part without naming a member: a tuple's <c>!=</c> and a library's search run its <c>Equals</c>.</summary>
    private static void AddCompared(Dictionary<string, Asked> rows)
    {
        const string part = "public sealed record Part(int N);\n" +
            "public static class Ext { public static Action<Part>? Hook; extension(Part part) { public int Seen { set => Hook?.Invoke(part); } } }\n";
        const string leaked = "static T Leaked() { T? h = null; Ext.Hook = p => h ??= new T(p); _ = new Part(1) with { Seen = 0, N = 0 }; return h!; }";
        foreach (var (name, rule) in new[]
        {
            ("a tuple's inequality", "(X, 1) != (new Part(0), 1)"),
            ("an immutable array's Contains", "!ImmutableArray.Create(new Part(0)).Contains(X)"),
            ("an immutable list's Contains", "!System.Collections.Immutable.ImmutableList.Create(new Part(0)).Contains(X)"),
            ("an immutable array's IndexOf", "ImmutableArray.Create(new Part(0)).IndexOf(X) < 0"),
        })
        {
            rows.Add($"a rule that compares a part by {name}", new(
                part + "/*walk*/[Verifiable] public sealed partial record T { public T(Part x) { X = x; VerifiableEntry.Built(this); } public Part X { get; } " +
                "[Invariant(\"Not zero.\")] public bool Present() { return " + rule + "; } }\n",
                "T", "Leaked()", "`t` keeps the `[Invariant]` rules of `T`", leaked));
        }
    }

    /// <summary>A type of the contracts library with setters, and an alias with a member of its own, can still be written.</summary>
    private static void AddWritable(Dictionary<string, Asked> rows)
    {
        const string raw = "Verifiable.Contracts.RawResult<int, string>";
        const string made = "static T Leaked() { var raw = new " + raw + " { Value = 1 }; var h = new T(";
        foreach (var (name, type, argument, read) in new[]
        {
            ("a raw result", raw, "raw", "X.Value"),
            ("a raw result in a tuple", "(" + raw + ", int)", "(raw, 1)", "X.Item1.Value"),
            ("a raw result in a record", "Wrapper", "new Wrapper(raw)", "X.Raw.Value"),
        })
        {
            rows.Add($"a part that is {name}", new(
                "public sealed record Wrapper { public Wrapper(" + raw + " raw) { Raw = raw; } public " + raw + " Raw { get; } }\n" +
                "/*walk*/[Verifiable] public sealed partial record T { public T(" + type + " x) { X = x; VerifiableEntry.Built(this); } public " + type + " X { get; } " +
                "[Invariant(\"Not zero.\")] public bool Present() { VerifiableEntry.Present(this); return " + read + " != 0; } }\n",
                "T", "Leaked()", "`t` keeps the `[Invariant]` rules of `T`", made + argument + "); raw.Value = 0; return h; }"));
        }

        rows.Add("an alias with a member of its own that can be set", new(
            "public sealed record Part { public int N { get; init; } = 1; }\n" +
            "[TypeAlias<int>(\"Any.\")] public readonly partial record struct Wrapped { public static bool IsValid(int v) => true; public Part? Held { get; init; } }\n" +
            "public static class Ext { public static Action<Part>? Hook; extension(Part part) { public int Seen { set => Hook?.Invoke(part); } } }\n" +
            "/*walk*/[Verifiable] public sealed partial record T { public T(Wrapped x) { X = x; VerifiableEntry.Built(this); } public Wrapped X { get; } " +
            "[Invariant(\"Above zero.\")] public bool Present() { VerifiableEntry.Present(this); return X.Held!.N > 0; } }\n",
            "T", "Leaked()", "`t` keeps the `[Invariant]` rules of `T`",
            "static T Leaked() { T? h = null; Ext.Hook = p => h ??= new T(new Wrapped(1) with { Held = p }); _ = new Part { Seen = 0, N = -1 }; return h!; }"));
    }

    private const string HoldsPart = "/*walk*/[Verifiable] public sealed partial record T { public T(Part x) { X = x; VerifiableEntry.Built(this); } public Part X { get; } " +
        "[Invariant(\"Above zero.\")] public bool Above() => X.N > 0; }\n";

    private static readonly Dictionary<string, Asked> StillAsked = WithLeaks(Plainly());

    private static Dictionary<string, Asked> WithLeaks(Dictionary<string, Asked> rows)
    {
        AddLeaks(rows);
        AddReached(rows);
        AddCalls(rows);
        AddCallers(rows);
        AddCompared(rows);
        AddWritable(rows);
        return rows;
    }

    private static Dictionary<string, Asked> Plainly() => new(StringComparer.Ordinal)
    {
        ["null of the place"] = new(Holds("int"), "T", "null!", "`t` is not null"),
        ["default of a ruled struct, its rule"] = new(
            NumberStruct, "R", "default", "`t` keeps the `[Invariant]` rules of `R`"),
        ["default of a ruled struct, its parts"] = new(
            RuledStruct + "[Invariant(\"Not negative.\")] public bool NotNegative() => N >= 0; }\n", "R", "default", "`t.Tag` is not null"),
        ["default of a ruled struct inside a ruled class"] = new(
            RuledStruct + "[Invariant(\"Not negative.\")] public bool NotNegative() => N >= 0; }\n" + Holds("R"), "T", "new T(default(R))", "`t.X.Tag` is not null"),
        ["items: a default alias"] = new(Holds("ImmutableArray<Pos>"), "T", "new T(ImmutableArray.Create(new Pos[1]))", "`t.X[i]` meets `Pos.IsValid`"),
        ["items: a null"] = new(Holds("ImmutableArray<Tag>"), "T", "new T(ImmutableArray.Create(new Tag[1]))", "`t.X[i]` is not null"),
        ["items: a default struct"] = new(
            NumberStruct + Holds("ImmutableArray<R>"),
            "T", "new T(ImmutableArray.Create(new R[1]))", "`t.X[i]` keeps the `[Invariant]` rules of `R`"),
        ["a field of an unruled part"] = new(Holds("Line"), "T", "new T(new Line(null!))", "`t.X.Tag` is not null"),
        ["a default unruled struct"] = new(Holds("Plain"), "T", "new T(default(Plain))", "`t.X.P` meets `Pos.IsValid`"),
        ["a nullable payload"] = new(Holds("Plain?"), "T", "new T((Plain?)default(Plain))", "`t.X.P` meets `Pos.IsValid`"),
        ["a result payload"] = new(Holds("Result<Pos, int>"), "T", "new T(Result<Pos, int>.Ok(default))", "`t.X.Value` meets `Pos.IsValid`"),
        ["a tuple element"] = new(Holds("(Pos, int)"), "T", "new T(default((Pos, int)))", "`t.X.Item1` meets `Pos.IsValid`"),
        ["an alias's invariant, which its check does not run"] = new(
            "[TypeAlias<int>(\"Any.\")] public readonly partial record struct Odd { public static bool IsValid(int v) => true; " +
            "[Invariant(\"Odd.\")] public bool IsOdd() => Value % 2 == 1; }\n" + Holds("Odd"),
            "T", "new T(new Odd(2))", "`t.X` keeps the `[Invariant]` rules of `Odd`"),
        ["a part's IsValid that reads a mutable static"] = new(
            "public static class Limits { public static int Floor; }\n[TypeAlias<int>(\"Above the floor.\")] public readonly partial record struct Part " +
            "{ public static bool IsValid(int v) => v > Limits.Floor; }\n" + Holds("Part"),
            "T", "Raise(new T(new Part(1)))", "`t.X` meets `Part.IsValid`", Raise),
        ["a type argument"] = new(
            "/*walk*/[Verifiable] public sealed partial record T<TItem> { public T(TItem item) { Item = item; VerifiableEntry.Built(this); } public TItem Item { get; } " + Rule,
            "T<Pos>", "new T<Pos>(default)", "`t.Item` meets `Pos.IsValid`"),
        ["a free member set by with"] = new(
            Holds("int", "public Line? Free { get; init; } "), "T", "new T(1) with { Free = new Line(null!) }", "`t.Free.Tag` is not null"),
        ["a free member with a rule set by with"] = new(
            "[Verifiable] public sealed record Part(int N) { [Invariant(\"Above zero.\")] public bool Above => N > 0; }\n" +
            Holds("int", "public Part? Free { get; init; } "), "T", "new T(1) with { Free = new Part(-1) }", "`t.Free` keeps the `[Invariant]` rules of `Part`"),
        ["a readonly field with a rule written by init"] = new(
            "[Verifiable] public sealed record Part(int N) { [Invariant(\"Above zero.\")] public bool Above => N > 0; }\n" +
            Holds("int", "private readonly Part? _free; public Part? Free { get => _free; init => _free = value; } "),
            "T", "new T(1) with { Free = new Part(-1) }", "`t._free` keeps the `[Invariant]` rules of `Part`"),
        ["a readonly field written by init"] = new(
            Holds("int", "private readonly Line? _free; public Line? Free { get => _free; init => _free = value; } "),
            "T", "new T(1) with { Free = new Line(null!) }", "`t._free.Tag` is not null"),
        ["a part's rule that reads a mutable static"] = new(
            "public static class Limits { public static int Floor; }\n[Verifiable] public sealed record Part(int N) " +
            "{ [Invariant(\"Above the floor.\")] public bool Above => N > Limits.Floor; }\n" + Holds("Part"),
            "T", "Raise(new T(new Part(1)))", "`t.X` keeps the `[Invariant]` rules of `Part`", Raise),
    };

    public static TheoryData<string> StillAskedNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in StillAsked.Keys)
        {
            data.Add(name);
        }

        return data;
    }

    private static string Program(Asked asked) =>
        "using System; using System.Collections.Immutable; using Verifiable.Contracts;\n" +
        "[TypeAlias<int>(\"Above zero.\")] public readonly partial record struct Pos { public static bool IsValid(int value) => value > 0; }\n" +
        "public sealed record Tag; public sealed record Line(Tag Tag); public readonly record struct Plain(Pos P);\n" +
        asked.Prelude +
        $"[Verifiable] public static partial class Target {{ public static int Run({asked.Type} t) {{ VerifiableEntry.Run(t); return 1; }} }}\n" +
        $"[Unverifiable] public static class Probe {{ public static int Run() => Target.Run({asked.Argument});" +
        " " + asked.Helpers + " }\n";

    [Theory]
    [MemberData(nameof(StillAskedNames))]
    public void Covered_WhatNoConstructionCheckReadIsStillAsked(string name)
    {
        var asked = StillAsked[name];
        foreach (var everything in new[] { true, false })
        {
            var run = Load(Emit(Compile(Walking(Program(asked), everything), Symbol)));
            var thrown = Assert.Throws<PreconditionViolationException>(() => run());
            Assert.Contains(asked.Message, thrown.Because, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(StillAskedNames))]
    public async Task Covered_TheGeneratorAndTheAnalyzerWriteTheSameGuard(string name)
    {
        var diagnostics = await Analyze(Walking(Program(StillAsked[name]), everything: false), Symbol);
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal));
    }

    /// <summary>The check of a part that is not proved stays, and with it the gap the guard reports.</summary>
    [Fact]
    public async Task Covered_AnUnprovedRuleOfAPartIsStillTheGuardsProblem()
    {
        var source = Program(new(
            "public sealed record Part(int N) { [Unverifiable] [Invariant(\"Above zero.\")] public bool Above => N > 0; }\n" + Holds("Part"),
            "T", "new T(new Part(1))", string.Empty));

        var diagnostics = await Analyze(Walking(source, everything: false), Symbol);

        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("`Part.Above`", StringComparison.Ordinal));
    }

    public static TheoryData<string, string, bool> Lettings() => new()
    {
        { "a method of its own", "public Box(int n) { N = n; Show(); N = -1; } private void Show() => Seen?.Invoke(this); public int N { get; }", true },
        { "a virtual method of its base", "public Box(int n) { N = n; _ = ToString(); } public int N { get; }", true },
        { "a static", "public static Box? Last; public Box(int n) { Last = this; N = n; } public int N { get; }", true },
        { "a lambda", "public static Func<int>? Read; public Box(int n) { Read = () => N; N = n; } public int N { get; }", true },
        { "an event", "public static event Action? Done; public Box(int n) { Done += Show; N = n; } private void Show() { } public int N { get; }", true },
        { "a set accessor", "public Box(int n) => N = n; public int N { get; init; } public int Trigger { set => Seen?.Invoke(this); }", true },
        { "a constructor with no body to read", "[System.Runtime.InteropServices.DllImport(\"x\")] public extern Box(int n); public int N { get; }", true },
        { "a helper two calls deep", "public Box(int n) { N = n; One(); N = -1; } private void One() => Two(); private void Two() => Seen?.Invoke(this); public int N { get; }", true },
        { "an override in a sealed class, which is followed", "public Box(int n) { Show(); N = n; } public override string ToString() { Show(); return \"\"; } private void Show() => _ = ToString(); public int N { get; init; }", false },
        { "a getter, with an init beside it", "public Box(int n) => N = n; public int Tap { get { Seen?.Invoke(this); return 0; } } public int N { get; init; }", true },
        { "an indexer getter", "public Box(int n) => N = n; public int this[int i] { get { Seen?.Invoke(this); return i; } } public int N { get; init; }", true },
        { "a getter with nothing to change after it", "public Box(int n) => N = n; public int Tap { get { Seen?.Invoke(this); return 0; } } public int N { get; }", false },
        { "a harmless helper", "public Box(int n) { N = n; Check(); } private void Check() { if (N < 0) throw new ArgumentException(); } public int N { get; init; }", false },
        { "a computed getter", "public Box(int n) { N = n; _ = Full; } public int Full => N + M; public int M { get; init; } public int N { get; init; }", false },
        { "a getter that calls a getter", "public Box(int n) => N = n; public int Full => Twice + 1; public int Twice => N * 2; public int N { get; init; }", false },
        { "a cycle", "public Box(int n) { N = n; Down(3); } private void Down(int k) { if (k > 0) Up(k); } private void Up(int k) => Down(k - 1); public int N { get; init; }", false },
        { "a local function that is called", "public Box(int n) { N = n; int Read() => N; _ = Read(); } public int N { get; init; }", false },
        { "a local function handed on", "public static Func<int>? Kept; public Box(int n) { N = n; int Read() => N; Kept = Read; } public int N { get; init; }", true },
        { "a member of its own in the guard's place", "private static class VerifiableEntry { public static void Go(Box b) => Seen?.Invoke(b); } " +
            "public Box(int n) { VerifiableEntry.Go(this); N = n; } public int N { get; init; }", true },
        { "an async method", "public Box(int n) { N = n; _ = Later(); } private async System.Threading.Tasks.Task Later() { await System.Threading.Tasks.Task.Yield(); _ = N; } public int N { get; init; }", true },
        { "an iterator that reads a field", "private readonly int _n; public Box(int n) { _n = n; _ = Items(); } private System.Collections.Generic.IEnumerable<int> Items() { yield return _n; } public int N => _n; public int M { get; init; }", true },
        { "an operator", "public Box(int n) { N = n; _ = this + 1; } public static int operator +(Box b, int k) { Seen?.Invoke(b); return k; } public int N { get; init; }", true },
        { "a copy of this", "public Box(int n) { N = n; var other = this; other.Check(); } private void Check() { } public int N { get; init; }", true },
        { "a delegate", "public Box(int n) { N = n; Action check = Check; check(); } private void Check() { } public int N { get; init; }", true },
        { "a lambda that reads a field of this", "public Box(int n) { N = n; Func<int> read = () => N; _ = read(); } public int N { get; init; }", true },
        { "a local function that leaks", "public Box(int n) { N = n; void Show() => Seen?.Invoke(this); Show(); } public int N { get; init; }", true },
        { "an extension member", "public Box(int n) { N = n; this.Show(); } public int N { get; init; } } public static class Ext { extension(Box b) { public void Show() { } } ", true },
        { "a classic extension method", "public Box(int n) { N = n; this.Show(); } public int N { get; init; } } public static class Ext { public static void Show(this Box b) { } ", true },
        { "a partial method in two parts", "public Box(int n) { N = n; Check(); } private partial void Check(); public int N { get; init; } } public sealed partial class Box { private partial void Check() { } ", false },
        { "a partial method that leaks in its other part", "public Box(int n) { N = n; Check(); } private partial void Check(); public int N { get; init; } } public sealed partial class Box { private partial void Check() => Seen?.Invoke(this); ", true },
        { "a partial constructor with a body", "public partial Box(int n); public partial Box(int n) { N = n; } public int N { get; }", false },
        { "a field-backed accessor", "public Box(int n) { N = n; _ = N; } public int N { get; init => field = value; }", false },
        { "an indexer given this by its handler", "public Box(int n) { N = n; _ = this[$\"x\"]; } public int this[[System.Runtime.CompilerServices.InterpolatedStringHandlerArgument(\"\")] Spy message] => 0; public int N { get; init; } } " +
            "[System.Runtime.CompilerServices.InterpolatedStringHandler] public ref struct Spy { public Spy(int literal, int formatted, Box box) => Box.Seen?.Invoke(box); public void AppendLiteral(string s) { } ", true },
        { "fields and auto-properties only", "private readonly int _n; public Box(int n) { _n = n; this.M = n; } public int M { get; } public int N => _n; " +
            "public int Twice { init => _ = value + _n; }", false },
    };

    /// <summary>
    /// Content that can change keeps the walk. It refuses only where the rule reads the member (decisions 0005: other members
    /// stay free).
    /// </summary>
    [Theory]
    [MemberData(nameof(Lettings))]
    public void Covered_APartThatLetsThisOut_IsContentThatCanChange(string name, string box, bool lets)
    {
        foreach (var read in new[] { true, false })
        {
            var source = "using System; using Verifiable.Contracts;\n" +
                "public sealed partial class Box { public static Action<Box>? Seen; " + box + " }\n" +
                "[Verifiable] public sealed partial record T { public T(Box x) { X = x; VerifiableEntry.Built(this); } public Box X { get; } public int N { get; } " +
                "[Invariant(\"Holds.\")] public bool Holds() => " + (read ? "X.N > 0" : "N == 0") + "; }\n";
            var compilation = Compile(source);

            var reasons = RuledShape.Of(compilation, compilation.GetTypeByMetadataName("T")!, CancellationToken.None).Reasons
                .Where(r => r.Kind == ShapeReasonKind.ContentCanChange).ToList();

            Assert.True(reasons.Count == (lets ? 1 : 0), name + ": " + string.Join("; ", reasons.Select(r => r.Text)));
            Assert.All(reasons, reason => Assert.Equal(read, reason.Refuses));
            Assert.All(reasons, reason => Assert.Contains("lets `this` out", reason.Text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Covered_AHarmlessMethodOfTheBase_IsFollowed()
    {
        var compilation = Compile("using Verifiable.Contracts;\npublic class Root { protected void Check() { } } " +
            "public sealed class Box : Root { public Box() => base.Check(); public int N { get; init; } }\n" + HoldsBox.Replace(Mark, string.Empty, StringComparison.Ordinal));

        var reasons = RuledShape.Of(compilation, compilation.GetTypeByMetadataName("T")!, CancellationToken.None).Reasons;

        Assert.DoesNotContain(reasons, r => r.Kind == ShapeReasonKind.ContentCanChange);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Last = this;", true)]
    public void Covered_APartialMethodInAnotherFile_IsFollowed(string body, bool lets)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        const string first = "public sealed partial class Box { public static Box? Last; public Box() => Check(); partial void Check(); public int N { get; init; } }";
        var compilation = CSharpCompilation.Create(
            "Parts",
            [
                CSharpSyntaxTree.ParseText("using Verifiable.Contracts;\n" + first + "\n" + HoldsBox.Replace(Mark, string.Empty, StringComparison.Ordinal), parse, path: "One.cs"),
                CSharpSyntaxTree.ParseText("public sealed partial class Box { partial void Check() { " + body + " } }", parse, path: "Two.cs"),
            ],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var reasons = RuledShape.Of(compilation, compilation.GetTypeByMetadataName("T")!, CancellationToken.None).Reasons;

        Assert.Equal(lets, reasons.Any(r => r.Kind == ShapeReasonKind.ContentCanChange));
    }

    /// <summary>Another project as the IDE references it: its source is read by nothing, and nothing fails.</summary>
    [Theory]
    [InlineData("public class Root { public Root() { Count = 0; } public int Count { get; } }", "public sealed class Part : Lib.Root { public Part(int n) { N = n; } public int N { get; } }")]
    [InlineData("public class Root { public int Count { get; init; } public void Check() { } }", "public sealed class Part : Lib.Root { public Part(int n) { N = n; Check(); } public int N { get; } }")]
    [InlineData("public class Root { public int Tap => 0; public int Count { get; init; } }", "public sealed class Part : Lib.Root { public Part(int n) { N = n; _ = Tap; } public int N { get; } }")]
    public async Task Covered_ABaseOfAProjectReference_KeepsTheWalk(string library, string part)
    {
        var diagnostics = await WithProject(
            "namespace Lib;\n" + library,
            "using Verifiable.Contracts;\n" + part + "\n" +
            "[Verifiable] public sealed partial record T { public T(Part x) { VerifiableEntry.Constructor(x); X = x; VerifiableEntry.Built(this); } public Part X { get; } " +
            "[Invariant(\"Above zero.\")] public bool Above() { VerifiableEntry.Above(this); return X.N > 0; } }\n" +
            "[Verifiable] public static partial class Target { public static int Run(T t) { VerifiableEntry.Run(t); return 1; } }\n");

        Assert.DoesNotContain(diagnostics, d => d.Id is "CS8785" or "AD0001");
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER010", StringComparison.Ordinal));
    }

    /// <summary>Runs the generators and every analyzer over <paramref name="source"/>, which references the project <paramref name="library"/>.</summary>
    private static async Task<ImmutableArray<Diagnostic>> WithProject(string library, string source)
    {
        var reference = AnalyzerTestHarness.CompileLibrarySourceReference(library, "Library");
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: [Symbol]);
        var compilation = CSharpCompilation.Create(
            "EntryGuards",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Target.cs")],
            AnalyzerTestHarness.CollectDefaultReferences([reference]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse,
            optionsProvider: AnalyzerTestHarness.GeneratorOptions(NoProperties));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generated);
        var analyzers = typeof(EntryGuardAnalyzer).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .ToImmutableArray();
        var analyzed = await updated.WithAnalyzers(analyzers, Options()).LocatedDiagnosticsAsync().ConfigureAwait(false);
        return generated.AddRange(analyzed);
    }

    [Theory]
    [InlineData("public sealed class Box : System.Text.Json.Serialization.IJsonOnDeserializing {0} void System.Text.Json.Serialization.IJsonOnDeserializing.OnDeserializing() => Seen?.Invoke(this); }")]
    [InlineData("public sealed class Box : System.Text.Json.Serialization.IJsonOnDeserialized {0} public void OnDeserialized() => Seen?.Invoke(this); }")]
    [InlineData("public sealed class Box {0} [System.Runtime.Serialization.OnDeserializing] private void Early(System.Runtime.Serialization.StreamingContext c) => Seen?.Invoke(this); }")]
    [InlineData("public sealed class Box {0} [System.Runtime.Serialization.OnDeserialized] private void Late(System.Runtime.Serialization.StreamingContext c) => Seen?.Invoke(this); }")]
    public void Covered_ASerializerCallbackThatLetsThisOut_IsContentThatCanChange(string box)
    {
        var declared = box.Replace("{0}", "{ public static System.Action<Box>? Seen; public int N { get; init; }", StringComparison.Ordinal);
        var compilation = Compile("using Verifiable.Contracts;\n" + declared + "\n" + HoldsBox.Replace(Mark, string.Empty, StringComparison.Ordinal));

        var reasons = RuledShape.Of(compilation, compilation.GetTypeByMetadataName("T")!, CancellationToken.None).Reasons;

        Assert.Contains(reasons, r => r.Kind == ShapeReasonKind.ContentCanChange && r.Text.Contains("lets `this` out", StringComparison.Ordinal));
    }

    /// <summary>The same through a source base class, and through a check run before the constructor has finished.</summary>
    [Theory]
    [InlineData("public class Root { public static Root? Last; protected Root() => Last = this; } public sealed class Box : Root { public int N { get; } }")]
    [InlineData("public sealed partial class Box { public Box() : this(1) { N = -1; } private Box(int n) { N = n; VerifiableEntry.Built(this); } public int N { get; } " +
        "[Invariant(\"Any.\")] public bool Any() => true; }")]
    [InlineData("public class Root { protected void Leak() => Last = this; public static Root? Last; } public sealed class Box : Root { public Box() => base.Leak(); public int N { get; init; } }")]
    [InlineData("public interface IShow { void Show() => Shown.Last = this; } public static class Shown { public static IShow? Last; } public sealed class Box : IShow { public Box() => ((IShow)this).Show(); public int N { get; init; } }")]
    [InlineData("public class Root { public static object? Last; public virtual void Check<T>() { } } public sealed class Box : Root { public Box() => Check<int>(); public override void Check<T>() { } public int N { get; init; } }")]
    [InlineData("public class Root { protected Root() => Check(); public virtual void Check() { } } public sealed class Box : Root { public int N { get; init; } }")]
    public void Covered_APartLetOutByItsBaseOrBeforeItIsFinished(string box)
    {
        var compilation = Compile("using Verifiable.Contracts;\n" + box + "\n" + HoldsBox.Replace(Mark, string.Empty, StringComparison.Ordinal));

        var reasons = RuledShape.Of(compilation, compilation.GetTypeByMetadataName("T")!, CancellationToken.None).Reasons;

        Assert.Contains(reasons, r => r.Kind == ShapeReasonKind.ContentCanChange && r.Text.Contains("lets `this` out", StringComparison.Ordinal));
    }

    /// <summary>Another generator, which the guard generator does not see, completes the type of a part.</summary>
    [Theory]
    [InlineData("public sealed partial record Part(int N);", "public sealed partial record Part { public int Twice() => N * 2; }", "new Part(1)")]
    [InlineData("public sealed partial record Part(int N);", "public sealed partial record Part { public readonly int Loose; }", "new Part(1)")]
    public async Task Covered_AGeneratedPart_TheViews(string written, string generated, string value)
    {
        var diagnostics = await WithGenerator(written, generated, value);

        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal));
    }

    private static Task<ImmutableArray<Diagnostic>> WithGenerator(string written, string generated, string value)
    {
        var source = Walking(Program(new(written + "\n" + Holds("Part"), "T", "new T(" + value + ")", string.Empty)), everything: false);
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: [Symbol]);
        var compilation = CSharpCompilation.Create(
            "EntryGuards",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Target.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: [new Adds(generated).AsSourceGenerator()]), parseOptions: parse,
            optionsProvider: AnalyzerTestHarness.GeneratorOptions(NoProperties));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);

        return updated.WithAnalyzers([new EntryGuardAnalyzer()], Options()).LocatedDiagnosticsAsync();
    }

    /// <summary>A member another generator adds and a part's constructor calls is followed where it can be seen.</summary>
    [Fact]
    public async Task Covered_AHarmlessMemberAnotherGeneratorAdds_IsNoDifference()
    {
        var diagnostics = await WithGenerator(
            "public sealed partial class Part { public Part(int n) { N = n; Init(); } public int N { get; } }",
            "public sealed partial class Part { private void Init() { _ = N; } }", "new Part(1)");

        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Covered_AMemberAnotherGeneratorAddsThatLetsThisOutIsNamed()
    {
        var diagnostics = await WithGenerator(
            "public sealed partial class Part { public Part(int n) { N = n; Init(); } public int N { get; } }",
            "public sealed partial class Part { public static object? Last; private void Init() => Last = this; }", "new Part(1)");

        var message = Assert.Single(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal)).GetMessage(CultureInfo.InvariantCulture);
        Assert.True(message.Contains("`Part.Init`", StringComparison.Ordinal), message);
    }

    [Fact]
    public async Task Covered_AFieldAnotherGeneratorAddsIsNamed()
    {
        var diagnostics = await WithGenerator("public sealed partial record Part(int N);", "public sealed partial record Part { public int Loose; }", "new Part(1)");

        var message = Assert.Single(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal)).GetMessage(CultureInfo.InvariantCulture);
        Assert.True(message.Contains("`Part.Loose`", StringComparison.Ordinal), message);
        Assert.Contains("write it in the source file", message, StringComparison.Ordinal);
    }

    private sealed class Adds(string source) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(context.CompilationProvider, (output, _) => output.AddSource("Other.g.cs", "#nullable enable\n" + source));
    }

    /// <summary>Whether an array is initialized is asked by the settings of the member's file, which the type's own check did not use.</summary>
    [Fact]
    public void Covered_AFactTheTypesOwnSettingsDoNotAsk_IsStillAsked()
    {
        var types = Walking("using System.Collections.Immutable; using Verifiable.Contracts;\n" + Holds("ImmutableArray<int>"), everything: false);
        const string member = "using Verifiable.Contracts;\n" +
            "[Verifiable] public static partial class Target { public static int Run(T t) { VerifiableEntry.Run(t); return 1; } }\n" +
            "[Unverifiable] public static class Probe { public static int Run() => Target.Run(new T(default)); }\n";
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: [Symbol]);
        var compilation = CSharpCompilation.Create(
            "EntryGuards",
            [CSharpSyntaxTree.ParseText(types, parse, path: "Types.cs"), CSharpSyntaxTree.ParseText(member, parse, path: "Target.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse, optionsProvider: new StrictFile("Target.cs"));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);

        var run = Load(Emit((CSharpCompilation)updated));

        var thrown = Assert.Throws<PreconditionViolationException>(() => run());
        Assert.Contains("`t.X` is not a default ImmutableArray", thrown.Because, StringComparison.Ordinal);
    }

    /// <summary>The build's options, with <c>verifiable.non_default_immutable_arrays</c> in one file.</summary>
    private sealed class StrictFile(string path) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions => AnalyzerTestHarness.GeneratorOptions(NoProperties).GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            string.Equals(tree.FilePath, path, StringComparison.Ordinal) ? new Strict() : GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

        private sealed class Strict : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                value = "true";
                return string.Equals(key, "verifiable.non_default_immutable_arrays", StringComparison.Ordinal);
            }
        }
    }

    /// <summary>The steps of one entry check: the values it reaches, counted in the text of the guard.</summary>
    private static int Steps(string types, string parameter, string build)
    {
        var source = "using System; using System.Collections.Immutable; using System.Linq; using Verifiable.Contracts;\npublic sealed record Tag;\n" + types +
            $"[Verifiable] public static partial class Target {{ public static int Run({parameter} t) {{ VerifiableEntry.Run(t); return 1; }} }}\n" +
            $"[Unverifiable] public static class Probe {{ public static int Steps; public static int Run() {{ var v = {build}; Steps = 0; Target.Run(v); return Steps; }} }}\n";
        var compilation = Compile(Walking(source, everything: false), Symbol);
        var guard = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("Target" + EntryGuardEmitter.HintSuffix, StringComparison.Ordinal));
        var counted = guard.GetText().ToString()
            .Replace("w.Step();", "global::Probe.Steps++; w.Step();", StringComparison.Ordinal)
            .Replace("if (!w.Enter(", "global::Probe.Steps++; if (!w.Enter(", StringComparison.Ordinal);
        var tree = CSharpSyntaxTree.ParseText(SourceText.From(counted, System.Text.Encoding.UTF8), (CSharpParseOptions)guard.Options, guard.FilePath);
        return Load(Emit(compilation.ReplaceSyntaxTree(guard, tree)))();
    }

    /// <summary>A stored copy of a <see langword="readonly"/> struct cannot be written through its setters; a class with setters can.</summary>
    [Theory]
    [InlineData("ContractViolation", true)]
    [InlineData("System.Collections.Immutable.ImmutableArray<ContractViolation>", true)]
    [InlineData("RawResult<int, string>", false)]
    public void Covered_AContractsTypeWithSetters_IsUnchangeableOnlyAsAReadOnlyStruct(string type, bool unchangeable)
    {
        var compilation = Compile("using Verifiable.Contracts;\n[Verifiable] public sealed partial record T { public T(" + type + " x) { X = x; VerifiableEntry.Built(this); } " +
            "public " + type + " X { get; } public int N { get; } [Invariant(\"Holds.\")] public bool Holds() => N == 0; }\n");

        var reasons = RuledShape.Of(compilation, compilation.GetTypeByMetadataName("T")!, CancellationToken.None).Reasons;

        Assert.True(reasons.IsEmpty == unchangeable, string.Join("; ", reasons.Select(r => r.Text)));
        Assert.All(reasons, r => Assert.Contains("a type of the contracts library with a setter", r.Text, StringComparison.Ordinal));
    }

    /// <summary>A part of a type parameter may be anything, so the rule of the receiver is run again.</summary>
    [Fact]
    public void Covered_ARuleOverATypeParameter_IsStillAsked()
    {
        const string source = "using Verifiable.Contracts;\npublic class Base { public int N { get; init; } = 1; }\n" +
            "[Verifiable] public sealed partial class Holder<T> where T : Base { public Holder(T item) { VerifiableEntry.Constructor(item); Item = item; VerifiableEntry.Built(this); } " +
            "public T Item { get; } [Invariant(\"Above zero.\")] public bool Present() { VerifiableEntry.Present(this); return Item.N > 0; } " +
            "public int Read() { VerifiableEntry.Read(this); return Item.N; } }\n";
        var compilation = Compile(source, Symbol);

        AssertPasses(compilation, "Holder`1");
        var guard = string.Concat(GuardFiles(compilation));

        Assert.True(guard.Split("v.Present()").Length > 2, guard);
    }

    /// <summary>
    /// A rule is dropped only where nothing the value reaches can be written after its construction, whatever the rule reads.
    /// </summary>
    [Theory]
    [InlineData("int", false)]
    [InlineData("string", false)]
    [InlineData("Color", false)]
    [InlineData("Pos", false)]
    [InlineData("int?", false)]
    [InlineData("(int, string)", false)]
    [InlineData("ImmutableArray<Fixed>", false)]
    [InlineData("Result<Fixed, string>", false)]
    [InlineData("Fixed", false)]
    [InlineData("Node", false)]
    [InlineData("Box<int>", false)]
    [InlineData("Settable", true)]
    [InlineData("Deep", true)]
    [InlineData("Written", true)]
    [InlineData("Based", true)]
    [InlineData("ImmutableArray<Settable>", true)]
    [InlineData("Result<int, Settable>", true)]
    [InlineData("(int, Settable)", true)]
    [InlineData("Box<Settable>", true)]
    [InlineData("Lib.Far", true)]
    [InlineData("Wrapped", true)]
    public void Covered_ARuleIsDroppedOnlyWhereNothingReachedCanBeWritten(string type, bool asked)
    {
        const string types = "using System.Collections.Immutable; using Verifiable.Contracts;\n" +
            "[TypeAlias<int>(\"Above zero.\")] public readonly partial record struct Pos { public static bool IsValid(int value) => value > 0; }\n" +
            "[Verifiable] public enum Color { Red = 1 }\n" +
            "public sealed record Fixed { public int N { get; } }\n" +
            "public sealed record Node { public Node? Next { get; } }\n" +
            "public sealed record Box<TItem> { public TItem? Item { get; } }\n" +
            "public sealed record Settable { public int N { get; init; } }\n" +
            "public sealed record Deep { public Settable? Held { get; } }\n" +
            "public sealed class Written { private readonly int _n; public int N { get => _n; init => _n = value; } }\n" +
            "public class Root { public int N { get; init; } } public sealed class Based : Root { }\n" +
            "[TypeAlias<Settable>(\"Any.\")] public readonly partial record struct Wrapped { public static bool IsValid(Settable value) => true; }\n";
        var library = AnalyzerTestHarness.CompileLibraryReference(
            "using Verifiable.Contracts; namespace Lib; [Verifiable] public sealed class Far { public int N { get; } }", "FarLibrary",
            buildProperties: null, generators: null);
        var source = types + "[Verifiable] public sealed partial record T { public T(" + type + " x) { X = x; VerifiableEntry.Built(this); } public " + type + " X { get; } " +
            "public int N { get; } [Invariant(\"Any.\")] public bool Above() { VerifiableEntry.Above(this); return N == 0; } }\n" +
            "[Verifiable] public static partial class Target { public static int Run(T t) { VerifiableEntry.Run(t); return 1; } }\n";
        var compilation = Compile(source, library);

        AssertPasses(compilation, "T");
        var guard = string.Concat(GuardFiles(compilation).Where(f => f.Contains("Target" + EntryGuardEmitter.HintSuffix, StringComparison.Ordinal)));

        Assert.True(guard.Contains("v.Above()", StringComparison.Ordinal) == asked, guard);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1000)]
    public void Covered_TheCheckDoesNotGrowWithAPartTheConstructionCheckRead(int length)
    {
        const string chain = "/*walk*/[Verifiable] public sealed partial record T { " +
            "public T(Tag tag, T? next) { Tag = tag; Next = next; VerifiableEntry.Built(this); } public Tag Tag { get; } public T? Next { get; } " +
            "[Invariant(\"Tagged.\")] public bool Tagged() { VerifiableEntry.Tagged(this); return Tag is not null; } }\n";

        var steps = Steps(chain, "T", string.Create(CultureInfo.InvariantCulture, $"Enumerable.Range(0, {length}).Aggregate(new T(new Tag(), null), (next, _) => new T(new Tag(), next))"));

        Assert.Equal(1, steps);
    }

    [Fact]
    public void Covered_TheCheckStillGrowsWithTheItemsOfACollection()
    {
        const string held = "[Verifiable] public sealed record Item(Tag Tag);\n" +
            "/*walk*/[Verifiable] public sealed partial record T { public T(ImmutableArray<Item> xs) { Xs = xs; VerifiableEntry.Built(this); } " +
            "public ImmutableArray<Item> Xs { get; } [Invariant(\"Any.\")] public bool Any() { VerifiableEntry.Any(this); return !Xs.IsDefault; } }\n";
        static int Of(string items, int count) =>
            Steps(items, "T", string.Create(CultureInfo.InvariantCulture, $"new T(Enumerable.Range(0, {count}).Select(_ => new Item(new Tag())).ToImmutableArray())"));

        var (one, hundred) = (Of(held, 1), Of(held, 100));
        Assert.True(hundred - one >= 99, string.Create(CultureInfo.InvariantCulture, $"{one} then {hundred}"));
    }
}
