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
        [Verifiable]
        public static partial class Target
        {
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

    private static Assembly LoadAssembly(byte[] image)
    {
        var context = TestLoadContexts.Create("entry");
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
        var values = BrokenValues();
        var probe = "public static class Probe {\n" +
            string.Concat(values.Select((v, i) => string.Create(CultureInfo.InvariantCulture, $"public static int Case{i}() => Target.Run({v});\n"))) + "}\n";
        var walk = Compile(Walking(CoveredTypes + probe, everything: true), Symbol);
        var stop = Compile(Walking(CoveredTypes + probe, everything: false), Symbol);
        AssertPasses(stop, "Outer", "Inner");
        var walked = LoadAssembly(Emit(walk));
        var stopped = LoadAssembly(Emit(stop));

        var expected = values.Select((v, i) => v + " => " + Outcome(walked, i)).ToList();
        var actual = values.Select((v, i) => v + " => " + Outcome(stopped, i)).ToList();

        Assert.Equal(expected, actual);
        Assert.EndsWith("=> passed", expected[0], StringComparison.Ordinal);
        Assert.True(expected.Where(line => line.Contains("=> guard: ", StringComparison.Ordinal)).Skip(15).Any(), string.Join('\n', expected));
        Assert.True(string.Concat(GuardFiles(stop)).Length < string.Concat(GuardFiles(walk)).Length);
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
            [Invariant("Not negative.")] public bool NotNegative() => N >= 0;
        }
        /*walk*/[Verifiable]
        public sealed partial record Holder
        {
            public Holder(Tag tag, Pos p, Leaf leaf, Holder? next) { Tag = tag; P = p; Leaf = leaf; Next = next; VerifiableEntry.Built(this); }
            public Tag Tag { get; }
            public Pos P { get; }
            public Leaf Leaf { get; }
            public Holder? Next { get; }
            [Invariant("Present.")] public bool Present() => P.Value > 0;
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
    private sealed record Asked(string Prelude, string Type, string Argument, string Message);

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

    private static readonly Dictionary<string, Asked> StillAsked = new(StringComparer.Ordinal)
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
            "T", "Raise(new T(new Part(1)))", "`t.X` meets `Part.IsValid`"),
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
            "T", "Raise(new T(new Part(1)))", "`t.X` keeps the `[Invariant]` rules of `Part`"),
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
        (asked.Argument.StartsWith("Raise", StringComparison.Ordinal) ? " static T Raise(T t) { Limits.Floor = 5; return t; }" : string.Empty) + " }\n";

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

    /// <summary>Another generator, which the guard generator does not see, completes the type of a part.</summary>
    [Theory]
    [InlineData("public sealed partial record Part(int N);", "public sealed partial record Part { public int Twice() => N * 2; }", "new Part(1)")]
    [InlineData("public sealed partial record Part(int N);", "public sealed partial record Part { public readonly int Loose; }", "new Part(1)")]
    public async Task Covered_AGeneratedPart_TheViews(string written, string generated, string value)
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

        var diagnostics = await updated.WithAnalyzers([new EntryGuardAnalyzer()], Options()).GetAllDiagnosticsAsync();

        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER009", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be trusted", StringComparison.Ordinal));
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

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(10000)]
    public void Covered_TheCheckDoesNotGrowWithAPartTheConstructionCheckRead(int length)
    {
        const string chain = "/*walk*/[Verifiable] public sealed partial record T { " +
            "public T(Tag tag, T? next) { Tag = tag; Next = next; VerifiableEntry.Built(this); } public Tag Tag { get; } public T? Next { get; } " +
            "[Invariant(\"Tagged.\")] public bool Tagged() => Tag is not null; }\n";

        var steps = Steps(chain, "T", string.Create(CultureInfo.InvariantCulture, $"Enumerable.Range(0, {length}).Aggregate(new T(new Tag(), null), (next, _) => new T(new Tag(), next))"));

        Assert.Equal(1, steps);
    }

    [Fact]
    public void Covered_TheCheckStillGrowsWithTheItemsOfACollection()
    {
        const string held = "[Verifiable] public sealed record Item(Tag Tag);\n" +
            "/*walk*/[Verifiable] public sealed partial record T { public T(ImmutableArray<Item> xs) { Xs = xs; VerifiableEntry.Built(this); } " +
            "public ImmutableArray<Item> Xs { get; } [Invariant(\"Any.\")] public bool Any() => !Xs.IsDefault; }\n";
        static int Of(string items, int count) =>
            Steps(items, "T", string.Create(CultureInfo.InvariantCulture, $"new T(Enumerable.Range(0, {count}).Select(_ => new Item(new Tag())).ToImmutableArray())"));

        var (one, hundred) = (Of(held, 1), Of(held, 100));
        Assert.True(hundred - one >= 99, string.Create(CultureInfo.InvariantCulture, $"{one} then {hundred}"));
    }
}
