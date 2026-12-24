using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #409: a proved method that hands on a part of an incoming value must prove every part its reader assumes, even where
/// the static type says the part is not null. The entry check walks eight parts down from the parameter, and the reader
/// counts from the value it is given, so a part of a part can reach past what was checked.
/// </summary>
public partial class RuntimeEntryGuardTests
{
    private const string Any = """Spec.Ensures<int>(x => x >= int.MinValue, "Any.");""";

    private static string HandOff(string members, string probe = "") => Declarations + $$"""
        [Verifiable]
        public static partial class Target
        {
        {{members}}
        }
        {{probe}}
        """;

    /// <summary>
    /// <paramref name="source"/> with <paramref name="types"/> declared before the class under test. It finds no line
    /// break, so it works on any checkout, and it fails when the class is not there.
    /// </summary>
    private static string Declaring(string source, string types)
    {
        var target = source.IndexOf("public static partial class Target", StringComparison.Ordinal);
        var attribute = target < 0 ? -1 : source.LastIndexOf("[Verifiable]", target, StringComparison.Ordinal);
        Assert.True(attribute >= 0, "No class under test to declare the types before.");
        return source.Insert(attribute, types + "\n");
    }

    private static string Leaf(int depth, string leaf = "Square", string read = ".Size") =>
        $$"""public static int Leaf({{Nested(leaf, depth)}} v) { {{Any}} return v{{ItemPath(depth)}}{{read}}; }""";

