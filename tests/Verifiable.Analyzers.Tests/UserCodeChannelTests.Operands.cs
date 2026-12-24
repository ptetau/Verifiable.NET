using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#426 and #330: what is handed to user code as an operand is checked, and read when C# reads it.</summary>
public partial class UserCodeChannelTests
{
    private const string Operands = """
        public sealed record Sq(int Size);
        public sealed record Box<T>(T V);
        public sealed record O(int N)
        {
            public static int operator +(O o, (Sq, int) v) => v.Item1.Size;
            public static int operator -(O o, Sq s) => s.Size;
            public static int operator -(O o) => o.N;
            public static bool operator <(O o, Sq s) => s.Size > 0;
            public static bool operator >(O o, Sq s) => s.Size < 0;
        }
        public sealed record W(int N)
        {
            public static implicit operator int(W w) => w.N;
            public static explicit operator long(W w) => w.N;
        }
        public sealed record K(int N)
        {
            public static explicit operator int(K k) => k.N;
            public static explicit operator checked int(K k) => k.N;
        }
        public sealed record U(int N) { public static explicit operator U(Box<Sq> b) => new U(b.V.Size); public static implicit operator U(int n) => new U(n); }
        """;

    [Theory]
    [InlineData("static int F(O o, (Sq? A, int B) r) => o + r;", "F(new O(0), (null, 1))")]
    [InlineData("static int F(O o, ((Sq? A, int B) C, int D) r) => o + r.C;", "F(new O(0), ((null, 1), 1))")]
    [InlineData("static int F(O o, Sq? q) => o - q!;", "F(new O(0), null)")]
    [InlineData("static int F(O? o) => -o!;", "F(null)")]
    [InlineData("static bool F(O o, Sq? q) => o < q!;", "F(new O(0), null)")]
    [InlineData("static int F(W? w) { int x = w!; return x; }", "F(null)")]
    [InlineData("static long F(W? w) => (long)w!;", "F(null)")]
    [InlineData("static int F(K? k) => checked((int)k!);", "F(null)")]
    [InlineData("static int F(Box<Sq?> b) => ((U)b).N;", "F(new Box<Sq?>(null))")]
    [InlineData("static int F(W? w) { (int A, int B) t = (w!, 1); return t.A; }", "F(null)")]
    [InlineData("static int F((W? A, int B) p) { (int A, int B) t = p; return t.A; }", "F((null, 1))")]
    [InlineData("static int F((W? A, int B) p) { (int a, int b) = p; return a; }", "F((null, 1))")]
    [InlineData("static int F(System.Collections.Immutable.ImmutableArray<W?> ws) { var s = 0; foreach (int x in ws) { Spec.LoopInvariant(s == 0, \"z\"); Spec.Decreases(1, \"d\"); s = 0; } return s; }", "F(System.Collections.Immutable.ImmutableArray.Create((W?)null))")]
    [InlineData("static int F(W? w) { switch (w!) { case 0: return 1; default: return 2; } }", "F(null)")]
    [InlineData("static int F(W? w) { int x = 0; x += w!; return x; }", "F(null)")]
    public async Task ANullOperand_IsNotProved(string member, string call) => await AssertRefusedAndThrows(Operands, member, call, "must be non-null");

    [Theory]
    [InlineData("static int F(O o, (Sq? A, int B) r) { if (r.A is null) { return 0; } return o + (r.A, r.B); }", "F(new O(0), (null, 1))")]
    [InlineData("static int F(O o, Sq? q) => q is null ? 0 : o - q;", "F(new O(0), null)")]
    [InlineData("static int F(O o) => (o - new Sq(1)) ^ (-o) ^ (o + (new Sq(1), 2));", "F(new O(0))")]
    [InlineData("static int F(W? w) => w is null ? 0 : w;", "F(null)")]
    [InlineData("static int F(W w) { (int A, int B) t = (w, 1); long l = (long)w; return t.A ^ checked((int)new K(1)) ^ (int)l; }", "F(new W(1))")]
    [InlineData("static int F(U u) => ((U)new Box<Sq>(new Sq(3))).N;", "F(0)")]
    public async Task ACheckedOrNewOperand_IsProved(string member, string call) => await AssertProvedAndRuns(Operands, member, call);

