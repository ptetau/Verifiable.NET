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
/// rule" were refused before it, by another rule; they hold this rule's own message.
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

    /// <summary>What a compiler-written member of a record calls, two records deep, direct or called back by a library. Also refused without this rule.</summary>
    [Theory]
    [InlineData("class", "new H(new J(new K())).ToString()!.Length")]
    [InlineData("class", "new H(new J(new K())).GetHashCode()")]
    [InlineData("class", "new H(new J(new K())).Equals(new H(new J(new K()))) ? 1 : 0")]
    [InlineData("class", "new H(new J(new K())) == new H(new J(new K())) ? 1 : 0")]
    [InlineData("class", "ImmutableHashSet.Create(new H(new J(new K()))).Count")]
    [InlineData("struct", "new H(new J(new K())).ToString()!.Length")]
    [InlineData("struct", "new H(new J(new K())).GetHashCode()")]
    [InlineData("struct", "new H(new J(new K())).Equals(new H(new J(new K()))) ? 1 : 0")]
    [InlineData("struct", "new H(new J(new K())) == new H(new J(new K())) ? 1 : 0")]
    [InlineData("struct", "ImmutableHashSet.Create(new H(new J(new K()))).Count")]
    public async Task ACompilerWrittenMemberThatReadsBack_IsRefused_AndItsProgramThrows(string record, string value)
    {
        var sealing = record == "class" ? "sealed " : "readonly ";
        var types = "public readonly struct K : IEquatable<K> { " + Reads +
            $"public {sealing}record {record} J(K Key); public {sealing}record {record} H(J Inner); ";
        await AssertRefusedAndThrows(Program(Ruled + types + Class("static readonly int A = " + value + "; public static readonly Square B = new(1); " + Shell + "A;")));
    }

    /// <summary>A struct with no member of its own is compared by reflection over its fields, which is not followed. Also refused without this rule.</summary>
    [Theory]
    [InlineData("new H(new W(new K())).GetHashCode()")]
    [InlineData("ImmutableHashSet.Create(new H(new W(new K()))).Count")]
    public async Task AFieldOfAFieldThatReadsBack_IsRefused_AndItsProgramThrows(string value) =>
        await AssertRefusedAndThrows(Program(Ruled + "public readonly struct K : IEquatable<K> { " + Reads + "public readonly struct W { public readonly K Key; public W(K k) { Key = k; } } public sealed record H(W Inner); " +
            Class("static readonly int A = " + value + "; public static readonly Square B = new(1); " + Shell + "A;")));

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

    /// <summary>A library can call back an override, an interface implementation or a delegate, whatever it was handed.</summary>
    [Theory]
    [InlineData("public sealed class K : System.Collections.Generic.IComparer<int> { public int Compare(int x, int y) => P.B.Size; } ",
        "static readonly K Cmp = new(); static readonly ImmutableArray<int> A = ImmutableArray.Create(2, 1).Sort(Cmp); public static readonly Square B = new(1);", "Declare this static after `B`")]
    [InlineData("public readonly struct K : IComparable<K> { public int CompareTo(K other) => P.B.Size; } ",
        "static readonly int A = ImmutableSortedSet.Create(default(K), default(K)).Count; public static readonly Square B = new(1);", "Declare this static after `B`")]
    // The reader is the static's own type, while it is being set.
    [InlineData("public sealed class K { public override int GetHashCode() => P.S.Count; } ",
        "public static readonly ImmutableHashSet<K> S = ImmutableHashSet.Create(new K());", "while it is being set")]
    // The reader is in a type that the call never names.
    [InlineData("public static class Elsewhere { public sealed record Unrelated { public override string ToString() => P.B.Size > 0 ? \"a\" : \"b\"; } } ",
        "static readonly ImmutableArray<int> A = ImmutableArray.Create(2, 1).Sort(); public static readonly Square B = new(1);", "Declare this static after `B`")]
    public async Task AStaticThatCodeCalledBackReads_IsRefused(string types, string members, string hint) =>
        Assert.Contains(await Refusals(Program(Ruled + types + Class(members))), d => IsOrder(d) && Is(d, "VER101", hint));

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
