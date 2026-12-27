using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers.Tests.Soundness;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366: a type that holds an ever larger type of itself has no last type, so a walk over the types a value holds ends at a
/// bound and refuses it. Each program is built with every generator and analyzer in a child process, since a stack overflow
/// ends the process it happens in.
/// </summary>
public class GrowingTypeTests
{
    private const string Types = """
        #nullable enable
        using Verifiable.Contracts;
        public sealed record Box<T>(T? Item);
        public readonly record struct Pair<TLeft, TRight>(TLeft Left, TRight Right);
        public sealed record Nest<T>(Nest<Box<T>>? Next, int N);
        public sealed record Twice<T>(Twice<Pair<T, T>>? Next, int N);
        public sealed record Fork<T>(Fork<Box<T>>? Next, Fork<Pair<T, int>>? Other, int N);
        public sealed record Rows<T>(Rows<T[]>? Next, int N);
        public sealed record Through<T>(Box<Through<Box<T>>>? Next, int N);

        """;

    private static string Used(string type) => Types + $$"""
        [Verifiable] public static class Use
        {
            public static int Read({{type}} value) => value.N;
        }
        """;

    [Theory]
    [InlineData("Nest<int>", "`Nest<T>.Next`")]
    [InlineData("Twice<int>", "`Twice<T>.Next`")]
    [InlineData("Fork<int>", "`Fork<T>.")]
    [InlineData("Rows<int>", "`Rows<T>.Next`")]
    [InlineData("Through<int>", "`Through<T>.Next`")]
    public async Task ATypeThatGrows_IsRefusedByTheProver(string type, string member) =>
        AssertRefused(await Build(Used(type)), "VER101", member);

    [Fact]
    public async Task ARuledTypeThatHoldsOne_EndsWithDiagnostics()
    {
        var reported = await Build(Types + """
            [Verifiable] public sealed partial record Holder
            {
                public Holder(Nest<int> part) { Part = part; VerifiableEntry.Built(this); }
                public Nest<int> Part { get; }
                [Invariant("Not zero.")] public bool Present() => Part.N == 0;
            }
            """);
        Assert.Single(reported, d => string.Equals(d.Id, "VER010", StringComparison.Ordinal));
        AssertRefused(reported, "VER101", "`Nest<T>.Next`");
    }

    [Fact]
    public async Task ATypeOfALibraryThatGrows_IsRefused() =>
        AssertRefused(await Build("""
            #nullable enable
            using Verifiable.Contracts;
            [Verifiable] public static class Use
            {
                public static int Read(Nest<int> value) => 0;
            }
            """, new CorpusLibrary("Lib", IsChecked: true, AsSource: false, Types)), "VER101", "`Nest<T>.Next`");

    [Fact]
    public async Task AnEntryGuardOverOne_IsRefused() =>
        AssertRefused(await Build(Types + """
            [Verifiable] public static partial class Use
            {
                public static int Read(Nest<int> value)
                {
                    VerifiableEntry.Read(value);
                    return 0;
                }
            }
            """, CorpusWorker.RuntimeChecked), "VER009", "`Nest<T>.Next`");

    [Theory]
    [InlineData("Nest<int>", "`Nest<T>.Next`")]
    [InlineData("Fork<int>", "`Fork<T>.")]
    public async Task APortThatWouldCarryOne_IsRefused(string type, string member) =>
        AssertRefused(await Build(Types + $$"""
            public static partial class Door
            {
                [InboundPort] public static int Take({{type}} value) => value.N;
            }
            """), "VER210", member);