    private const string ByReference = """
        public sealed record C { public int this[in int k] { get { Spec.Requires(k == 1, "p"); return 100 / (k - 2); } } }
        public sealed record D { public int V { get; } public D(in int a, int b) { Spec.Requires(a == 1, "p"); V = 100 / (a - 2); } }
        public readonly record struct S(int A)
        {
            public static int operator +(in S a, in S b) { Spec.Requires(a.A == 1, "p"); return 100 / (a.A - 2); }
            public int Get(int ignored) { Spec.Requires(A == 1, "p"); return 100 / (A - 2); }
        }
        public static class X
        {
            public static int M(in int a, int b) { Spec.Requires(a == 1, "p"); return 100 / (a - 2); }
            public static int R(ref readonly int a, int b) { Spec.Requires(a == 1, "p"); return 100 / (a - 2); }
            public static int Ext(this in int a, int b) { Spec.Requires(a == 1, "p"); return 100 / (a - 2); }
            public static int Two(in int a, in int b) => a ^ b;
        }
        """;

    [Theory]
    [InlineData("static int F() { int n = 1; return X.M(in n, n = 2); }")]
    [InlineData("static int F() { int n = 1; return X.M(n, n = 2); }")]
    [InlineData("static int F() { int n = 1; return X.M(a: in n, b: n = 2); }")]
    [InlineData("static int F() { int n = 1; return X.R(in n, n = 2); }")]
    [InlineData("static int F() { int n = 1; return X.M(in n, ++n); }")]
    [InlineData("static int F() { int n = 1; return X.M(in n, n == 1 ? n = 2 : 0); }")]
    [InlineData("static int F() { int n = 1; return n.Ext(n = 2); }")]
    [InlineData("static int F() { int n = 1; return new D(in n, n = 2).V; }")]
    [InlineData("static int F() { int n = 1; return new C()[in n, n = 2]; }")]
    [InlineData("static int F() { var s = new S(1); return s + (s = new S(2)); }")]
    [InlineData("static int F() { var s = new S(1); return s.Get((s = new S(2)).A); }")]
    [InlineData("static int F() { int n = 1; int Set() { n = 2; return 0; } return X.M(in n, Set()); }")]
    public async Task AVariableChangedBeforeTheCalleeReadsIt_IsNotProved(string member)
    {
        var declarations = member.Contains("[in n, n = 2]", StringComparison.Ordinal)
            ? ByReference.Replace("this[in int k]", "this[in int k, int j]", StringComparison.Ordinal)
            : ByReference;
        await AssertRefusedAndThrows(declarations, member, "F()", "after it changes");
    }

    [Theory]
    [InlineData("static int F() { int n = 1; return X.M(in n, n + 1); }")]
    [InlineData("static int F() { int n = 1; int m = 0; return X.M(in n, m = 2); }")]
    [InlineData("static int F() { int n = 0; return X.M(n = 1, n + 1) ^ X.M(in n, 0); }")]
    [InlineData("static int F() { int n = 1; int m = 0; return X.Two(in n, m = 2); }")]
    [InlineData("static int F() { var s = new S(1); return s.Get(s.A) ^ (s + new S(2)); }")]
    public async Task AVariableNothingChanges_IsStillProved(string member) => await AssertProvedAndRuns(ByReference, member, "F()");

