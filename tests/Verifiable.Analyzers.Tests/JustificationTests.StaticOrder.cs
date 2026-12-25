using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366: a static read before it is set is never believed to hold a valid value. Rows marked "also refused without this
/// rule" were refused before it, by another rule; they hold this rule's own message. What a library calls back is left to
/// older rules, pinned by <see cref="JustificationTests.ACallBackIsRefusedByAnOlderRule"/>.
/// </summary>
public partial class JustificationTests
{
    private const string Ruled = "public sealed record Square(int Size); ";

    private const string Shell = "[Unverifiable] public static object Shell() => ";

    /// <summary>A static read before its initializer runs is <see langword="null"/> in proved code.</summary>
    [Theory]
    // The issue's program, and each way the read can be hidden.
    [InlineData("static readonly Square A = B; static readonly Square B = new(1); " + Shell + "A.Size;")]
    [InlineData("static Square A { get; } = B; static Square B { get; } = new(1); " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Get(); static readonly Square B = new(1); static Square Get() => B; " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Got; static readonly Square B = new(1); static Square Got => B; " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = new Square(B.Size); static readonly Square B = new(1); " + Shell + "A.Size;")]
    // Also refused without this rule (a delegate).
    [InlineData("static readonly Square A = ((Func<Square>)(() => B))(); static readonly Square B = new(1); " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Nested.C; static readonly Square B = new(1); static class Nested { public static readonly Square C = B; } " + Shell + "A.Size;")]
    public async Task AStaticReadBeforeItIsSet_IsRefused_AndItsProgramThrows(string members) =>
        await AssertRefusedAndThrows(Program(Ruled + Class(members)));

    [Fact]
    public async Task ACycleThroughAnotherType_IsRefused_AndItsProgramThrows() =>
        await AssertRefusedAndThrows(Program(Ruled + "[Verifiable] public static class Q { public static readonly Square C = P.A; } " +
            Class("public static readonly Square A = Q.C; " + Shell + "A.Size;")));

    /// <summary>C# gives the parts of a partial type no order, so a read of another part's static may run first.</summary>
    [Fact]
    public async Task AStaticOfAnotherPartOfAPartialType_IsRefused() =>
        Assert.Contains(await Refusals(Program(Ruled + "[Verifiable] public static partial class Q { static readonly Square B = new(1); } " +
            "public static partial class Q { static readonly Square A = B; public static int Use() => A.Size; }")),
            d => IsOrder(d) && Is(d, "VER101", "Q.B"));

    [Theory]
    [InlineData("static readonly Square B = new(1); static readonly Square A = B; " + Shell + "A.Size;")]
    [InlineData("static readonly int A = B; static readonly int B = 1; " + Shell + "A;")]
    [InlineData("static readonly Square A = new(Size); const int Size = 2; " + Shell + "A.Size;")]
    [InlineData("static readonly Square A = Make(); static readonly Square B = new(1); static Square Make() => new(3); " + Shell + "A.Size + B.Size;")]
    public async Task AStaticReadAfterItIsSet_IsAccepted(string members) => Assert.Empty(await Refusals(Program(Ruled + Class(members))));

    private const string Later = "static readonly Square A = F(); public static readonly Square B = new(1); " + Shell + "A.Size; static Square F() ";

    /// <summary>Running any member of a type, written or not, can run its static constructor, which reads back.</summary>
    [Theory]
    [InlineData("public readonly struct T { public static readonly Square Seen = P.B; static T() { } public Square Get() => Seen; } ", "default(T).Get();")]
    // The next one, and the base constructor, are also refused without this rule.
    [InlineData("public readonly struct T { public static readonly Square Seen = P.B; static T() { } public override string ToString() => Seen.Size.ToString(); } ", "{ _ = \"\" + default(T); return T.Seen; }")]
    [InlineData("public readonly record struct T { public static readonly Square Seen = P.B; static T() { } public Square Get() => Seen; } ", "default(T).Get();")]
    [InlineData("public class Base { public readonly Square S; protected Base(int x = 0) { S = P.B; } } public sealed class D : Base { } ", "new D().S;")]
    public async Task AnInitializationThatRunsAnotherTypeThatReadsBack_IsRefused_AndItsProgramThrows(string types, string body) =>
        await AssertRefusedAndThrows(Program(Ruled + types + Class(Later + (body.StartsWith('{') ? body : "=> " + body))));

    private const string Reads = "public override int GetHashCode() => P.B.Size; public override string ToString() => P.B.Size.ToString(); public bool Equals(K other) => P.B.Size > 0; } ";

    /// <summary>What a compiler-written member of a record calls, two records deep. Also refused without this rule.</summary>
    [Theory]
    [InlineData("class", "new H(new J(new K())).ToString()!.Length")]
    [InlineData("class", "new H(new J(new K())).GetHashCode()")]
    [InlineData("class", "new H(new J(new K())).Equals(new H(new J(new K()))) ? 1 : 0")]
    [InlineData("class", "new H(new J(new K())) == new H(new J(new K())) ? 1 : 0")]
    [InlineData("struct", "new H(new J(new K())).ToString()!.Length")]
    [InlineData("struct", "new H(new J(new K())).GetHashCode()")]
    [InlineData("struct", "new H(new J(new K())).Equals(new H(new J(new K()))) ? 1 : 0")]
    [InlineData("struct", "new H(new J(new K())) == new H(new J(new K())) ? 1 : 0")]
    public async Task ACompilerWrittenMemberThatReadsBack_IsRefused_AndItsProgramThrows(string record, string value)
    {
        var sealing = record == "class" ? "sealed " : "readonly ";
        var types = "public readonly struct K : IEquatable<K> { " + Reads +
            $"public {sealing}record {record} J(K Key); public {sealing}record {record} H(J Inner); ";
        await AssertRefusedAndThrows(Program(Ruled + types + Class("static readonly int A = " + value + "; public static readonly Square B = new(1); " + Shell + "A;")));
    }

    /// <summary>A struct with no member of its own is hashed by reflection over its fields, which no older rule sees.</summary>
    [Fact]
    public async Task AFieldOfAStructThatReadsBack_IsRefused_AndItsProgramThrows() =>
        await AssertRefusedAndThrows(Program(Ruled + "public readonly struct K { public override int GetHashCode() => P.B.Size; } " +
            "public readonly struct W { public readonly K Key; public W(K k) { Key = k; } } public sealed record H(W Inner); " +
            Class("static readonly int A = new H(new W(new K())).GetHashCode(); public static readonly Square B = new(1); " + Shell + "A;")));

    /// <summary>The initialization that only the gatekeeper's question sees: an unproved type, whose calls are plain.</summary>
    [Fact]
    public async Task AnUnprovedInitializationOfAVerifiedCallReadBeforeSet_IsRefused_WhereProvedCodeReadsIt() =>
        await AssertRefusedAndThrows(Program(Ruled + "[Unverifiable] public static class Q { public static readonly Square A = B; public static readonly Square B = P.Make(); } " +
            Class("public static Square Make() => new(1); static int Use() => Q.A.Size; " + Shell + "Use();")),
            d => Is(d, "VER006", "Reading `Q.A` first runs"));

    /// <summary>Also refused without this rule.</summary>
    [Fact]
    public async Task ADeconstructThatReadsBack_IsRefused_AndItsProgramThrows() =>
        await AssertRefusedAndThrows(Program(Ruled + "public sealed record H(int N, int M) { public int N => P.B.Size; } " +
            Class("static readonly int A = F(); public static readonly Square B = new(1); static int F() { var (n, m) = new H(1, 2); return n + m; } " + Shell + "A;")));

    /// <summary>A library's interface member on a value that is not exact may run this compilation's implementation.</summary>
    [Theory]
    [InlineData("static int CountOf(IReadOnlyCollection<int> c) => c.Count; static readonly int A = CountOf(new H(1));")]
    [InlineData("static int CountOf<T>(T c) where T : IReadOnlyCollection<int> => c.Count; static readonly int A = CountOf(new H(1));")]
    public async Task ALibraryInterfaceMemberOnASourceValue_IsRefused_AndItsProgramThrows(string members) =>
        await AssertRefusedAndThrows(Program("using System.Collections.Generic; " + Ruled +
            "public sealed record H(int N) : IReadOnlyCollection<int> { public int Count => P.B.Size; public IEnumerator<int> GetEnumerator() { yield return N; } " +
            "System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); } " +
            Class(members + " public static readonly Square B = new(1); " + Shell + "A;")));

    private const string OwnEquals = "public sealed record H(int N) { public bool Equals(H o) => P.B.Size > 0; public override int GetHashCode() => 1; } ";

    private const string Compared = "public readonly record struct H(int N) : IComparable<H> { public int CompareTo(H o) => P.B.Size; } ";

    /// <summary>
    /// What a library calls back while a static is unset, each with the older rule it is left to: relaxing one turns this
    /// red.
    /// </summary>
    [Theory]
    [InlineData(OwnEquals, "static readonly bool A = ImmutableArray.Create(new H(1)).Contains(new H(1));", "VER101", "declares its own Equals")]
    [InlineData(OwnEquals, "static bool Has<T>(ImmutableArray<T> a, T x) => a.Contains(x); static readonly bool A = Has(ImmutableArray.Create(new H(1)), new H(1));", "VER101", "type parameter")]
    [InlineData("public sealed record H(int N) { public override int GetHashCode() => P.B.Size; } ",
        "static readonly ImmutableDictionary<H, int> A = ImmutableDictionary<H, int>.Empty.Add(new H(1), 1);", "VER101", "declares its own GetHashCode")]
    [InlineData(Compared, "static int M<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b); static readonly int A = M(new H(1), new H(2));", "VER006", "IComparable.CompareTo")]
    [InlineData(Compared, "static readonly int A = ImmutableArray.Create(new H(2), new H(1)).Sort().Length;", "VER006", "ImmutableArray.Sort")]
    [InlineData("public sealed class K : System.Collections.Generic.IComparer<int> { public int Compare(int x, int y) => P.B.Size; } ",
        "static readonly K Cmp = new(); static readonly ImmutableArray<int> A = ImmutableArray.Create(2, 1).Sort(Cmp);", "VER006", "ImmutableArray.Sort")]
    [InlineData("public sealed class K { public override int GetHashCode() => P.A.Count; } ",
        "public static readonly ImmutableHashSet<K> A = ImmutableHashSet.Create(new K());", "VER006", "ImmutableHashSet.Create")]
    [InlineData("public sealed record H(int N) : System.Collections.Generic.IEnumerable<int> { public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield return P.B.Size; } System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); } ",
        "static readonly int A = new H(1).Sum();", "VER101", "LINQ source")]
    [InlineData("public sealed record H(int N) { public override string ToString() => P.B.Size.ToString(); } ",
        "static readonly string A = $\"x{(object)new H(1)}\";", "VER006", "Object.ToString")]
    [InlineData("public sealed record H(int N) { public override int GetHashCode() => P.B.Size; } ",
        "static readonly int A = ImmutableHashSet.Create(new H(1)).Count;", "VER006", "ImmutableHashSet.Create")]
    public async Task ACallBackIsRefusedByAnOlderRule(string types, string first, string id, string reason) =>
        Assert.Contains(await Refusals(Program(Ruled + types + Class(first + " public static readonly Square B = new(1);"))), d => Is(d, id, reason));

    /// <summary>Ordinary code: tuple assignment in a static constructor, and instances whose members name one another.</summary>
    [Theory]
    [InlineData("", "static readonly Square A; static readonly Square B; static P() { (A, B) = (new(1), new(2)); } " + Shell + "A.Size + B.Size;")]
    [InlineData("public sealed record Unit { public static readonly Unit None = new(); public static readonly string Text = None.ToString()!; public override string ToString() => None is null ? \"\" : \"u\"; } ",
        Shell + "Unit.Text;")]
    [InlineData("", "static readonly ImmutableArray<int> S = ImmutableArray.Create(2, 3).Select(x => x * x).ToImmutableArray(); " + Shell + "S.Length;")]
    [InlineData("public sealed record Color(string Name) { public static readonly Color Red = new(\"red\"); public static readonly Color Green = new(\"green\"); " +
        "public static readonly ImmutableArray<Color> All = ImmutableArray.Create(Red, Green); public override string ToString() => Name == Red.Name ? \"R\" : Name; } ",
        Shell + "Color.All.Length;")]
    [InlineData("public sealed record Color(string Name) { public static readonly Color Red = new(\"red\"); public static readonly Color Green = new(\"green\"); " +
        "public static readonly ImmutableArray<Color> All = [Red, Green]; public override string ToString() => Name == Red.Name ? \"R\" : Name; } ",
        Shell + "Color.All.Length;")]
    [InlineData("public sealed record Money { public int V { get; } private Money(int v) { V = v; } public static Money Of(int v) => new Money(v); " +
        "public static Money Zero { get; } = Of(0); public static Money One { get; } = Of(1); public bool IsZero() => V == Zero.V; public override string ToString() => IsZero() ? \"-\" : \"+\"; } ",
        Shell + "Money.One.ToString();")]
    [InlineData("public sealed record Color(string Name); ", "static readonly Color Red = new(\"red\"); static readonly ImmutableArray<Color> All = [Red]; static readonly Square B = new(1); " + Shell + "All.Length + B.Size;")]
    public async Task OrdinaryStaticInitialization_IsAccepted(string types, string members) =>
        Assert.Empty(await Refusals(Program(Ruled + types + Class(members))));

    private static bool IsOrder(Diagnostic d) => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("STATIC READ BEFORE IT IS SET", StringComparison.Ordinal);

    private static async Task AssertRefusedAndThrows(string source, Predicate<Diagnostic>? refusal = null)
    {
        Assert.Contains(await Refusals(source).ConfigureAwait(false), refusal ?? IsOrder);
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness366", buildProperties: null, generators: null, extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("witness-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (_, n) => string.Equals(n.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        var shell = context.LoadFromStream(pe).GetType("N.P", throwOnError: true)!.GetMethod("Shell")!;
        var thrown = Assert.ThrowsAny<Exception>(() => shell.Invoke(obj: null, parameters: null));
        while (thrown is TargetInvocationException or TypeInitializationException && thrown.InnerException is not null)
        {
            thrown = thrown.InnerException;
        }

        Assert.IsType<NullReferenceException>(thrown);
    }
}