    /// <summary>
    /// A library's struct whose property gives a larger one is a type that compiles. The walk over its parts ends, and a
    /// walk that stopped cannot say there is no alias further on, so the default is refused (decision 0007).
    /// </summary>
    [Fact]
    public async Task ADefaultOfALibraryStructThatGrows_IsRefused() =>
        Assert.Single(await Build("""
            using Verifiable.Contracts;
            [Verifiable] public static class Use
            {
                public static int Read()
                {
                    var made = default(Deep<int>);
                    return 0;
                }
            }
            """, new CorpusLibrary("Lib", IsChecked: true, AsSource: false, """
            public sealed record Wrap<T>(T Item);
            public readonly struct Deep<T> { public Deep<Wrap<T>> Deeper => default; }
            """)), d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));

    /// <summary>A small part seen first is no ancestor of the large one that follows: the alias in it is still found.</summary>
    [Theory]
    [InlineData("public static int Read() { var made = default({0}); return 0; }")]
    [InlineData("public static int Read() { var made = new {0}(); return 0; }")]
    [InlineData("public static {0} Kept;")]
    [InlineData("public static int Take({0} value = default) => 0; public static int Read() => Take();")]
    public async Task ADefaultThatHoldsAnAliasBehindAWideType_IsRefused(string member)
    {
        var big = Enumerable.Range(0, 33).Aggregate("N", (inner, _) => $"P<int, {inner}>");
        var written = member.Replace("{0}", $"P<P<int, int>, {big}>", StringComparison.Ordinal);
        var reported = await Build($$"""
            using Verifiable.Contracts;
            public readonly record struct P<TLeft, TRight>(TLeft Left, TRight Right);
            [TypeAlias<int>("Positive.")]
            public readonly partial record struct N
            {
                public static bool IsValid(int value) => value > 0;
            }
            [Verifiable] public static class Use
            {
                {{written}}
            }
            """);
        Assert.Contains(reported, d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));
    }

    /// <summary>
    /// Finite, and written with thousands of types at the bottom: each step doubles a pair, so a pair is met below larger
    /// pairs. The second also has a small pair above the whole chain, of fewer types than those at the bottom. The .NET
    /// types at the bottom are there because what can grow is read through them too.
    /// </summary>
    public static TheoryData<string> DoublingFiniteTypes => new("S0<int>", "Pair<int, S0<int>>");

    private static string Doubling => Types +
        string.Join('\n', Enumerable.Range(0, 11).Select(i => string.Create(CultureInfo.InvariantCulture, $"public readonly record struct S{i}<T>(S{i + 1}<Pair<T, T>> Next);"))) +
        "\npublic readonly record struct S11<T>(T Value, string Name, System.Collections.Immutable.ImmutableDictionary<string, int> Map);\n";

    [Theory]
    [MemberData(nameof(DoublingFiniteTypes))]
    public async Task ADoublingFiniteType_IsProved(string type) =>
        AssertClean(await Build(Doubling + $$"""
            [Verifiable] public static class Use
            {
                public static int Read({{type}} value)
                {
                    Spec.Ensures<int>(r => r == 0, "Zero.");
                    return 0;
                }
            }
            """));

    [Theory]
    [MemberData(nameof(DoublingFiniteTypes))]
    public async Task ADoublingFiniteType_HasADefault(string type) =>
        Assert.DoesNotContain(await Build(Doubling + $$"""
            [Verifiable] public static class Use
            {
                public static int Read()
                {
                    var made = default({{type}});
                    return 0;
                }
            }
            """), d => string.Equals(d.Id, "VER008", StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(DoublingFiniteTypes))]
    public async Task ADoublingFiniteType_HasAnEntryGuard(string type) =>
        AssertClean(await Build(Doubling + $$"""
            [Verifiable] public static partial class Use
            {
                public static int Read({{type}} value)
                {
                    VerifiableEntry.Read(value);
                    return 0;
                }
            }
            """, CorpusWorker.RuntimeChecked));

    [Theory]
    [MemberData(nameof(DoublingFiniteTypes))]
    public async Task ADoublingFiniteType_CrossesAPort(string type) =>
        AssertClean(await Build(Doubling + $$"""
            public static partial class Door
            {
                [InboundPort] public static int Take({{type}} value) => 0;
            }
            """));

    private static string DeepBox(int depth) => Enumerable.Range(0, depth).Aggregate("int", (inner, _) => $"Box<{inner}>");

    public static TheoryData<string> WideFiniteTypes => new(DeepBox(65), "(" + string.Join(", ", Enumerable.Repeat("int", 70)) + ")");

    /// <summary>One wide argument below a small type of the same definition is no growth: nothing repeats it.</summary>
    [Theory]
    [MemberData(nameof(WideFiniteTypes))]
    public async Task AWideFiniteType_IsProved(string wide) =>
        AssertClean(await Build(Types + $$"""
            public sealed record Holder({{wide}} Deep);
            [Verifiable] public static class Use
            {
                public static int Read(Box<Holder> value)
                {
                    Spec.Ensures<int>(r => r == 0, "Zero.");
                    return 0;
                }
            }
            """));

    /// <summary>No wide tuple here: a port carries no tuple of more than 7 parts, whatever is around it.</summary>
    [Fact]
    public async Task ADeepFiniteType_CrossesAPort() =>
        AssertClean(await Build(Types + $$"""
            public sealed record Holder({{DeepBox(65)}} Deep);
            public static partial class Door
            {
                [InboundPort] public static int Take(Box<Holder> value) => 0;
            }
            """));

    [Theory]
    [MemberData(nameof(WideFiniteTypes))]
    public async Task AWideFiniteType_HasAnEntryGuard(string wide) =>
        AssertClean(await Build(Types + $$"""
            public sealed record Holder({{wide}} Deep);
            [Verifiable] public static partial class Use
            {
                public static int Read(Box<Holder> value)
                {
                    VerifiableEntry.Read(value);
                    return 0;
                }
            }
            """, CorpusWorker.RuntimeChecked));

    /// <summary>
    /// Only a type whose declarations can go on for ever is refused: a finite chain is followed however long it is, also
    /// past the 16 smaller sizes of one definition that a growing type is refused at.
    /// </summary>
    [Theory]
    [InlineData(17)]
    [InlineData(40)]
    public async Task ALongFiniteChainOfLargerTypes_IsNotRefused(int length)
    {
        var steps = string.Join('\n', Enumerable.Range(0, length).Select(i =>
            string.Create(CultureInfo.InvariantCulture, $"public sealed record S{i}(Pad<S{i + 1}, {DeepBox(70 + i)}>? Next);")));
        var reported = await Build(Types + steps + $$"""

            public sealed record S{{length.ToString(CultureInfo.InvariantCulture)}}(int N);
            public sealed record Pad<TNext, TPad>(TNext? Next);
            [Verifiable] public static class Use
            {
                public static int Read(S0 value) => 0;
            }
            """);
        AssertClean(reported);
    }

    /// <summary>Walks that go on after a refusal end too, however many ways the type forks.</summary>
    [Theory]
    [InlineData("Many<int>")]
    [InlineData("Eight<int>")]
    public async Task AGuardAndAPortOverAForkingType_End(string type)
    {
        const string forking = """
            public sealed record Many<T>(Many<Box<T>>? A, Many<Pair<T, int>>? B, Many<Pair<int, T>>? C, Many<T[]>? D, Many<(T, int)>? E);
            public sealed record Tup<T1, T2, T3, T4>(T1? A);
            public sealed record Eight<T>(Eight<Tup<T, T, T, T>>? Next);

            """;
        var reported = await Build(Types + forking + $$"""
            [Verifiable] public static partial class Use
            {
                public static int Read({{type}} value)
                {
                    VerifiableEntry.Read(value);
                    return 0;
                }
            }
            public static partial class Door
            {
                [InboundPort] public static int Take({{type}} value) => 0;
            }
            """, CorpusWorker.RuntimeChecked);
        AssertRefused(reported, "VER009", type[..type.IndexOf('<', StringComparison.Ordinal)]);
        AssertRefused(reported, "VER210", type[..type.IndexOf('<', StringComparison.Ordinal)]);
    }

    [Fact]
    public async Task RecursiveAndDeepTypes_AreNotRefused()
    {
        var deep = string.Join('\n', Enumerable.Range(0, 300).Select(i => string.Create(CultureInfo.InvariantCulture, $"public sealed record D{i}(D{i + 1}? Next);")));
        var wide = "(" + string.Join(", ", Enumerable.Repeat("int", 80)) + ")";
        var reported = await Build(Types + deep + $$"""

            public sealed record D300(int N);
            public sealed record Node(int Value, Node? Next);
            public sealed record Shrinks<T>(Shrinks<int>? Next, T? Item);
            [Verifiable] public static class Use
            {
                public static int First(Node node) => node.Value;
                public static int Deep(D0 value) => 0;
                public static int Wide({{wide}} value) => value.Item80;
                public static int Small(Shrinks<Box<Box<Box<int>>>> value) => 0;
                public static int Written(Box<Box<Box<Box<Box<Box<int>>>>>> value) => 0;
            }
            """);
        Assert.DoesNotContain(reported, d => d.Message.Contains(Marker, StringComparison.Ordinal));
    }

    private const string Marker = "grows each time it nests";

    private static void AssertClean(IReadOnlyList<DiagInfo> reported) =>
        Assert.True(!reported.Any(d => d.Id is "VER009" or "VER101" or "VER210" || d.Message.Contains(Marker, StringComparison.Ordinal)), string.Join('\n', reported.Where(d => d.Severity > 1).Select(d => d.Id + " " + d.Message)));

    private static void AssertRefused(IReadOnlyList<DiagInfo> reported, string id, string member)
    {
        var told = reported.Where(d => d.Message.Contains(Marker, StringComparison.Ordinal)).ToList();
        Assert.True(told.Exists(d => string.Equals(d.Id, id, StringComparison.Ordinal) && d.Message.Contains(member, StringComparison.Ordinal)),
            $"No {id} naming {member}: " + string.Join('\n', reported.Select(d => d.Id + " " + d.Message)));
    }

    private static Task<IReadOnlyList<DiagInfo>> Build(string source, params CorpusLibrary[] libraries) => Build(source, "all", libraries);

    private static async Task<IReadOnlyList<DiagInfo>> Build(string source, string analyzers, params CorpusLibrary[] libraries)
    {
        var fatal = new List<string>();
        var reported = await Task.Run(() => AnalysisWorkerClient.Analyze(source, libraries, analyzers, CorpusRunner.AnalysisTimeout, CorpusRunner.AnalysisMemoryLimit, fatal)).ConfigureAwait(true);
        Assert.True(fatal.Count == 0, string.Join('\n', fatal));
        Assert.DoesNotContain(reported, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        return reported;
    }
}