    /// <summary>
    /// The C# compiler itself crashes on a `ref readonly` indexer argument in an object initializer with a `?:` value
    /// (`Unexpected value 'RefReadOnlyParameter'`), so such a build fails; the prover refuses it besides.
    /// </summary>
    [Fact]
    public async Task ARefReadonlyIndexerInAnInitializer_IsRefused()
    {
        var errors = await Errors(Program(
            "public sealed record C { public int this[ref readonly int k] { get => 0; init { } } }",
            "int n = 0; _ = new C { [in n] = n == 0 ? 1 : 2 };"));
        Assert.True(errors.Exists(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) && Names(d, "by-reference parameter")), Show(errors));
    }

    [Theory]
    [InlineData("public sealed record K { private readonly int _f; public int V { get; } public K() { _f = 1; V = X.M(in _f, _f = 2); } }", "new K()")]
    [InlineData("public sealed record K { private readonly int _f; public int V { get; } public K(int k) { _f = 1; V = X.M(in _f, _f = k); } }", "new K(2)")]
    [InlineData("public readonly struct K { private readonly int _f; public int V { get; } public K(int k) { _f = 1; V = X.M(in _f, _f = k); } }", "new K(2)")]
    [InlineData("public readonly record struct B(int V) { public int Get(int ignored) { Spec.Requires(V == 1, \"p\"); return 100 / (V - 2); } } public sealed record K { private readonly B _b; public int V { get; } public K() { _b = new B(1); V = _b.Get((_b = new B(2)).V); } }", "new K()")]
    [InlineData("public sealed record K { private readonly int _f; public int W { get => 0; init { _f = 1; _ = X.M(in _f, _f = value); } } }", "new K { W = 2 }")]
    [InlineData("public sealed record K { private readonly int _f; public int V { get; } public int W { get => 0; init { _f = value; } } public K() { _f = 1; V = X.M(in _f, W = 2); } }", "new K()")]
    [InlineData("public static class K { private static readonly int F = 1; public static readonly int V; static K() { V = X.M(in F, F = 2); } }", "K.V")]
    [InlineData("public static class K { private static readonly int F = 1; public static readonly int V = X.M(in F, F = 2); }", "K.V")]
    public async Task AReadonlyFieldChangedWhileItIsBuilt_IsNotProved(string type, string use)
    {
        var declarations = ByReference + "\n" + type;
        var errors = await Errors(Program(declarations, "")).ConfigureAwait(true);
        Assert.True(errors.Exists(d => Names(d, "after it changes")), Show(errors));
        var thrown = Assert.ThrowsAny<Exception>(() => Run(Program(declarations, $"_ = {use};"), a => a.GetType("N.P")!.GetMethod("M")!.Invoke(obj: null, parameters: null)));
        while (thrown is TargetInvocationException or TypeInitializationException)
        {
            thrown = thrown.InnerException!;
        }

        Assert.IsType<DivideByZeroException>(thrown);
    }

    private const string Vectors = """
        public readonly record struct Vec
        {
            public int X { get; init; }
            public static int Dot(in Vec a, in Vec b) => a.X ^ b.X;
            public int Get(Vec other) => X ^ other.X;
            public static int operator +(in Vec a, in Vec b) => a.X ^ b.X;
        }
        public readonly record struct Outer { public Vec P { get; init; } }
        public static class Ext { public static int Both(this in Vec a, Vec b) => a.X ^ b.X; }
        """;

    [Theory]
    [InlineData("static int F(in Vec v) => Vec.Dot(in v, v with { X = 2 });", "F(default)")]
    [InlineData("static int F(in Vec v) => Vec.Dot(in v, new Vec { X = 1 });", "F(default)")]
    [InlineData("static int F(in Vec v) => v.Get(v with { X = 2 });", "F(default)")]
    [InlineData("static int F(in Vec v) => v.Both(v with { X = 2 });", "F(default)")]
    [InlineData("static int F(in Vec v) => v + (v with { X = 2 });", "F(default)")]
    [InlineData("static int F(in Vec v) => Vec.Dot(in v, new Outer { P = new Vec { X = 1 } }.P);", "F(default)")]
    public async Task AChangeOfANewValue_IsStillProved(string member, string call) => await AssertProvedAndRuns(Vectors, member, call).ConfigureAwait(true);

    /// <summary>`a &amp;&amp; b` evaluates `a` once into a copy, which is what the `in` operator `&amp;` is given.</summary>
    [Fact]
    public async Task TheLeftOperandOfAConditionalOperator_IsACopy() => await AssertProvedAndRuns(
        """
        public readonly record struct S(int A)
        {
            public static S operator &(in S a, in S b) { Spec.Requires(a.A == 1, "p"); return new S(100 / (a.A - 2)); }
            public static bool operator true(S a) => true;
            public static bool operator false(S a) => false;
        }
        """,
        "static int F() { var s = new S(1); return (s && (s = new S(2))).A; }", "F()").ConfigureAwait(true);

    private static async Task AssertRefusedAndThrows(string declarations, string member, string call, string reason)
    {
        var source = Program(declarations + "\npublic static class A { public " + member + " }", $"_ = A.{call};");
        var errors = await Errors(source).ConfigureAwait(true);
        Assert.True(errors.Exists(d => Names(d, reason)), $"Not refused for '{reason}':\n{Show(errors)}");
        Assert.True(errors.TrueForAll(d => Refusals.Contains(d.Id)), Show(errors));
        var thrown = Assert.ThrowsAny<TargetInvocationException>(() => Run(source, a => a.GetType("N.P")!.GetMethod("M")!.Invoke(obj: null, parameters: null)));
        Assert.True(thrown.InnerException is NullReferenceException or DivideByZeroException, thrown.ToString());
    }

    private static async Task AssertProvedAndRuns(string declarations, string member, string call)
    {
        var source = Program(declarations + "\npublic static class A { public " + member + " }", $"_ = A.{call};");
        var errors = await Errors(source).ConfigureAwait(true);
        Assert.True(errors.Count == 0, Show(errors));
        Run(source, a => Assert.Equal(7, a.GetType("N.P")!.GetMethod("M")!.Invoke(obj: null, parameters: null)));
    }
}
