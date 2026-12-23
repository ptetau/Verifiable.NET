using System.Collections.Generic;

namespace Verifiable.Analyzers.Tests;

/// <summary>The programs of <see cref="UserCodeChannelTests"/>. See <see cref="Sample"/> for the placeholders.</summary>
public partial class UserCodeChannelTests
{
    /// <summary>
    /// One way C# runs user code. <c>Declarations</c> declare the callee: <c>{M}</c> stands before a member and <c>{T}</c>
    /// before a type that may be left unchecked, and <c>{B}</c> starts the callee's body. <c>Use</c> is the body of
    /// <c>P.M</c>, which claims to return 7.
    /// </summary>
    private sealed record Sample(string Declarations, string Use, bool Requires = true);

    private static readonly Dictionary<string, Sample> Samples = new(System.StringComparer.Ordinal)
    {
        ["decrement-operator"] = new("public readonly struct S { {M}public static S operator --(S a) { {B}return a; } }", "var a = default(S); a--;"),
        ["with-init"] = new("public sealed record C { public int V { get => 0; {M}init { {B} } } }", "_ = new C() with { V = 1 };"),
        ["using-declaration"] = new("public sealed record C : System.IDisposable { {M}public void Dispose() { {B} } }", "using var c = new C();"),
        ["slice-pattern"] = new("public sealed record C { public int Length => 1; public int this[int i] => 1; {M}public int Slice(int a, int b) { {B}return 1; } }", "_ = new C() is [.. var x];"),
        ["implicit-slice"] = new("public sealed record C { public int Length => 1; {M}public int Slice(int a, int b) { {B}return 1; } }", "_ = new C()[1..];"),
        ["property-initializer"] = new("public static class H { {M}public static int F() { {B}return 1; } } public sealed record C { public int V { get; } = H.F(); }", "_ = new C();"),
        ["query"] = new("public static class C { {M}public static int F(int x) { {B}return 1; } }", "var a = System.Collections.Immutable.ImmutableArray.Create(1); _ = System.Linq.Enumerable.Count(from x in a select C.F(x));"),
        ["record-equality"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; } public sealed record O(K V);", "var a = new O(new K()); var b = new O(new K()); _ = a == b;"),
        ["record-hash"] = new("public sealed record K { {M}public override int GetHashCode() { {B}return 1; } public bool Equals(K? o) => true; } public sealed record O(K V);", "_ = new O(new K()).GetHashCode();", Requires: false),
        ["record-to-string"] = new("public sealed record K { {M}public override string ToString() { {B}return \"\"; } } public sealed record O(K V);", "_ = new O(new K()).ToString();", Requires: false),
        ["record-printed-getter"] = new("public sealed record O { public int V { {M}get { {B}return 1; } } }", "_ = new O().ToString();", Requires: false),
        ["tuple-equals-member"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; }", "var a = (new K(), 1); _ = a.Equals(a with { Item1 = new K() });"),
        ["copy-constructor"] = new("{T}public sealed record O { public O() { } private O(O o) { {B} } }", "_ = new O() with { };"),
        ["generic-new"] = new("{T}public sealed record C { public C() { {B} } } public static class H { public static T F<T>() where T : new() => new T(); }", "_ = H.F<C>();"),
        ["max-compare"] = new("public sealed record K : System.IComparable<K> { {M}public int CompareTo(K? o) { {B}return 0; } }", "_ = System.Linq.Enumerable.Max(System.Collections.Immutable.ImmutableArray.Create(new K(), new K()));"),
        ["default-interface"] = new("public interface I { {M}int F() { {B}return 1; } } public sealed record C : I;", "I i = new C(); _ = i.F();"),
        ["this-ctor"] = new("{T}public sealed record D { public int X { get; } public D() : this(1) { } public D(int x) { {B}X = x; } }", "_ = new D();"),
        ["base-ctor"] = new("{T}public record C { public int X { get; } public C(int x) { {B}X = x; } } public sealed record D : C { public D() : base(1) { } }", "_ = new D();"),
        ["implicit-ctor"] = new("{T}public record C { public C() { {B} } } public sealed record D : C;", "_ = new D();"),
        ["ctor-recursion"] = new("public record B { public B() { _ = new D(); } } public sealed record D : B { public D() { } }", "_ = new D();"),
        ["foreach"] = new("public sealed record C { {M}public E GetEnumerator() { {B}return new E(); } } public readonly record struct E { public int Current => 0; public bool MoveNext() => false; }", "foreach (var x in new C()) { Spec.LoopInvariant(true, \"i\"); Spec.Decreases(0, \"d\"); }"),
        ["to-string"] = new("public sealed record C { {M}public override string ToString() { Spec.Ensures<string>(r => r == \"\", \"e\"); {B}return \"\"; } }", "var s = \"a\" + new C();"),
        ["collection-initializer"] = new("public sealed record C : System.Collections.IEnumerable { {M}public void Add(int x) { {B} } [Unverifiable] public System.Collections.IEnumerator GetEnumerator() => null!; }", "_ = new C { 1 };"),
        ["collection-builder"] = new("[System.Runtime.CompilerServices.CollectionBuilder(typeof(B), \"Create\")] public sealed record C { [Unverifiable] public System.Collections.Generic.IEnumerator<int> GetEnumerator() => null!; } public static class B { {M}public static C Create(System.ReadOnlySpan<int> x) { {B}return new C(); } }", "C c = [1, 2];"),
        ["spread"] = new("public sealed record C { {M}public E GetEnumerator() { {B}return new E(); } } public readonly record struct E { public int Current => 0; public bool MoveNext() => false; }", "System.Collections.Immutable.ImmutableArray<int> a = [.. new C()];"),
        ["virtual-init"] = new("public record B { public virtual int V { get => 0; init { } } } public sealed record D : B { public override int V { get => 0; {M}init { {B} } } }", "B b = new D(); _ = b with { V = 1 };"),
        ["virtual-getter"] = new("public record B { public virtual int V => 0; } public sealed record D : B { public override int V { {M}get { {B}return 1; } } }", "B b = new D(); _ = b.V;"),
        ["call-argument"] = new("public sealed record R(int V); public static class C { public static int F(R r) => r.V; }", "_ = C.F(null!);"),
        ["tuple-conversion-argument"] = new("public sealed record R(int V); public readonly record struct S { public static implicit operator S(R r) { _ = r.V; return default; } }", "(R, int) a = (null!, 1); (S, int) b = a;"),
        ["finally-recursion"] = new("public sealed record C : System.IDisposable { public void Dispose() { using var c = new C(); } }", "using var c = new C();"),
        ["operator-recursion"] = new("public readonly record struct S { public static S operator -(S a) => -a; }", "_ = -default(S);"),
        ["call"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "_ = C.F();"),
        ["new"] = new("{T}public sealed record C { public C() { {B} } }", "_ = new C();"),
        ["implicit-base-ctor"] = new("{T}public record C { public C() { {B} } } public sealed record D : C { public D() { } }", "_ = new D();"),
        ["instance-field-initializer"] = new("public static class H { {M}public static int F() { {B}return 1; } } public sealed record C { private readonly int _x = H.F(); }", "_ = new C();"),
        ["static-field-initializer"] = new("public static class H { {M}public static int F() { {B}return 1; } } public static class C { public static readonly int X = H.F(); public static int G() => 1; }", "_ = C.X;"),
        ["static-constructor"] = new("{T}public static class C { static C() { {B} } public static int G() => 1; }", "_ = C.G();", Requires: false),
        ["event-initializer"] = new("public static class H { {M}public static System.Action F() { {B}return null!; } } public sealed record C { public event System.Action E = H.F(); }", "_ = new C();"),
        ["getter"] = new("public static class C { public static int V { {M}get { {B}return 1; } } }", "_ = C.V;"),
        ["indexer"] = new("public sealed record C { public int this[int i] { {M}get { {B}return 1; } } }", "_ = new C()[0];"),
        ["init"] = new("public sealed record C { public int V { get => 0; {M}init { {B} } } }", "_ = new C { V = 1 };"),
        ["binary"] = new("public readonly struct S { {M}public static S operator +(S a, S b) { {B}return a; } }", "var a = default(S); _ = a + a;"),
        ["unary"] = new("public readonly struct S { {M}public static S operator -(S a) { {B}return a; } }", "var a = default(S); _ = -a;"),
        ["equality"] = new("public readonly struct S { {M}public static bool operator ==(S a, S b) { {B}return true; } public static bool operator !=(S a, S b) => false; }", "var a = default(S); _ = a == a;"),
        ["compound-operator"] = new("public readonly struct S { {M}public static S operator +(S a, S b) { {B}return a; } }", "var a = default(S); a += a;"),
        ["increment-operator"] = new("public readonly struct S { {M}public static S operator ++(S a) { {B}return a; } }", "var a = default(S); a++;"),
        ["truth-operator"] = new("public readonly struct S { {M}public static bool operator true(S a) { {B}return true; } public static bool operator false(S a) => false; }", "var a = default(S); if (a) { }"),
        ["implicit-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "var a = default(S); int b = a;"),
        ["explicit-conversion"] = new("public readonly struct S { {M}public static explicit operator int(S a) { {B}return 1; } }", "var a = default(S); _ = (int)a;"),
        ["compound-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } public static implicit operator S(int a) => default; }", "var a = default(S); a <<= 1;"),
        ["coalesce-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "S? a = default(S); int b = a ?? 0;"),
        ["tuple-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "var a = (default(S), 2); (int, int) b = a;"),
        ["deconstruction-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "int x; int y; (x, y) = (default(S), 2);"),
        ["deconstruct"] = new("public sealed record C { {M}public void Deconstruct(out int a, out int b) { {B}a = 1; b = 2; } }", "var (x, y) = new C();"),
        ["positional-pattern"] = new("public sealed record C { {M}public void Deconstruct(out int a, out int b) { {B}a = 1; b = 2; } }", "_ = new C() is (1, 2);"),
        ["property-pattern"] = new("public sealed record C { public int V { {M}get { {B}return 1; } } }", "_ = new C() is { V: 1 };"),
        ["list-pattern"] = new("public sealed record C { public int Length => 1; public int this[int i] { {M}get { {B}return 1; } } }", "_ = new C() is [1];"),
        ["implicit-indexer"] = new("public sealed record C { public int Length => 1; public int this[int i] { {M}get { {B}return 1; } } }", "_ = new C()[^1];"),
        ["using"] = new("public sealed record C : System.IDisposable { {M}public void Dispose() { {B} } }", "using (var c = new C()) { }"),
        ["interpolation"] = new("public sealed record C { {M}public override string ToString() { {B}return \"\"; } }", "var s = $\"a{new C()}\";"),
        ["interpolation-handler"] = new("[System.Runtime.CompilerServices.InterpolatedStringHandler] {T}public readonly ref struct H { public H(int a, int b) { {B} } public void AppendLiteral(string s) { } public void AppendFormatted(int x) { } } public static class C { public static void F(H h) { } }", "int x = 1; C.F($\"a{x}\");"),
        ["event-add"] = new("public sealed record C { public event System.Action E { {M}add { {B} } remove { } } }", "new C().E += null;"),
        ["event-raise"] = new("public sealed record C { private event System.Action? E; {M}public void F() { {B}E?.Invoke(); } }", "new C().F();"),
        ["delegate"] = new("public static class C { {M}public static void F() { {B} } }", "System.Action a = C.F; a();"),
        ["lambda"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "System.Func<int> a = () => C.F(); _ = a();"),
        ["local-function"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "int G() => C.F(); _ = G();"),
        ["dynamic"] = new("public static class C { {M}public static void F(int x) { {B} } }", "dynamic d = 1; C.F(d);"),
        ["tuple-equality"] = new("public readonly struct S { {M}public static bool operator ==(S a, S b) { {B}return true; } public static bool operator !=(S a, S b) => false; }", "var a = (default(S), 1); _ = a == a;"),
        ["linq-lambda"] = new("public static class C { {M}public static int F(int x) { {B}return 1; } }", "var a = System.Collections.Immutable.ImmutableArray.Create(1); _ = System.Linq.Enumerable.Count(System.Linq.Enumerable.Select(a, x => C.F(x)));"),
        ["collection-equality"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; }", "var s = System.Collections.Immutable.ImmutableHashSet<K>.Empty.Add(new K()).Add(new K());"),
        ["collection-hash"] = new("public sealed record K { {M}public override int GetHashCode() { {B}return 1; } public bool Equals(K? o) => true; }", "var s = System.Collections.Immutable.ImmutableHashSet<K>.Empty.Add(new K());"),
        ["collection-contains"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; }", "var a = System.Collections.Immutable.ImmutableArray.Create(new K()); _ = a.Contains(new K());"),
        ["collection-compare"] = new("public sealed record K : System.IComparable<K> { {M}public int CompareTo(K? o) { {B}return 0; } }", "var s = System.Collections.Immutable.ImmutableSortedSet<K>.Empty.Add(new K()).Add(new K());"),
        ["new-recursion"] = new("public sealed record C { private readonly C _next = new C(); }", "_ = new C();"),
        ["await"] = new("public static class C { {M}public static async System.Threading.Tasks.Task F() { {B}await System.Threading.Tasks.Task.CompletedTask; } }", "_ = C.F();"),
        ["iterator"] = new("public static class C { {M}public static System.Collections.Generic.IEnumerable<int> F() { {B}yield return 1; } }", "_ = C.F();"),
    };
}
