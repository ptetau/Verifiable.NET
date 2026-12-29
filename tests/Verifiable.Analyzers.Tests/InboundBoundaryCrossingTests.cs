using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>VER008</c> over every form in which code that is not proved can hand values to proved code, or make values verified
/// code assumes cannot exist (#322, #333, #340): calls, constructors, <c>with</c>, properties and indexers, operators and
/// conversions, delegates and method groups, calls the compiler adds, dispatch to a proved implementation, <c>default</c>,
/// arrays, <c>stackalloc</c> and fields. Each one is paired with a control the rule must leave alone.
/// </summary>
public class InboundBoundaryCrossingTests
{
    internal static readonly IReadOnlyDictionary<string, string> EnforceOpts = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["build_property.VerifiableEnforceInboundBoundary"] = "true",
    };

    /// <summary>Proved members with each kind of entry contract, and types whose values carry rules.</summary>
    internal const string Domain = """
        using System;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;

        namespace App;

        [TypeAlias<int>("Ids are positive.")]
        public readonly partial record struct TodoId
        {
            public static bool IsValid(int value) => value > 0;
        }

        [TypeAlias<int>("Slots are 0 to 7.")]
        public readonly partial record struct Slot
        {
            public static bool IsValid(int value) => value >= 0 && value < 8;

            public Slot(int low, int high)
                : this(low)
            {
            }
        }

        [Verifiable]
        public enum Color { Red = 1, Green = 2 }

        [Verifiable]
        public sealed record Customer(string Name);

        [Verifiable]
        public readonly record struct Pair(Customer Left, int Count);

        [Verifiable]
        public readonly record struct Tint(Color C);

        public sealed record Ruled
        {
            public int X { get; init; } = 1;

            [Invariant("X is positive.")]
            public bool Positive => X > 0;
        }

        [Verifiable]
        public sealed record Account(decimal Balance)
        {
            [Invariant("Balance cannot be negative.")]
            public bool NonNegative => Balance >= 0m;
        }

        [Verifiable]
        public sealed record Positive
        {
            public Positive(int v)
            {
                Spec.Requires(v > 0, "positive");
                V = v;
            }

            public int V { get; }
        }

        [Verifiable]
        public sealed record Box(int Size)
        {
            public int this[int i]
            {
                get
                {
                    Spec.Requires(i >= 0, "an index");
                    return i;
                }
            }

            public int Checked
            {
                get
                {
                    Spec.Requires(Size > 0, "a size");
                    return Size;
                }
            }

            public Customer Owner { get; init; } = new Customer("o");

            public static Box operator +(Box a, Box b) => new Box(a.Size + b.Size);

            public static explicit operator Box(Customer c) => new Box(c.Name.Length);

            public override string ToString()
            {
                Spec.Requires(Size > 0, "a size");
                return "box";
            }
        }

        public interface IGreeter
        {
            int Greet(Customer c);
        }

        [Verifiable]
        public sealed record Greeter : IGreeter
        {
            public int Greet(Customer c) => c.Name.Length;
        }

        [Verifiable]
        public sealed record Gen<T>(T Value);

        [Verifiable]
        public record Factory
        {
            public virtual Customer Create() => new Customer("v");

            public virtual Gen<Customer> Wrap() => new Gen<Customer>(new Customer("v"));

            public Customer Fixed() => new Customer("f");

            public Gen<Customer> FixedWrap() => new Gen<Customer>(new Customer("f"));
        }

        [Verifiable]
        public readonly record struct Named(Customer Owner)
        {
            public int Length() => Owner.Name.Length;
        }

        [Verifiable]
        public readonly record struct Tally(int N)
        {
            public int Twice() => N;
        }

        [Verifiable]
        public static class Core
        {
            public static int Unwrap(Gen<Customer>? g) => g?.Value.Name.Length ?? 0;
            public static int Guarded(int x)
            {
                Spec.Requires(x >= 0, "not negative");
                return x;
            }

            public static int NameLength(Customer c) => c.Name.Length;
            public static int Shade(Color color) => (int)color;
            public static int Count([NonDefault] ImmutableArray<int> items) => items.Length;
            public static int Id(TodoId id) => id.Value;
            public static int UseSlot(Slot s) => s.Value;
            public static int WithDefault(TodoId id = default) => id.Value;
            public static int Firsts(ImmutableArray<Customer> customers) => customers.Length;
            public static int Plain(int x, string s) => x;
            public static int Twice(int x) => x;
            public static Customer Make() => new Customer("made");
            public static int Left(Pair p) => p.Count;
            public static int UseTint(Tint t) => (int)t.C;
        }

        """;

    private static async Task<List<Diagnostic>> Ver008Async(string shell)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(Domain + shell, EnforceOpts, new InboundBoundaryAnalyzer()).ConfigureAwait(false);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal)).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        // The domain's proved `WithDefault(TodoId id = default)` writes a `default` of an alias: VER008 in every build (#366).
        var written = Assert.Single(diags, d => d.Id is "VER008" && d.Properties.ContainsKey("Way"));
        var declared = Array.FindIndex(Domain.Split('\n'), l => l.Contains("WithDefault(TodoId id = default)", StringComparison.Ordinal));
        Assert.Equal(declared, written.Location.GetLineSpan().StartLinePosition.Line);
        return diags.Where(d => d.Id is "VER008" && !d.Properties.ContainsKey("Way")).ToList();
    }

    private static string Show(IEnumerable<Diagnostic> diags) =>
        string.Join(Environment.NewLine + "---" + Environment.NewLine, diags.Select(d => d.GetMessage(CultureInfo.InvariantCulture)));

    private static string Shell(string body) => $$"""
        public static class Shell
        {
            public static object? Go(int x, Customer c, Color color, ImmutableArray<int> items, ImmutableArray<Customer> customers, Box a, Box b, Slot slot, TodoId id, IGreeter g, Pair pair)
            {
                {{body}}
                return null;
            }

            private static T Def<T>() => default!;
            private static T[] Arr<T>(int n) => new T[n];
            private static T New<T>() where T : struct => new T();
            private static T Make<T>() where T : new() => new T();
            private static void Touch<T>(ref T value) { }
        }
        """;

    /// <summary>Each crossing form, and the member (and fact) the report must name.</summary>
    [Theory]
    [InlineData("Core.Guarded(x);", "Core.Guarded")]
    [InlineData("_ = new Positive(x);", "new Positive(...)")]
    [InlineData("_ = a[x];", "Box.this[]")]
    [InlineData("_ = a.Checked;", "Box.Checked")]
    [InlineData("_ = a with { Owner = null! };", "`value` is not null")]
    [InlineData("_ = a + b;", "op_Addition")]
    [InlineData("_ = (Box)c;", "op_Explicit")]
    [InlineData("Func<int, int> f = Core.Guarded;", "Core.Guarded")]
    [InlineData("Func<Customer, int> f = Core.NameLength;", "`c` is not null")]
    [InlineData("_ = $\"{a}\";", "Box.ToString")]
    [InlineData("_ = \"box \" + a;", "Box.ToString")]
    [InlineData("_ = g.Greet(c);", "Greeter.Greet")]
    [InlineData("_ = slot.ReadUnchecked(ReadOnlySpan<int>.Empty);", "Slot.ReadUnchecked")]
    [InlineData("_ = Core.NameLength(c);", "`c` is not null")]
    [InlineData("_ = Core.NameLength(null!);", "`c` is not null")]
    [InlineData("_ = Core.Shade(color);", "`color` is a declared member of `Color`")]
    [InlineData("_ = Core.Shade((Color)7);", "`color` is a declared member of `Color`")]
    [InlineData("_ = Core.Count(items);", "`items` is not a default ImmutableArray")]
    [InlineData("_ = Core.Count(default);", "`items` is not a default ImmutableArray")]
    [InlineData("_ = Core.Firsts(customers);", "`customers[i]` is not null")]
    [InlineData("_ = new Pair(null!, 1);", "`Left` is not null")]
    [InlineData("_ = new Color[2];", "Color")]
    [InlineData("_ = default(TodoId);", "TodoId")]
    [InlineData("TodoId t = default; _ = t;", "TodoId")]
    [InlineData("_ = Core.WithDefault();", "TodoId")]
    [InlineData("_ = new TodoId[3];", "TodoId")]
    [InlineData("_ = new TodoId();", "TodoId")]
    [InlineData("_ = default(Pair);", "Pair")]
    [InlineData("Span<Slot> s = stackalloc Slot[4];", "Slot")]
    [InlineData("_ = new Account(-1m);", "Account")]
    [InlineData("_ = Core.Id(id);", "`id` meets `TodoId.IsValid`")]
    [InlineData("_ = Core.Left(pair);", "`p.Left` is not null")]
    [InlineData("_ = Core.Count(items.ToImmutableArray());", "`items` is not a default ImmutableArray")]
    [InlineData("_ = Core.Count(default(ImmutableArray<int>).ToImmutableArray());", "`items` is not a default ImmutableArray")]
    [InlineData("_ = Core.Left(Def<Pair>());", "`p.Left` is not null")]
    [InlineData("_ = Core.Left(New<Pair>());", "`p.Left` is not null")]
    [InlineData("_ = Core.Id(Def<TodoId>());", "`id` meets `TodoId.IsValid`")]
    [InlineData("_ = Core.UseTint(Def<Tint>());", "`t.C` is a declared member of `Color`")]
    [InlineData("_ = Core.Left(Arr<Pair>(1)[0]);", "`p.Left` is not null")]
    [InlineData("_ = Core.Left(Array.Find(Array.Empty<Pair>(), _ => true));", "`p.Left` is not null")]
    [InlineData("var bld = ImmutableArray.CreateBuilder<Pair>(); bld.Count = 1; _ = Core.Left(bld[0]);", "`p.Left` is not null")]
    [InlineData("_ = Core.Left(GC.AllocateArray<Pair>(1)[0]);", "`p.Left` is not null")]
    [InlineData("_ = Make<Ruled>();", "Ruled")]
    [InlineData("_ = Core.NameLength(Def<Pair>().Left);", "`c` is not null")]
    [InlineData("_ = Core.NameLength(GC.AllocateArray<Pair>(1)[0].Left);", "`c` is not null")]
    [InlineData("_ = Core.NameLength(Array.Find(Array.Empty<Pair>(), _ => true).Left);", "`c` is not null")]
    [InlineData("_ = Core.NameLength(pair.Left);", "`c` is not null")]
    [InlineData("var xs = ImmutableArray.Create(1); xs = items; _ = Core.Count(xs);", "`items` is not a default ImmutableArray")]
    [InlineData("var c2 = new Customer(\"a\"); Touch(ref c2); _ = Core.NameLength(c2);", "`c` is not null")]
    [InlineData("var c2 = new Customer(\"a\"); Action reset = () => c2 = null!; _ = Core.NameLength(c2);", "`c` is not null")]
    // A value is certain only when every branch of it is, when no override can run in its place, and when a checked
    // constructor made it.
    [InlineData("_ = Core.NameLength(x > 0 ? new Customer(\"a\") : c);", "`c` is not null")]
    [InlineData("_ = Core.Shade(x > 0 ? Color.Red : color);", "`color` is a declared member of `Color`")]
    [InlineData("_ = Core.NameLength(new Factory().Create());", "`c` is not null")]
    [InlineData("_ = Core.Unwrap(new Factory().Wrap());", "the parts of `g` are not null")]
    [InlineData("_ = Core.Unwrap(x > 0 ? new Gen<Customer>(new Customer(\"a\")) : Def<Gen<Customer>>());", "the parts of `g` are not null")]
    [InlineData("_ = Core.Unwrap(Enumerable.First(ImmutableArray.Create(Def<Gen<Customer>>())));", "the parts of `g` are not null")]
    [InlineData("_ = Core.UseSlot(new Slot(x, x));", "`s` meets `Slot.IsValid`")]
    // An instance member assumes the facts of its receiver's parts.
    [InlineData("_ = Def<Named>().Length();", "`this.Owner` is not null")]
    public async Task UnprovedCrossing_ReportsVer008(string body, string expected)
    {
        var ver008 = await Ver008Async(Shell(body));
        Assert.True(ver008.Exists(d => d.GetMessage(CultureInfo.InvariantCulture).Contains(expected, StringComparison.Ordinal)), Show(ver008));
    }

    /// <summary>A null made for a parameter that says it is not null is reported, also where the member never reads it (#364).</summary>
    [Theory]
    [InlineData("_ = Core.Plain(x, null!);")]
    [InlineData("_ = new Customer(null!);")]
    public async Task ANullMadeByUnprovedCode_IsReported(string body)
    {
        var ver008 = await Ver008Async(Shell(body));
        Assert.True(ver008.Count == 1, Show(ver008));
    }

    /// <summary>Shell code that respects the contract, or passes values that cannot break it, is left alone.</summary>
    [Theory]
    [InlineData("_ = Core.Id(new TodoId(1));")]
    [InlineData("_ = Core.Left(new Pair(new Customer(\"a\"), 1));")]
    [InlineData("var t = new TodoId(1); _ = Core.Id(t);")]
    [InlineData("_ = Core.NameLength(new Pair(new Customer(\"a\"), 1).Left);")]
    [InlineData("var p2 = new Pair(new Customer(\"a\"), 1); _ = Core.NameLength(p2.Left);")]
    [InlineData("var xs = ImmutableArray.Create(1); _ = Core.Count(xs);")]
    [InlineData("var c2 = new Customer(\"a\"); var c3 = c2; _ = Core.NameLength(c3);")]
    [InlineData("_ = Core.Count(ImmutableArray.CreateBuilder<int>().ToImmutable());")]
    [InlineData("_ = Core.Count(ImmutableArray.CreateBuilder<int>().ToImmutableArray());")]
    [InlineData("_ = Core.NameLength(new Customer(\"a\"));")]
    [InlineData("_ = Core.NameLength(Core.Make());")]
    [InlineData("_ = Core.Shade(Color.Red);")]
    [InlineData("_ = Core.Shade(x > 0 ? Color.Red : Color.Green);")]
    [InlineData("_ = Core.Count([1, 2]);")]
    [InlineData("_ = Core.Count(ImmutableArray<int>.Empty);")]
    [InlineData("_ = Core.Count(ImmutableArray.Create(1, 2));")]
    [InlineData("_ = new Customer(\"a\");")]
    [InlineData("_ = new Customer($\"{x}\");")]
    [InlineData("_ = a with { Owner = new Customer(\"b\") };")]
    [InlineData("_ = new TodoId(1);")]
    [InlineData("_ = new[] { new TodoId(1) };")]
    [InlineData("_ = new TodoId[0];")]
    [InlineData("_ = id == default;")]
    [InlineData("_ = id is { Value: > 0 };")]
    [InlineData("_ = TodoId.TryFrom(x, out var parsed) ? parsed.Value : 0;")]
    [InlineData("_ = a.Size + pair.Count;")]
    [InlineData("_ = nameof(Core.Guarded);")]
    [InlineData("_ = default(int?);")]
    [InlineData("_ = new int[x];")]
    [InlineData("_ = Core.NameLength(x > 0 ? new Customer(\"a\") : new Customer(\"b\"));")]
    [InlineData("_ = Core.NameLength(new Factory().Fixed());")]
    [InlineData("_ = Core.Unwrap(new Factory().FixedWrap());")]
    [InlineData("_ = Core.Unwrap(x > 0 ? new Gen<Customer>(new Customer(\"a\")) : new Gen<Customer>(new Customer(\"b\")));")]
    [InlineData("_ = Core.Unwrap(Enumerable.First(ImmutableArray.Create(new Gen<Customer>(new Customer(\"a\")))));")]
    [InlineData("_ = Core.UseSlot(new Slot(1));")]
    [InlineData("_ = new Tally(x).Twice();")]
    public async Task UnprovedCodeThatRespectsTheContract_IsClean(string body)
    {
        var ver008 = await Ver008Async(Shell(body));
        Assert.True(ver008.Count == 0, Show(ver008));
    }

    /// <summary>The same crossings from proved code are the prover's to check (VER102), not VER008's.</summary>
    [Fact]
    public async Task ProvedCallers_AreNotReported()
    {
        const string shell = """
            [Verifiable]
            public static class ProvedCaller
            {
                public static int Go(Customer c, Box a, Box b, Color color, TodoId id)
                {
                    Spec.Requires(a.Size > 0, "a size");
                    var n = Core.Guarded(1) + Core.NameLength(c) + Core.Shade(color) + a.Checked + a[0] + Core.Id(id);
                    Func<int, int> f = Core.Twice;
                    return n + (a + b).Size + f(1);
                }
            }
            """;
        var ver008 = await Ver008Async(shell);
        Assert.True(ver008.Count == 0, Show(ver008));
    }

    /// <summary>#340: a [PureAxiom] or [Ghost] owner is held to the boundary unless its code is proved; a [PureAxiom] body never is.</summary>
    [Theory]
    [InlineData("public static class Owner { [PureAxiom] public static int F(int x) => Core.Guarded(x); }", true)]
    [InlineData("public static class Owner { [Ghost] public static void F(int x) { Core.Guarded(x); } }", true)]
    [InlineData("[Verifiable] public static class Owner { [PureAxiom] public static int F(int x) => Core.Guarded(x); }", true)]
    [InlineData("[VerifiableCandidate] public static class Owner { public static int F(int x) => Core.Guarded(x); }", true)]
    [InlineData("[Verifiable] public static class Owner { [Ghost] public static void F(int x) { Spec.Requires(x >= 0, \"x\"); Core.Guarded(x); } }", false)]
    [InlineData("[Verifiable] public static class Owner { public static int F(int x) { Spec.Requires(x >= 0, \"x\"); return Core.Guarded(x); } }", false)]
    public async Task PureAxiomGhostAndCandidateOwners_AreHeldToTheBoundaryUnlessProved(string owner, bool reported)
    {
        var ver008 = await Ver008Async(owner);
        Assert.True(reported == ver008.Exists(d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Core.Guarded", StringComparison.Ordinal)), Show(ver008));
    }

    /// <summary>A field or auto-property of a type whose default may break a fact must be set before it can be read.</summary>
    [Theory]
    [InlineData("public sealed class Holder { public TodoId Id; }", true)]
    [InlineData("public sealed class Holder { public TodoId Id { get; set; } }", true)]
    [InlineData("public sealed class Holder { public static Slot Shared; }", true)]
    [InlineData("public sealed class Holder { public TodoId Id = new TodoId(1); }", false)]
    [InlineData("public sealed class Holder { public required TodoId Id { get; init; } }", false)]
    [InlineData("public sealed class Holder { private readonly TodoId _id; public Holder(TodoId id) { _id = id; } public TodoId Id => _id; }", false)]
    [InlineData("public sealed class Holder { private readonly TodoId _id; public Holder(TodoId id, bool b) { if (b) _id = id; } public TodoId Id => _id; }", true)]
    [InlineData("public sealed record Holder(TodoId Id);", false)]
    [InlineData("public sealed class Holder { public int Count; public Customer? Who; }", false)]
    public async Task StorageLeftAtDefault_ReportsVer008(string holder, bool reported)
    {
        var ver008 = await Ver008Async(holder);
        Assert.True(reported == ver008.Exists(d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Holder.", StringComparison.Ordinal)), Show(ver008));
    }

    /// <summary>A struct made by <c>new()</c> and an initializer must set every part whose default may break a fact.</summary>
    [Theory]
    [InlineData("var p = new Wrapper { Id = new TodoId(1) }; _ = p;", false)]
    [InlineData("var p = new Wrapper { Count = 1 }; _ = p;", true)]
    public async Task StructInitializers_MustSetEveryUnsafePart(string body, bool reported)
    {
        var source = "public struct Wrapper { public TodoId Id { get; set; } public int Count { get; set; } }" + Environment.NewLine + Shell(body);
        var ver008 = await Ver008Async(source);
        Assert.True(reported == ver008.Exists(d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Wrapper", StringComparison.Ordinal)), Show(ver008));
    }

    /// <summary>A member write that changes an [Invariant] value after it is made.</summary>
    [Fact]
    public async Task WriteToAnInvariantTypesMember_ReportsVer008()
    {
        const string source = """
            public sealed class Wallet
            {
                public decimal Balance { get; set; }
                public decimal Cash;

                [Invariant("Balance cannot be negative.")]
                public bool NonNegative => Balance >= 0m && Cash >= 0m;
            }

            public static class Shell
            {
                public static void Drain(Wallet w)
                {
                    w.Balance = -1m;
                    w.Cash -= 5m;
                }
            }
            """;
        var ver008 = await Ver008Async(source);
        Assert.Equal(2, ver008.FindAll(d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Wallet", StringComparison.Ordinal)).Count);
    }

    /// <summary>A crossing in a member of a proved type that is itself [Unverifiable] is held to the boundary.</summary>
    [Fact]
    public async Task UnverifiableMemberOfAProvedType_IsHeldToTheBoundary()
    {
        const string source = """
            [Verifiable]
            public static class Mixed
            {
                [Unverifiable]
                public static int Shell(int x) => Core.Guarded(x);
            }
            """;
        var ver008 = await Ver008Async(source);
        Assert.Single(ver008);
    }
}