    /// <summary>One program per way a value is handed on, where the incoming value is <paramref name="depth"/> tuples deep and its first part is handed on.</summary>
    private static string Members(string kind, int depth)
    {
        var incoming = Nested("Square", depth);
        var part = Nested("Square", depth - 1);
        var leaf = Leaf(depth - 1);
        var path = ItemPath(depth - 1);
        return kind switch
        {
            "argument" => $$"""
                public static int Read({{incoming}} r) { {{Any}} return Leaf(r.Item1); }
                {{leaf}}
                """,
            "local" => $$"""
                public static int Read({{incoming}} r) { {{Any}} var x = r.Item1; return Leaf(x); }
                {{leaf}}
                """,
            "join" => $$"""
                public static int Read({{incoming}} r, {{part}} y, bool c) { {{Any}} var x = c ? r.Item1 : y; return Leaf(x); }
                {{leaf}}
                """,
            "call result" => $$"""
                public static {{part}} Id({{part}} v) => v;
                public static int Read({{incoming}} r) { {{Any}} var x = Id(r.Item1); return x{{path}}.Size; }
                """,
            "loop entry" => $$"""
                public static int Read({{incoming}} r, {{part}} y, int n)
                {
                    Spec.Requires(n >= 0);
                    {{Any}}
                    var x = r.Item1; var i = 0;
                    while (i < n) { Spec.Decreases(n - i, "Down."); Spec.LoopInvariant(i >= 0 && i <= n, "In range."); x = y; i = i + 1; }
                    return x{{path}}.Size;
                }
                """,
            "loop pass" => $$"""
                public static int Read({{incoming}} r, {{part}} y, int n)
                {
                    Spec.Requires(n >= 0);
                    {{Any}}
                    var x = y; var i = 0;
                    while (i < n) { Spec.Decreases(n - i, "Down."); Spec.LoopInvariant(i >= 0 && i <= n, "In range."); x = r.Item1; i = i + 1; }
                    return x{{path}}.Size;
                }
                """,
            "element" => $$"""
                public static int Read(ImmutableArray<{{part}}> a) { {{Any}} return !a.IsDefault && a.Length > 0 ? Leaf(a[0]) : 0; }
                {{leaf}}
                """,
            "nullable" => $$"""
                public static int Read({{part}}? n) { {{Any}} return n.HasValue ? Leaf(n.Value) : 0; }
                {{leaf}}
                """,
            "result" => $$"""
                public static int Read(Result<{{part}}, int> n) { {{Any}} return n.IsSuccess ? Leaf(n.Value) : 0; }
                {{leaf}}
                """,
            "with" => $$"""
                public static int Read({{incoming}} r) { {{Any}} var x = r.Item1 with { Item2 = 1 }; return Leaf(x); }
                {{leaf}}
                """,
            "collection" => $$"""public static ImmutableArray<{{part}}> Read({{incoming}} r) => [r.Item1];""",
            "added item" => $$"""public static ImmutableList<{{part}}> Read({{incoming}} r, ImmutableList<{{part}}> l) => l.Add(r.Item1);""",
            "array argument" => $$"""
                public static int Read((ImmutableArray<{{Nested("Square", depth - 2)}}>, int) r) { {{Any}} return Take(r.Item1); }
                public static int Take(ImmutableArray<{{Nested("Square", depth - 2)}}> a) { {{Any}} return 0; }
                """,
            "queried" => $$"""
                public static int Read((ImmutableArray<{{Nested("Square", depth - 2)}}>, int) r)
                {
                    {{Any}}
                    if (r.Item1.IsDefault) return 0;
                    var w = r.Item1.Where(x => true).ToImmutableArray();
                    return w.Length > 0 ? Take(w[0]) : 0;
                }
                public static int Take({{Nested("Square", depth - 2)}} v) { {{Any}} return v{{ItemPath(depth - 2)}}.Size; }
                """,
            "struct in a loop" => $$"""
                [Verifiable] public readonly record struct Holder({{Nested("Square", depth - 2)}} Item);
                public static int Read((Holder, int) r, Holder y, int n)
                {
                    Spec.Requires(n >= 0);
                    {{Any}}
                    var x = y; var i = 0;
                    while (i < n) { Spec.Decreases(n - i, "Down."); Spec.LoopInvariant(i >= 0 && i <= n, "In range."); x = r.Item1; i = i + 1; }
                    return x.Item{{ItemPath(depth - 2)}}.Size;
                }
                """,
            "cast" => $$"""
                public static int Read((ImmutableList<{{Nested("Square", depth - 2)}}>, int) r) { {{Any}} var x = (ImmutableList<{{Nested("Square", depth - 2)}}>)r.Item1; return x.Count; }
                """,
            "return" => $$"""public static {{part}} Read({{incoming}} r) => r.Item1;""",
            "constructor" => $$"""
                [Verifiable] public sealed record Holder({{part}} Item);
                public static Holder Read({{incoming}} r) => new Holder(r.Item1);
                """,
            "initializer" => $$"""
                [Verifiable] public sealed record Holder { public {{part}} Item { get; init; } }
                public static Holder Read({{incoming}} r, Holder h) => h with { Item = r.Item1 };
                """,
            "tuple" => $$"""
                public static int Read({{incoming}} r) { {{Any}} return Two((r.Item1, 1)); }
                public static int Two({{Nested("Square", depth)}} v) { {{Any}} return v{{ItemPath(depth)}}.Size; }
                """,
            "receiver" => $$"""
                [Verifiable] public readonly record struct Holder({{part}} Item)
                {
                    public int Size() { {{Any}} return Item{{path}}.Size; }
                }
                public static int Read((Holder, int) r) { {{Any}} return r.Item1.Size(); }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind."),
        };
    }

    /// <summary><see cref="Build"/> with <c>VerifiableNonDefaultImmutableArrays</c> set.</summary>
    private static async Task<(string Id, string Message)[]> BuildNonDefault(string source)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            source, new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.VerifiableNonDefaultImmutableArrays"] = "true" },
            new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => (d.Id, Message: d.GetMessage(CultureInfo.InvariantCulture))).ToArray();
        Assert.DoesNotContain(errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id is "AD0001" or "VER104");
        return errors;
    }

    private static string Built(int depth) => new string('(', depth) + "new Square(1)" + string.Concat(Enumerable.Repeat(", 0)", depth));

    private static bool Refused((string Id, string Message)[] errors) =>
        errors.Length > 0 && errors.All(e => e.Id is "VER102" or "VER101") && errors.Any(e => e.Message.Contains("null", StringComparison.Ordinal));

    /// <summary>The part handed on is nine parts from what was checked, so the hand-off is not proved.</summary>
    [Theory]
    [InlineData("argument")]
    [InlineData("local")]
    [InlineData("join")]
    [InlineData("call result")]
    [InlineData("loop entry")]
    [InlineData("loop pass")]
    [InlineData("return")]
    [InlineData("constructor")]
    [InlineData("initializer")]
    [InlineData("element")]
    [InlineData("nullable")]
    [InlineData("result")]
    [InlineData("with")]
    [InlineData("array argument")]
    [InlineData("queried")]
    [InlineData("struct in a loop")]
    [InlineData("cast")]
    public async Task APartPastTheCheck_HandedOn_IsRefused(string kind)
    {
        var errors = await Build(Query(HandOff(Members(kind, 9)))).ConfigureAwait(true);
        Assert.True(Refused(errors), "PROVED: " + Shown(errors));
    }

    /// <summary>The same hand-offs one level higher, where every part was checked, keep their verdict.</summary>
    [Theory]
    [InlineData("argument")]
    [InlineData("local")]
    [InlineData("join")]
    [InlineData("call result")]
    [InlineData("loop entry")]
    [InlineData("loop pass")]
    [InlineData("return")]
    [InlineData("constructor")]
    [InlineData("initializer")]
    [InlineData("tuple")]
    [InlineData("element")]
    [InlineData("nullable")]
    [InlineData("result")]
    [InlineData("with")]
    [InlineData("collection")]
    [InlineData("added item")]
    [InlineData("array argument")]
    [InlineData("queried")]
    [InlineData("struct in a loop")]
    [InlineData("cast")]
    public async Task APartAtTheLastCheckedDepth_HandedOn_IsProved(string kind)
    {
        var errors = await Build(Query(HandOff(Members(kind, 8)))).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A query's result holds what its lambda gives, as deep as that was read.</summary>
    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public async Task AMappedItemPastTheCheck_IsRefused(int depth, bool proved)
    {
        var errors = await Build(Query(HandOff($$"""
            public static ImmutableArray<{{Nested("Square", depth - 2)}}> Read(ImmutableArray<{{Nested("Square", depth - 1)}}> a)
            {
                Spec.Requires(!a.IsDefault);
                return a.Select(e => e.Item1).ToImmutableArray();
            }
            """))).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : Refused(errors), Shown(errors));
    }

    /// <summary>A parameter passed on as it came is read from the same depth, however deep its parts are.</summary>
    [Theory]
    [InlineData(9)]
    [InlineData(11)]
    public async Task AParameterPassedOnUnchanged_IsProved(int depth)
    {
        var array = "ImmutableArray<" + Nested("Square", depth) + ">";
        var errors = await Build(HandOff($$"""
            public static int Read({{Nested("Square", depth)}} r, {{array}} a) { {{Any}} return Two(r, a); }
            public static int Two({{Nested("Square", depth)}} r, {{array}} a) { {{Any}} return 0; }
            public static {{Nested("Square", depth)}} Same({{Nested("Square", depth)}} r) => r;
            """)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A receiver is read by its member as a parameter is: <c>this.Item</c> is assumed eight parts down from <c>this</c>.</summary>
    [Theory]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public async Task APartOfAReceiver_PastTheCheck_IsRefused(int depth, bool proved)
    {
        // The leaf is depth + 1 parts below the parameter: r.Item1, Item, then depth - 1 tuples.
        var errors = await Build(HandOff(Members("receiver", depth))).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : Refused(errors), Shown(errors));
    }

    /// <summary>The value handed on is itself the part past the check.</summary>
    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public async Task AValuePastTheCheck_HandedOn_IsRefused(int depth, bool proved)
    {
        var errors = await Build(HandOff($$"""
            public static int Read({{Nested("Square", depth)}} r) { {{Any}} return Leaf(r{{ItemPath(depth)}}); }
            public static int Leaf(Square v) { {{Any}} return v.Size; }
            """)).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : Refused(errors), Shown(errors));
    }

    /// <summary>A null test proves the <c>Value</c> of a success past the check; nothing is assumed of the <c>Error</c>.</summary>
    [Fact]
    public async Task ATestedResultValuePastTheCheck_IsProved_AndItsErrorIsNotAskedFor()
    {
        var path = "r" + ItemPath(8);
        var errors = await Build(HandOff($$"""
            public static int Read({{Nested("Result<Square, Square>", 8)}} r)
            {
                {{Any}}
                if ({{path}}.IsSuccess && {{path}}.Value == null) return 0;
                return Take({{path}});
            }
            public static int Take(Result<Square, Square> x) { {{Any}} return x.IsSuccess ? x.Value.Size : 0; }
            """)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>The check's own guard proves a part past the depth, so a program that tests it keeps its verdict.</summary>
    [Fact]
    public async Task APartPastTheCheck_ThatIsTested_IsProved()
    {
        var errors = await Build(HandOff($$"""
            public static int Read({{Nested("Square", 9)}} r) { {{Any}} if (r{{ItemPath(9)}} == null) return 0; return Leaf(r.Item1); }
            {{Leaf(8)}}
            """)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A value built here is what it was built from, however deep it is.</summary>
    [Fact]
    public async Task ADeepValueBuiltHere_IsProved()
    {
        var value = "new Square(1)";
        for (var i = 0; i < 9; i++) value = $"({value}, 0)";
        var errors = await Build(HandOff($$"""
            public static int Read((Square, int) r) { {{Any}} return Leaf({{value}}); }
            {{Leaf(9)}}
            """)).ConfigureAwait(true);
        // The reader assumes eight parts of the ninth, so it cannot read the leaf; the caller that built it is proved.
        Assert.True(errors.All(e => e.Message.Contains("receiver", StringComparison.OrdinalIgnoreCase)) && errors.Length == 1, Shown(errors));
    }

    /// <summary>
    /// Only checked code makes a proved record, and each construction proves its parts, so the depth starts again at a
    /// record's field: a chain of records and a recursive record keep their verdict.
    /// </summary>
    [Theory]
    [InlineData("public static int Read(Box<Box<Box<Box<Box<Box<Box<Box<Box<Box<Square>>>>>>>>>> r) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Nine(r.Value); } public static int Nine(Box<Box<Box<Box<Box<Box<Box<Box<Box<Square>>>>>>>>> v) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return 0; }")]
    [InlineData("public static int Len(Node n) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return n.Value.Size; } public static int Go(Node n) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Len(n); } public static Node Same(Node n) => n; public static Node Cons(Square s, Node n) => new Node(s, n); public static int InTuple((Node, int) t) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Len(t.Item1); }")]
    public async Task ADeepRecordOnlyCheckedCodeCanBuild_KeepsItsVerdict(string members)
    {
        var errors = await Build(Declaring(HandOff(members), "[Verifiable] public sealed record Box<T>(T Value);\n[Verifiable] public sealed record Node(Square Value, Node? Tail);")).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A recursive record that is not proved, taken out of a tuple: its own field is assumed once, so nothing is past the check.</summary>
    [Fact]
    public async Task ARecursiveRecordThatIsNotProved_HandedOn_KeepsItsVerdict()
    {
        var errors = await Build(Declaring(HandOff("""
            public static int Len(Dto d) { Spec.Ensures<int>(x => x >= int.MinValue, "Any."); return d.S.Size; }
            public static int Go((Dto, int) t) { Spec.Ensures<int>(x => x >= int.MinValue, "Any."); return Len(t.Item1); }
            """), "public sealed record Dto(Square S, Dto? Next);")).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>
    /// What a proved record holds was checked when the record was made, so a part taken from it counts from zero; and the
    /// record itself, taken out of a tuple, has nothing past the check. A failure's <c>Error</c> is assumed of nowhere.
    /// </summary>
    [Theory]
    [InlineData("public static int Read(Holder h) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Leaf(h.Item); }")]
    [InlineData("public static int Read((Small, int) r) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Take(r.Item1); } public static int Take(Small h) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return 0; }")]
    [InlineData("public static int Read((Result<int, DEEP>, int) r) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Take(r.Item1); } public static int Take(Result<int, DEEP> h) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return 0; }")]
    public async Task APartNothingCanBePastTheCheckIn_KeepsItsVerdict(string members)
    {
        var deep = Nested("Square", 8);
        var errors = await Build(Declaring(HandOff(members.Replace("DEEP", deep, StringComparison.Ordinal) + "\n" + Leaf(8))
            , "[Verifiable] public sealed record Holder(" + deep + " Item);\n[Verifiable] public sealed record Small(" + Nested("Square", 7) + " Item);")).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A rule of a type alias or of an <c>[Invariant]</c> type past the check is refused at the hand-off too.</summary>
    [Theory]
    [InlineData("PosInt", ".Value")]
    [InlineData("Account", ".Balance")]
    public async Task ARulePastTheCheck_HandedOn_IsRefused(string leaf, string read)
    {
        var errors = await Build(HandOff($$"""
            public static int Read({{Nested(leaf, 9)}} r, {{Nested(leaf, 8)}} y, int n)
            {
                Spec.Requires(n >= 0);
                {{Any}}
                var x = y; var i = 0;
                while (i < n) { Spec.Decreases(n - i, "Down."); Spec.LoopInvariant(i >= 0 && i <= n, "In range."); x = r.Item1; i = i + 1; }
                return Leaf(x);
            }
            {{Leaf(8, leaf, read)}}
            """)).ConfigureAwait(true);
        Assert.True(errors.Length > 0 && errors.All(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), "PROVED: " + Shown(errors));
    }

    /// <summary>
    /// A loop's head assumes a bare array it carries is not default, though the array has no parts: the value is checked on
    /// entry and after each pass.
    /// </summary>
    [Theory]
    [InlineData("var x = r{P};", "x = y;", 9, false)]
    [InlineData("var x = y;", "x = r{P};", 9, false)]
    [InlineData("var x = r{P};", "x = y;", 8, true)]
    [InlineData("var x = y;", "x = r{P};", 8, true)]
    public async Task ABareArrayPastTheCheck_CarriedRoundALoop_IsRefused(string entry, string pass, int depth, bool proved)
    {
        var path = ItemPath(depth);
        var source = HandOff($$"""
            public static int Read({{Nested("ImmutableArray<int>", depth)}} r, ImmutableArray<int> y)
            {
                {{Any}}
                {{entry.Replace("{P}", path, StringComparison.Ordinal)}}
                var i = 0;
                while (i < 1) { Spec.Decreases(1 - i, "Down."); Spec.LoopInvariant(i >= 0 && i <= 1, "In range."); {{pass.Replace("{P}", path, StringComparison.Ordinal)}} i = i + 1; }
                return x.Length;
            }
            """);
        var errors = await BuildNonDefault(source).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : errors.Length > 0 && errors.All(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), Shown(errors));
    }

    /// <summary>A receiver path long enough to be given a name of its own keeps the depth it was read at.</summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public async Task ALongReceiverPath_KeepsItsDepth(int itemDepth, bool proved)
    {
        // The leaf is 4 + 1 + itemDepth parts below the parameter: r's four tuples, Item, then itemDepth tuples.
        var errors = await Build(HandOff($$"""
            [Verifiable] public readonly record struct Holder({{Nested("Square", itemDepth)}} Item)
            {
                public int Size() { {{Any}} return Item{{ItemPath(itemDepth)}}.Size; }
            }
            public static int Read({{Nested("Holder", 4)}} r) { {{Any}} return r{{ItemPath(4)}}.Size(); }
            """)).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : Refused(errors), Shown(errors));
    }

    /// <summary>A <c>Nullable&lt;T&gt;</c> made of a part holds it one level up, so its items are as deep as the part's.</summary>
    [Fact]
    public async Task APartWrappedInANullable_KeepsItsDepth()
    {
        var array = "ImmutableArray<" + Nested("Square", 6) + ">";
        var errors = await Build(HandOff($$"""
            public static int Read(({{array}}, int) r) { {{Any}} {{array}}? x = r.Item1; return Take(x); }
            public static int Take({{array}}? x) { {{Any}} return 0; }
            """)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A part further than the reader walks is not asked for, however deep the value it is in was read.</summary>
    [Fact]
    public async Task APartPastWhatTheReaderAssumes_IsNotAskedFor()
    {
        var errors = await Build(Declaring(HandOff($$"""
            public static int Read({{Nested("Dto", 9)}} r) { {{Any}} if (r{{ItemPath(9)}} == null) return 0; return Take(r.Item1); }
            public static int Take({{Nested("Dto", 8)}} v) { {{Any}} return 0; }
            """), "public sealed record Dto(Square S);")).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>
    /// A value read out of a .NET value (a pair's key or value, a grouping's key) is one part inside it, as a tuple's
    /// element is, though the model gives it a new name: the leaf is <paramref name="depth"/> parts below the parameter.
    /// </summary>
    private static (string Members, string Passed) ReadOut(string kind, int depth)
    {
        var one = Nested("Square", depth - 1);
        var two = Nested("Square", depth - 2);
        var oneNull = Nested("Square?", depth - 1);
        var twoNull = Nested("Square?", depth - 2);
        static string Take(string part, int down) => $$"""public static int Take({{part}} v) { {{Any}} return v{{ItemPath(down)}}.Size; }""";
        static string Read(string parameter, string result) => $$"""public static int Read({{parameter}} t) { {{Any}} return {{result}}; }""";
        return kind switch
        {
            "value" => (Read($"KeyValuePair<int, {one}>", "Take(t.Value)") + Take(one, depth - 1),
                $"new KeyValuePair<int, {oneNull}>(0, default)!"),
            "key" => (Read($"KeyValuePair<{one}, int>", "Take(t.Key)") + Take(one, depth - 1),
                $"new KeyValuePair<{oneNull}, int>(default, 0)!"),
            "value in a tuple" => (Read($"(KeyValuePair<int, {two}>, int)", "Take(t.Item1.Value)") + Take(two, depth - 2),
                $"(new KeyValuePair<int, {twoNull}>(0, default), 0)!"),
            "value of an element" => (Read($"ImmutableArray<KeyValuePair<int, {two}>>", "!t.IsDefault && t.Length > 0 ? Take(t[0].Value) : 0") + Take(two, depth - 2),
                $"ImmutableArray.Create(new KeyValuePair<int, {twoNull}>(0, default))!"),
            "key of a grouping" => (Read($"IGrouping<{one}, int>", "Take(t.Key)") + Take(one, depth - 1), string.Empty),
            "open merge" => ($$"""
                public static int Read((ImmutableArray<{{two}}>, ImmutableList<{{two}}>) t, bool c)
                {
                    {{Any}}
                    IReadOnlyList<{{two}}> x = t.Item1;
                    if (c) x = t.Item2;
                    return Count(x);
                }
                public static int Count(IReadOnlyList<{{two}}> v) { {{Any}} return 0; }
                """, string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind."),
        };
    }

    private static string Pairs(string source) => Query(source).Replace("using System.Linq;", "using System.Linq;\nusing System.Collections.Generic;", StringComparison.Ordinal);

    [Theory]
    [InlineData("value", 9, false)]
    [InlineData("key", 9, false)]
    [InlineData("value in a tuple", 9, false)]
    [InlineData("value of an element", 9, false)]
    [InlineData("key of a grouping", 9, false)]
    [InlineData("open merge", 9, false)]
    [InlineData("value", 8, true)]
    [InlineData("key", 8, true)]
    [InlineData("value in a tuple", 8, true)]
    [InlineData("value of an element", 8, true)]
    [InlineData("key of a grouping", 8, true)]
    public async Task AValueReadOutOfADotNetValue_IsOnePartDeeper(string kind, int depth, bool proved)
    {
        var errors = await Build(Pairs(HandOff(ReadOut(kind, depth).Members))).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : errors.Length > 0 && errors.All(e => e.Id is "VER102" or "VER101"), Shown(errors));
    }

    /// <summary>The same, run: unproved code passes a pair whose value holds a null, and the reader throws.</summary>
    [Theory]
    [InlineData("value")]
    [InlineData("key")]
    [InlineData("value in a tuple")]
    [InlineData("value of an element")]
    public async Task AValueReadOutOfAPair_PassedByUnprovedCode_IsNotProved_AndItThrows(string kind)
    {
        var (members, passed) = ReadOut(kind, 9);
        var source = Pairs(HandOff(members, $$"""
            public static class Probe
            {
                public static int Run() => Target.Read({{passed}});
            }
            """));
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => e.Id is "VER102" or "VER101"), "PROVED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>
    /// Generic code is proved without looking inside its type parameters, so what reaches a parameter declared with one
    /// is checked as far below the type parameter as a reader of it assumes. The leaf is <paramref name="depth"/> parts
    /// below the parameter of <c>Read</c>, and one tuple less below the type argument.
    /// </summary>
    private static (string Members, string Passed) Generic(string kind, int depth)
    {
        var inner = Nested("Square", depth - 1);
        var innerNull = Nested("Square?", depth - 1);
        var read = $$"""public static int Take({{inner}} v) { {{Any}} return v{{ItemPath(depth - 1)}}.Size; }""";
        static string Read(string parameter, string body) => $$"""public static int Read({{parameter}} t) { {{Any}} {{body}} }""";
        const string get = "public static T Get<T>((T, int) p) => p.Item1;";
        var tuple = $"(default({innerNull}), 0)!";
        var (members, passed) = kind switch
        {
            "result" => (get + Read($"({inner}, int)", "return Take(Get(t));"), tuple),
            "generic calling generic" => (get + "public static T Twice<T>((T, int) p) => Get(p);" + Read($"({inner}, int)", "return Take(Twice(t));"), tuple),
            "generic type" => ("[Verifiable] public static class G<T> { public static T Get((T, int) p) => p.Item1; }" + Read($"({inner}, int)", $"return Take(G<{inner}>.Get(t));"), tuple),
            "generic box" => ("[Verifiable] public sealed record Box<T>(T Value); public static Box<T> Wrap<T>((T, int) p) => new Box<T>(p.Item1);" + Read($"({inner}, int)", "var b = Wrap(t); return b != null ? Take(b.Value) : 0;"), tuple),
            "recursive holder" => ("[Verifiable] public sealed record Node<T>(T Value, Node<T>? Next); public static Node<T> Wrap<T>((T, int) p) => new Node<T>(p.Item1, null);" + Read($"({inner}, int)", "var b = Wrap(t); return b != null ? Take(b.Value) : 0;"), tuple),
            "extension" => ("public static T First<T>(this (T, int) p) => p.Item1;" + Read($"({inner}, int)", "return Take(t.First());"), tuple),
            "collection item" => ("public static T Head<T>(ImmutableArray<T> a) { Spec.Requires(!a.IsDefault && a.Length > 0); return a[0]; }" +
                Read($"ImmutableArray<{inner}>", "return !t.IsDefault && t.Length > 0 ? Take(Head(t)) : 0;"), $"ImmutableArray.Create(default({innerNull}))!"),
            "nullable" => ("public static T Value<T>(T? p) where T : struct { Spec.Requires(p.HasValue); return p.Value; }" +
                Read($"{inner}?", "return t.HasValue ? Take(Value(t)) : 0;"), $"({innerNull}?)default({innerNull})!"),
            "result payload" => ("public static T Value<T>(Result<T, int> p) { Spec.Requires(p.IsSuccess); return p.Value; }" +
                Read($"Result<{inner}, int>", "return t.IsSuccess ? Take(Value(t)) : 0;"), $"Result<{innerNull}, int>.Ok(default)!"),
            "generic receiver" => ($$"""
                [Verifiable] public readonly record struct Holder<T>((T, int) Pair) { public T Get() => Pair.Item1; }
                """ + $$"""public static int Read(Holder<{{Nested("Square", depth - 2)}}> t) { {{Any}} return Take(t.Get()); }""" +
                $$"""public static int Take({{Nested("Square", depth - 2)}} v) { {{Any}} return v{{ItemPath(depth - 2)}}.Size; }""",
                $"default(Target.Holder<{Nested("Square?", depth - 2)}>)!"),
            "generic store" => ("""
                [Verifiable] public sealed record Box<T> { public (T, int) Pair { get; init; } }
                public static T First<T>(Box<T> b) => b.Pair.Item1;
                """ + $$"""public static int Read(({{inner}}, int) t, Box<{{inner}}> b) { {{Any}} return Take(First(b with { Pair = t })); }""",
                $"{tuple}, new Target.Box<{innerNull}>()!"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind."),
        };
        return (kind is "generic receiver" ? members : members + "\n" + read, passed);
    }

    public static TheoryData<string> GenericForms() =>
        ["result", "generic calling generic", "generic type", "generic box", "recursive holder", "extension", "collection item", "nullable", "result payload", "generic receiver", "generic store"];

    [Theory]
    [MemberData(nameof(GenericForms))]
    public async Task APartBelowATypeParameter_PastTheCheck_IsNotProved_AndItThrows(string kind)
    {
        var (members, passed) = Generic(kind, 9);
        var source = HandOff(members, $$"""
            public static class Probe
            {
                public static int Run() => Target.Read({{passed}});
            }
            """);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => e.Id is "VER102" or "VER101"), "PROVED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    [Theory]
    [MemberData(nameof(GenericForms))]
    public async Task APartBelowATypeParameter_AtTheLastCheckedDepth_IsProved(string kind)
    {
        var errors = await Build(HandOff(Generic(kind, 8).Members)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>
    /// Code that is not proved calls generic code too, and passes on the checked type it built to a proved reader, which
    /// takes what that type holds as checked: the boundary check of the generic call reaches below the type parameter.
    /// </summary>
    [Theory]
    [InlineData(9)]
    [InlineData(8)]
    public async Task AGenericBoxBuiltForUnprovedCode_IsCheckedBelowItsTypeParameter(int depth)
    {
        var inner = Nested("Square", depth - 1);
        var source = HandOff($$"""
            [Verifiable] public sealed record Box<T>(T Value);
            public static Box<T> Wrap<T>((T, int) p) => new Box<T>(p.Item1);
            public static int Read(Box<{{inner}}> b) { {{Any}} return b != null ? Take(b.Value) : 0; }
            public static int Take({{inner}} v) { {{Any}} return v{{ItemPath(depth - 1)}}.Size; }
            """, $$"""
            public static class Probe
            {
                public static int Run() => Target.Read(Target.Wrap<{{inner}}>((default({{Nested("Square?", depth - 1)}}), 0)!));
            }
            """);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER008", StringComparison.Ordinal)), "NOT REPORTED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>Where there is nothing to lose below the type parameter, or checked code already holds it, the verdict stays.</summary>
    [Theory]
    [InlineData("int")]
    [InlineData("string")]
    [InlineData("deep primitives")]
    [InlineData("chain of records")]
    [InlineData("ordinary helper")]
    public async Task AGenericCallWithNothingPastTheCheck_KeepsItsVerdict(string kind)
    {
        var boxes = "Square";
        for (var i = 0; i < 10; i++) boxes = "Box<" + boxes + ">";
        var argument = kind switch
        {
            "int" => "int",
            "string" => "string",
            "deep primitives" => Nested("int", 12),
            "chain of records" => boxes,
            _ => "Square",
        };
        var members = string.Equals(kind, "ordinary helper", StringComparison.Ordinal)
            ? "public static T Pick<T>(T a, T b, bool first) => first ? a : b; public static int Read(Square a, Square b) { Spec.Ensures<int>(x => x >= int.MinValue, \"Any.\"); return Pick(a, b, true).Size; }"
            : $"public static T Get<T>((T, int) p) => p.Item1; public static {argument} Read(({argument}, int) t) => Get(t);";
        var errors = await Build(Declaring(HandOff(members), "[Verifiable] public sealed record Box<T>(T Value);")).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A type parameter deeper than a reader looks in the declared type is still found, so its parts are checked.</summary>
    [Theory]
    [InlineData("parameter", 10)]
    [InlineData("parameter", 11)]
    [InlineData("receiver", 10)]
    public async Task ATypeParameterDeeperThanAReaderLooks_HandedOn_IsRefused(string kind, int depth)
    {
        var generic = Nested("T", depth);
        var path = ItemPath(depth);
        var incoming = Nested("(Square, int)", depth);
        var get = string.Equals(kind, "receiver", StringComparison.Ordinal)
            ? $$"""
                [Verifiable] public sealed record H<T>({{generic}} V) where T : struct { public T Get(int n) { Spec.Requires(n >= 0); Spec.Decreases(n, "Down."); return n == 0 ? V{{path}} : Get(n - 1); } }
                public static int Read({{incoming}} r) { {{Any}} var x = new H<(Square, int)>(r).Get(1); return Take(x); }
                """
            : $$"""
                public static T Get<T>({{generic}} p) where T : struct => p{{path}};
                public static int Read({{incoming}} r) { {{Any}} var x = Get(r); return Take(x); }
                """;
        var source = HandOff(get + $$"""

            public static int Take((Square, int) y) { {{Any}} return y.Item1.Size; }
            """, $$"""
            public static class Probe
            {
                public static int Run() => Target.Read(default({{Nested("(Square?, int)", depth)}})!);
            }
            """);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal) && e.Message.Contains("Target.Read", StringComparison.Ordinal)), "NOT REFUSED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>
    /// An operation that builds a holder round items holds them one level up, and the count it keeps takes no depth with
    /// it: an item of the holder is as far below the checked value as the item it was built from.
    /// </summary>
    [Theory]
    [InlineData("zip", 8, true)]
    [InlineData("zip", 9, false)]
    [InlineData("zip list", 8, true)]
    [InlineData("zip list", 9, false)]
    [InlineData("select record", 8, true)]
    [InlineData("select record", 9, false)]
    [InlineData("pair", 8, true)]
    [InlineData("pair", 9, false)]
    [InlineData("tuple", 8, true)]
    [InlineData("tuple", 9, false)]
    public async Task AnItemOfAHolderBuiltRoundItems_IsAsDeepAsTheItem(string kind, int nesting, bool proved)
    {
        // The parameter's pair and the collection's item are two of the levels.
        var parts = nesting - 2;
        var item = Nested("Square", parts);
        var body = kind switch
        {
            "zip" => "var t = r.Item1.Zip(r.Item1).ToImmutableArray(); return t.Length > 0 ? Leaf(t[0].First) : 0;",
            "zip list" => "var t = r.Item1.Zip(r.Item1).ToImmutableList(); return t.Count > 0 ? Leaf(t[0].Second) : 0;",
            "select record" => "var t = r.Item1.Select(x => new W(x)).ToImmutableArray(); return t.Length > 0 ? Leaf(t[0].V) : 0;",
            "pair" => $"if (r.Item1.Length == 0) return 0; var p = new KeyValuePair<int, {item}>(0, r.Item1[0]); return Leaf(p.Value);",
            _ => "if (r.Item1.Length == 0) return 0; var t = ImmutableArray.Create((r.Item1[0], 1)); return Leaf(t[0].Item1);",
        };
        var members = $$"""
            public static int Read((ImmutableArray<{{item}}>, int) r) { {{Any}} if (r.Item1.IsDefault) return 0; {{body}} }
            {{Leaf(parts)}}
            """;
        string Source(string probe) => Declaring(Pairs(HandOff(members, probe)), $"[Verifiable] public sealed record W({item} V);");

        var errors = await Build(Source("")).ConfigureAwait(true);
        if (proved)
        {
            Assert.True(errors.Length == 0, Shown(errors));
            return;
        }

        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), "NOT REFUSED: " + Shown(errors));
        var run = Load(Emit(Compile(Source($$"""
            public static class Probe
            {
                public static int Run() => Target.Read((System.Collections.Immutable.ImmutableArray.Create(default({{Nested("Square?", parts)}})!), 0));
            }
            """))));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>
    /// Two types that differ only in the nullable annotations of their parts are two types to the search for what a
    /// reader assumes: what the nullable one needs says nothing of the other.
    /// </summary>
    [Theory]
    [InlineData("tuples", true)]
    [InlineData("tuples", false)]
    [InlineData("arrays", true)]
    [InlineData("arrays", false)]
    public async Task ATypeMetWithAndWithoutNullableParts_IsSearchedAsEach(string kind, bool nullableFirst)
    {
        var arrays = string.Equals(kind, "arrays", StringComparison.Ordinal);
        var parts = arrays ? 6 : 7;
        string Held(string leaf) => arrays ? $"System.Collections.Immutable.ImmutableArray<{Nested(leaf, parts)}>" : Nested(leaf, parts);
        var (first, second) = nullableFirst ? ("Square?", "Square") : ("Square", "Square?");
        var pair = $"({Held(first)}, {Held(second)})";
        var strict = nullableFirst ? "v.Item2" : "v.Item1";
        var read = arrays
            ? $"if ({strict}.IsDefault || {strict}.Length == 0) return 0; return {strict}[0]{ItemPath(parts)}.Size;"
            : $"return {strict}{ItemPath(parts)}.Size;";
        string Value(string leaf)
        {
            var value = string.Equals(leaf, "Square", StringComparison.Ordinal) ? $"default({Nested("Square?", parts)})!" : $"default({Nested("Square?", parts)})";
            return arrays ? $"System.Collections.Immutable.ImmutableArray.Create<{Nested(leaf, parts)}>({value})" : value;
        }

        var source = HandOff($$"""
            public static int Read(({{pair}}, int) r) { {{Any}} return Leaf(r.Item1); }
            public static int Leaf({{pair}} v) { {{Any}} {{read}} }
            """, $$"""
            public static class Probe
            {
                public static int Run() => Target.Read((({{Value(first)}}, {{Value(second)}}), 0));
            }
            """);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), "NOT REFUSED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>
    /// The default of a value type breaks a fact where any part of it does, though a part of the same type but for its
    /// nullable annotations was looked at first.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADefaultStructHoldingATypeWithAndWithoutNullableParts_IsReported(bool nullableFirst)
    {
        var (first, second) = nullableFirst ? ("(Square?, int)", "(Square, int)") : ("(Square, int)", "(Square?, int)");
        var strict = nullableFirst ? "p.B" : "p.A";
        var source = Declaring(HandOff(
            $$"""public static int Read(Pair p) { {{Any}} return {{strict}}.Item1.Size; }""",
            """
            public static class Probe
            {
                public static int Run() => Target.Read(default(Pair));
            }
            """), $"[Verifiable] public readonly record struct Pair(({first}, int) A, ({second}, int) B);")
            .Replace("p.B.Item1.Size", "p.B.Item1.Item1.Size", StringComparison.Ordinal)
            .Replace("p.A.Item1.Size", "p.A.Item1.Item1.Size", StringComparison.Ordinal);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER008", StringComparison.Ordinal)), "NOT REPORTED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>
    /// One generic struct has one datatype for all the annotations of its arguments, so how deep a part of it was read is
    /// not taken from whichever of them was met first.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFieldOfAGenericStructMetWithBothAnnotations_KeepsItsDepth(bool nullableFirst)
    {
        var strict = $"(({"Held<" + Nested("Square", 6) + ">"}, int), int) r";
        var loose = $"Held<{Nested("Square?", 6)}> seed";
        var parameters = nullableFirst ? $"{loose}, {strict}" : $"{strict}, {loose}";
        var source = Declaring(HandOff(
            $$"""
            public static int Read({{parameters}}) { {{Any}} return Leaf(r.Item1.Item1.V); }
            {{Leaf(6)}}
            """, $$"""
            public static class Probe
            {
                public static int Run() => Target.Read(default, default);
            }
            """), "[Verifiable] public readonly record struct Held<T>(T V);");
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), "NOT REFUSED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }

    /// <summary>A value built here is what it was built from below a type parameter too, so its goals are proved.</summary>
    [Fact]
    public async Task ADeepValueBuiltHere_HandedToGenericCode_IsProved()
    {
        var value = "new Square(1)";
        for (var i = 0; i < 8; i++) value = $"({value}, 0)";
        var errors = await Build(HandOff($$"""
            public static T Get<T>((T, int) p) => p.Item1;
            public static int Read(Square s) { {{Any}} var x = Get(({{value}}, 0)); return 0; }
            """)).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A .NET parameter declared with a type parameter is asked like any other: nothing changes within eight parts.</summary>
    [Fact]
    public async Task ADotNetCallWithinTheCheck_KeepsItsVerdict()
    {
        var errors = await Build(Query(HandOff($$"""
            public static int Read(ImmutableArray<{{Nested("Square", 7)}}> a) { {{Any}} return a.IsDefault ? 0 : a.Count(); }
            """))).ConfigureAwait(true);
        Assert.True(errors.Length == 0, Shown(errors));
    }

    /// <summary>A closed enum and a bare array past the check are refused where they are handed on, as a reference is.</summary>
    [Theory]
    [InlineData("Color", "(int)v", 8, true)]
    [InlineData("Color", "(int)v", 9, false)]
    [InlineData("ImmutableArray<int>", "v.Length", 8, true)]
    [InlineData("ImmutableArray<int>", "v.Length", 9, false)]
    [InlineData("ImmutableArray<Square>", "v.Length", 7, true)]
    [InlineData("ImmutableArray<Square>", "v.Length", 8, false)]
    public async Task ABareFactPastTheCheck_HandedOn_IsRefused(string leaf, string read, int depth, bool proved)
    {
        var errors = await BuildNonDefault(HandOff($$"""
            public static int Read({{Nested(leaf, depth)}} r) { {{Any}} return Leaf(r{{ItemPath(depth)}}); }
            public static int Leaf({{leaf}} v) { {{Any}} return {{read}}; }
            """)).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : errors.Length > 0 && errors.All(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), Shown(errors));
    }

    /// <summary>With <c>VerifiableNonDefaultImmutableArrays</c>, a reader assumes an array is not default, so the hand-off proves it.</summary>
    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public async Task ANonDefaultArrayPastTheCheck_HandedOn_IsRefused(int depth, bool proved)
    {
        var source = HandOff($$"""
            public static int Read({{Nested("ImmutableArray<int>", depth)}} r) { {{Any}} return Leaf(r.Item1); }
            {{Leaf(depth - 1, "ImmutableArray<int>", ".Length")}}
            """);
        var errors = await BuildNonDefault(source).ConfigureAwait(true);
        Assert.True(proved ? errors.Length == 0 : errors.Length > 0 && errors.All(e => string.Equals(e.Id, "VER102", StringComparison.Ordinal)), Shown(errors));
    }

    /// <summary>#409, the witness: code that is not proved passes a tuple with a null leaf, which the reader two calls down reads.</summary>
    [Theory]
    [InlineData("argument")]
    [InlineData("call result")]
    [InlineData("loop pass")]
    public async Task APartPastTheCheck_PassedByUnprovedCode_IsNotProved_AndItThrows(string kind)
    {
        var source = HandOff(Members(kind, 9), $$"""
            public static class Probe
            {
                public static int Run() { {{Nested("Square?", 9)}} t = default; return Target.Read(t!{{(kind.StartsWith("loop", StringComparison.Ordinal) ? $", {Built(8)}, 1" : string.Empty)}}); }
            }
            """);
        var errors = await Build(source).ConfigureAwait(true);
        Assert.True(errors.Any(e => e.Id is "VER102" or "VER101"), "PROVED: " + Shown(errors));

        var run = Load(Emit(Compile(source)));
        Assert.Throws<NullReferenceException>(() => run());
    }
}
