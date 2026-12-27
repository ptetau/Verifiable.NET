using System;
using System.Collections.Generic;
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

    /// <summary>A library's struct whose property gives a larger one is a type that compiles: its default is judged, and the walk ends.</summary>
    [Fact]
    public async Task ADefaultOfALibraryStructThatGrows_Ends() =>
        Assert.DoesNotContain(await Build("""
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
            """)), d => d.Id.StartsWith("VER", StringComparison.Ordinal));

    [Fact]
    public async Task RecursiveAndDeepTypes_AreNotRefused()
    {
        var deep = string.Join('\n', Enumerable.Range(0, 300).Select(i => $"public sealed record D{i}(D{i + 1}? Next);"));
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
