using System.Collections.Generic;

namespace Verifiable.Analyzers.Tests;

/// <summary>The programs of <see cref="UserCodeChannelTests"/>. See <see cref="Sample"/> for the placeholders.</summary>
public partial class UserCodeChannelTests
{
    private const string InitRequires = "The precondition of an 'init' accessor is refused where the property is assigned, so there is no good callee with one.";

    private const string RecordRequires = "A member the compiler wrote refuses a callee with a precondition, so there is no good callee with one.";

    private const string RuntimeRequires = "No call is written where the runtime runs it, so no Requires has a place to be checked.";

    /// <summary>
    /// One way C# runs user code. <c>Declarations</c> declare the callee: <c>{M}</c> stands before a member and <c>{T}</c>
    /// before a type that may be left unchecked, and <c>{B}</c> starts the callee's body. <c>Use</c> is the body of
    /// <c>P.M</c>, which claims to return 7. A funnelled program names its <c>Callee</c>, which the refusal of an
    /// unchecked callee must name, and says in <c>NoRequires</c> why it has no broken-<c>Requires</c> case. A refused program gives
    /// the <c>Id</c> and the <c>Reason</c> of its refusal.
    /// </summary>
    private sealed record Sample(string Declarations, string Use, string? Callee = null, string? NoRequires = null, string? Id = null, string? Reason = null);

    private static readonly Dictionary<string, Sample> Samples = new(System.StringComparer.Ordinal)
    {
        ["module-initializer"] = new("internal static class Boot { [System.Runtime.CompilerServices.ModuleInitializer] [Unverifiable] internal static void Init() => throw new System.InvalidOperationException(); }", "", Id: "VER006", Reason: "N.Boot.Init"),
        ["module-initializer-checked"] = new("internal static class Boot { {M}[System.Runtime.CompilerServices.ModuleInitializer] internal static void Init() { {B} } }", "", Callee: "N.Boot.Init", NoRequires: RuntimeRequires),
        ["finalizer"] = new("public sealed record C { [Unverifiable] ~C() => throw new System.InvalidOperationException(); }", "_ = new C();", Id: "VER006", Reason: "N.C.~C"),
        ["finalizer-checked"] = new("public sealed record C { {M}~C() { {B} } }", "_ = new C();", Callee: "N.C.~C", NoRequires: RuntimeRequires),
        ["decrement-operator"] = new("public readonly struct S { {M}public static S operator --(S a) { {B}return a; } }", "var a = default(S); a--;", Callee: "S.op_Decrement"),
        ["with-init"] = new("public sealed record C { public int V { get => 0; {M}init { {B} } } }", "_ = new C() with { V = 1 };", Callee: "C.V.init", NoRequires: InitRequires),
        ["using-declaration"] = new("public sealed record C : System.IDisposable { {M}public void Dispose() { {B} } }", "using var c = new C();", Callee: "C.Dispose()"),
        ["slice-pattern"] = new("public sealed record C { public int Length => 1; public int this[int i] => 1; {M}public int Slice(int a, int b) { {B}return 1; } }", "_ = new C() is [.. var x];", Id: "VER101", Reason: "Unsupported list pattern '[.. var x]' on 'N.C'"),
        ["implicit-slice"] = new("public sealed record C { public int Length => 1; {M}public int Slice(int a, int b) { {B}return 1; } }", "_ = new C()[1..];", Id: "VER101", Reason: "it calls 'N.C.Slice(int, int)'"),
        ["property-initializer"] = new("public static class H { {M}public static int F() { {B}return 1; } } public sealed record C { public int V { get; } = H.F(); }", "_ = new C();", Id: "VER101", Reason: "Omitted member 'V' on 'C' has a custom member initializer"),
        ["query"] = new("public static class C { {M}public static int F(int x) { {B}return 1; } }", "var a = System.Collections.Immutable.ImmutableArray.Create(1); _ = System.Linq.Enumerable.Count(from x in a select C.F(x));", Id: "VER101", Reason: "Unsupported LINQ source"),
        ["record-equality"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; } public sealed record O(K V);", "var a = new O(new K()); var b = new O(new K()); _ = a == b;", Id: "VER101", Reason: "'K' declares its own Equals"),
        ["record-hash"] = new("public sealed record K { {M}public override int GetHashCode() { {B}return 1; } public bool Equals(K? o) => true; } public sealed record O(K V);", "_ = new O(new K()).GetHashCode();", Callee: "K.GetHashCode()", NoRequires: RecordRequires),
        ["record-hash-requires"] = new("public sealed record K(int N) { public override int GetHashCode() { Spec.Requires(N > 0, \"p\"); return 100 / N; } public bool Equals(K? o) => true; } public sealed record O(K V);", "_ = new O(new K(0)).GetHashCode();", Id: "VER101", Reason: "calls 'K.GetHashCode', whose Spec.Requires is not checked"),
        ["record-to-string-requires"] = new("public sealed record K(int N) { public override string ToString() { Spec.Requires(N > 0, \"p\"); return (100 / N) > 0 ? \"a\" : \"b\"; } } public sealed record O(K V);", "_ = new O(new K(0)).ToString();", Id: "VER101", Reason: "calls 'K.ToString', whose Spec.Requires is not checked"),
        ["record-printed-getter-requires"] = new("public sealed record O(int N) { public int V { get { Spec.Requires(N > 0, \"p\"); return 100 / N; } } }", "_ = new O(0).ToString();", Id: "VER101", Reason: "calls 'O.get_V', whose Spec.Requires is not checked"),
        ["init-recursion"] = new("public sealed record C { public int V { get => 0; init { _ = new C { V = 1 }; } } }", "_ = new C { V = 1 };", Id: "VER101", Reason: "`C.set_V` calls itself but has no `Spec.Decreases"),
        ["indexer-init-recursion"] = new("public sealed record C { public int this[int i] { get => 0; init { _ = new C { [0] = 1 }; } } }", "_ = new C { [0] = 1 };", Id: "VER101", Reason: "`C.set_Item` calls itself but has no `Spec.Decreases"),
        ["stateless-ctor-recursion"] = new("public sealed record C { public C() { _ = new C(); } }", "_ = new C();", Id: "VER101", Reason: "`C..ctor` calls itself but has no `Spec.Decreases"),
        ["record-to-string"] = new("public sealed record K { {M}public override string ToString() { {B}return \"\"; } } public sealed record O(K V);", "_ = new O(new K()).ToString();", Callee: "K.ToString()", NoRequires: RecordRequires),
        ["record-printed-getter"] = new("public sealed record O { public int V { {M}get { {B}return 1; } } }", "_ = new O().ToString();", Callee: "O.V.get", NoRequires: RecordRequires),
        ["tuple-equals-member"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; }", "var a = (new K(), 1); _ = a.Equals(a with { Item1 = new K() });", Id: "VER101", Reason: "'K' declares its own Equals"),
        ["copy-constructor"] = new("{T}public sealed record O { public O() { } private O(O o) { {B} } }", "_ = new O() with { };", Id: "VER101", Reason: "declares its own copy constructor"),
        ["generic-new"] = new("{T}public sealed record C { public C() { {B} } } public static class H { public static T F<T>() where T : new() => new T(); }", "_ = H.F<C>();", Id: "VER101", Reason: "'TypeParameterObjectCreation' ('new T()')"),
        ["max-compare"] = new("public sealed record K : System.IComparable<K> { {M}public int CompareTo(K? o) { {B}return 0; } }", "_ = System.Linq.Enumerable.Max(System.Collections.Immutable.ImmutableArray.Create(new K(), new K()));", Id: "VER101", Reason: "Max is modelled over the integer types"),
        ["default-interface"] = new("public interface I { {M}int F() { {B}return 1; } } public sealed record C : I;", "I i = new C(); _ = i.F();", Id: "VER101", Reason: "Virtual call to 'I.F'"),
        ["this-ctor"] = new("{T}public sealed record D { public int X { get; } public D() : this(1) { } public D(int x) { {B}X = x; } }", "_ = new D();", Id: "VER101", Reason: "Constructor of 'D' has custom logic"),
        ["base-ctor"] = new("{T}public record C { public int X { get; } public C(int x) { {B}X = x; } } public sealed record D : C { public D() : base(1) { } }", "_ = new D();", Id: "VER101", Reason: "Constructor of 'D' has custom logic"),
        ["implicit-ctor"] = new("public record C { public C() { var x = 1; } } public sealed record D : C;", "_ = new D();", Id: "VER101", Reason: "Constructor of 'D' has custom logic"),
        ["ctor-recursion"] = new("public record B { public B() { _ = new D(); } } public sealed record D : B { public D() { } }", "_ = new D();", Id: "VER101", Reason: "can call it back but has no `Spec.Decreases(...)`"),
        ["foreach"] = new("public sealed record C { {M}public E GetEnumerator() { {B}return new E(); } } public readonly record struct E { public int Current => 0; public bool MoveNext() => false; }", "foreach (var x in new C()) { Spec.LoopInvariant(true, \"i\"); Spec.Decreases(0, \"d\"); }", Callee: "C.GetEnumerator()"),
        ["to-string"] = new("public sealed record C { {M}public override string ToString() { Spec.Ensures<string>(r => r == \"\", \"e\"); {B}return \"\"; } }", "var s = \"a\" + new C();", Callee: "C.ToString()"),
        ["collection-initializer"] = new("public sealed record C : System.Collections.IEnumerable { {M}public void Add(int x) { {B} } [Unverifiable] public System.Collections.IEnumerator GetEnumerator() => null!; }", "_ = new C { 1 };", Callee: "C.Add("),
        ["collection-builder"] = new("[System.Runtime.CompilerServices.CollectionBuilder(typeof(B), \"Create\")] public sealed record C { [Unverifiable] public System.Collections.Generic.IEnumerator<int> GetEnumerator() => null!; } public static class B { {M}public static C Create(System.ReadOnlySpan<int> x) { {B}return new C(); } }", "C c = [1, 2];", Id: "VER101", Reason: "by calling 'B.Create(ReadOnlySpan<int>)'"),
        ["spread"] = new("public sealed record C { {M}public E GetEnumerator() { {B}return new E(); } } public readonly record struct E { public int Current => 0; public bool MoveNext() => false; }", "System.Collections.Immutable.ImmutableArray<int> a = [.. new C()];", Id: "VER101", Reason: "Spread element in collection expression '[.. new C()]'"),
        ["virtual-init"] = new("public record B { public virtual int V { get => 0; init { } } } public sealed record D : B { public override int V { get => 0; {M}init { {B} } } }", "B b = new D(); _ = b with { V = 1 };", Id: "VER006", Reason: "`B.V (init)` runs here"),
        ["virtual-getter"] = new("public record B { public virtual int V => 0; } public sealed record D : B { public override int V { {M}get { {B}return 1; } } }", "B b = new D(); _ = b.V;", Id: "VER101", Reason: "Virtual property read of 'B.V'"),
        ["call-argument"] = new("public sealed record R(int V); public static class C { public static int F(R r) => r.V; }", "_ = C.F(null!);", Id: "VER102", Reason: "The parameter 'r' of 'C.F' has the non-nullable type"),
        ["tuple-conversion-argument"] = new("public sealed record R(int V); public readonly record struct S { public static implicit operator S(R r) { _ = r.V; return default; } }", "(R, int) a = (null!, 1); (S, int) b = a;", Id: "VER102", Reason: "The element 'Item1' of '(N.R, int)'"),
        ["finally-recursion"] = new("public sealed record C : System.IDisposable { public void Dispose() { using var c = new C(); } }", "using var c = new C();", Id: "VER101", Reason: "`C.Dispose` calls itself"),
        ["operator-recursion"] = new("public readonly record struct S { public static S operator -(S a) => -a; }", "_ = -default(S);", Id: "VER101", Reason: "`S.op_UnaryNegation` calls itself"),
        ["property-set"] = new("public sealed record C { public int V { get => 0; {M}set { {B} } } }", "var c = new C(); c.V = 1;", Id: "VER001", Reason: "`settable property 'C.V'`"),
        ["foreach-move-next"] = new("public sealed record C { public E GetEnumerator() => new E(); } public readonly record struct E { public int Current => 0; {M}public bool MoveNext() { {B}return false; } }", "foreach (var x in new C()) { Spec.LoopInvariant(true, \"i\"); Spec.Decreases(0, \"d\"); }", Callee: "E.MoveNext()"),
        ["foreach-current"] = new("public sealed record C { public E GetEnumerator() => new E(); } public readonly record struct E { public int Current { {M}get { {B}return 0; } } public bool MoveNext() => true; }", "foreach (var x in new C()) { Spec.LoopInvariant(true, \"i\"); Spec.Decreases(0, \"d\"); break; }", Callee: "E.Current"),
        ["foreach-dispose"] = new("public sealed record C { public E GetEnumerator() => new E(); } public readonly record struct E : System.IDisposable { public int Current => 0; public bool MoveNext() => false; {M}public void Dispose() { {B} } }", "foreach (var x in new C()) { Spec.LoopInvariant(true, \"i\"); Spec.Decreases(0, \"d\"); }", Callee: "E.Dispose()"),
        ["foreach-conversion"] = new("public sealed record C { public E GetEnumerator() => new E(); } public readonly record struct E { public V Current => default; public bool MoveNext() => true; } public readonly record struct V { {M}public static explicit operator int(V v) { {B}return 1; } }", "foreach (int x in new C()) { Spec.LoopInvariant(true, \"i\"); Spec.Decreases(0, \"d\"); break; }", Callee: "V.op_Explicit"),
        ["await-using"] = new("public sealed record C : System.IAsyncDisposable { {M}public System.Threading.Tasks.ValueTask DisposeAsync() { {B}return default; } } public static class H { public static async System.Threading.Tasks.Task F() { await using var c = new C(); } }", "_ = H.F();", Id: "VER006", Reason: "'await using' disposes it"),
        ["custom-awaiter"] = new("public sealed record C { {M}public A GetAwaiter() { {B}return new A(); } } public readonly record struct A : System.Runtime.CompilerServices.INotifyCompletion { public bool IsCompleted => true; public void GetResult() { } public void OnCompleted(System.Action a) { } } public static class H { public static async System.Threading.Tasks.Task F() { await new C(); } }", "_ = H.F();", Id: "VER101", Reason: "'await new C()'"),
        ["and-also"] = new("public readonly struct S { {M}public static S operator &(S a, S b) { {B}return a; } public static bool operator true(S a) => true; public static bool operator false(S a) => false; }", "var a = default(S); if (a && a) { }", Callee: "S.op_BitwiseAnd"),
        ["or-else"] = new("public readonly struct S { {M}public static S operator |(S a, S b) { {B}return a; } public static bool operator true(S a) => false; public static bool operator false(S a) => false; }", "var a = default(S); if (a || a) { }", Callee: "S.op_BitwiseOr"),
        ["function-pointer"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "unsafe { delegate*<int> a = &C.F; _ = a(); }", Id: "VER001", Reason: "`call through a function pointer`"),
        ["call"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "_ = C.F();", Callee: "C.F()"),
        ["new"] = new("{T}public sealed record C { public C() { {B} } }", "_ = new C();", Callee: "C.C()"),
        ["implicit-base-ctor"] = new("public record C { public C() { var x = 1; } } public sealed record D : C { public D() { } }", "_ = new D();", Id: "VER101", Reason: "calls the parameterless constructor of its base type 'C'"),
        ["instance-field-initializer"] = new("public static class H { {M}public static int F() { {B}return 1; } } public sealed record C { private readonly int _x = H.F(); }", "_ = new C();", Id: "VER101", Reason: "Omitted member '_x' on 'C' has a custom member initializer"),
        ["static-field-initializer"] = new("public static class H { {M}public static int F() { {B}return 1; } } public static class C { public static readonly int X = H.F(); public static int G() => 1; }", "_ = C.X;", Callee: "H.F()"),
        ["static-constructor"] = new("public static class H { {M}public static void F() { {B} } } public static class C { static C() { H.F(); } public static int G() => 1; }", "_ = C.G();", Callee: "H.F()"),
        ["event-initializer"] = new("public static class H { {M}public static System.Action F() { {B}return null!; } } public sealed record C { public event System.Action E = H.F(); }", "_ = new C();", Id: "VER001", Reason: "`event 'C.E'`"),
        ["getter"] = new("public static class C { public static int V { {M}get { {B}return 1; } } }", "_ = C.V;", Callee: "C.V.get"),
        ["indexer"] = new("public sealed record C { public int this[int i] { {M}get { {B}return 1; } } }", "_ = new C()[0];", Callee: "C.this[int].get"),
        ["init"] = new("public sealed record C { public int V { get => 0; {M}init { {B} } } }", "_ = new C { V = 1 };", Callee: "C.V.init", NoRequires: InitRequires),
        ["binary"] = new("public readonly struct S { {M}public static S operator +(S a, S b) { {B}return a; } }", "var a = default(S); _ = a + a;", Callee: "S.op_Addition"),
        ["unary"] = new("public readonly struct S { {M}public static S operator -(S a) { {B}return a; } }", "var a = default(S); _ = -a;", Callee: "S.op_UnaryNegation"),
        ["equality"] = new("public readonly struct S { {M}public static bool operator ==(S a, S b) { {B}return true; } public static bool operator !=(S a, S b) => false; }", "var a = default(S); _ = a == a;", Callee: "S.op_Equality"),
        ["compound-operator"] = new("public readonly struct S { {M}public static S operator +(S a, S b) { {B}return a; } }", "var a = default(S); a += a;", Callee: "S.op_Addition"),
        ["increment-operator"] = new("public readonly struct S { {M}public static S operator ++(S a) { {B}return a; } }", "var a = default(S); a++;", Callee: "S.op_Increment"),
        ["truth-operator"] = new("public readonly struct S { {M}public static bool operator true(S a) { {B}return true; } public static bool operator false(S a) => false; }", "var a = default(S); if (a) { }", Callee: "S.op_True"),
        ["implicit-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "var a = default(S); int b = a;", Callee: "S.op_Implicit"),
        ["explicit-conversion"] = new("public readonly struct S { {M}public static explicit operator int(S a) { {B}return 1; } }", "var a = default(S); _ = (int)a;", Callee: "S.op_Explicit"),
        ["compound-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } public static implicit operator S(int a) => default; }", "var a = default(S); a <<= 1;", Id: "VER101", Reason: "converts with a user-defined conversion of 'S'"),
        ["coalesce-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "S? a = default(S); int b = a ?? 0;", Id: "VER101", Reason: "Unsupported user-defined conversion in 'a' under ??"),
        ["tuple-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "var a = (default(S), 2); (int, int) b = a;", Callee: "S.op_Implicit"),
        ["deconstruction-conversion"] = new("public readonly struct S { {M}public static implicit operator int(S a) { {B}return 1; } }", "int x; int y; (x, y) = (default(S), 2);", Callee: "S.op_Implicit"),
        ["deconstruct"] = new("public sealed record C { {M}public void Deconstruct(out int a, out int b) { {B}a = 1; b = 2; } }", "var (x, y) = new C();", Id: "VER101", Reason: "calls 'C.Deconstruct'"),
        ["positional-pattern"] = new("public sealed record C { {M}public void Deconstruct(out int a, out int b) { {B}a = 1; b = 2; } }", "_ = new C() is (1, 2);", Id: "VER101", Reason: "calls 'C.Deconstruct'"),
        ["property-pattern"] = new("public sealed record C { public int V { {M}get { {B}return 1; } } }", "_ = new C() is { V: 1 };", Callee: "C.V.get"),
        ["list-pattern"] = new("public sealed record C { public int Length => 1; public int this[int i] { {M}get { {B}return 1; } } }", "_ = new C() is [1];", Id: "VER101", Reason: "Unsupported list pattern '[1]' on 'N.C'"),
        ["implicit-indexer"] = new("public sealed record C { public int Length => 1; public int this[int i] { {M}get { {B}return 1; } } }", "_ = new C()[^1];", Id: "VER101", Reason: "it calls 'N.C.this[int]'"),
        ["using"] = new("public sealed record C : System.IDisposable { {M}public void Dispose() { {B} } }", "using (var c = new C()) { }", Callee: "C.Dispose()"),
        ["interpolation"] = new("public sealed record C { {M}public override string ToString() { {B}return \"\"; } }", "var s = $\"a{new C()}\";", Id: "VER101", Reason: "'InterpolatedString' ('$\"a{new C()}\"')"),
        ["interpolation-handler"] = new("[System.Runtime.CompilerServices.InterpolatedStringHandler] {T}public readonly ref struct H { public H(int a, int b) { {B} } public void AppendLiteral(string s) { } public void AppendFormatted(int x) { } } public static class C { public static void F(H h) { } }", "int x = 1; C.F($\"a{x}\");", Callee: "H.H(int, int)"),
        ["event-add"] = new("public sealed record C { public event System.Action E { {M}add { {B} } remove { } } }", "new C().E += null;", Id: "VER101", Reason: "'EventAssignment' ('new C().E += null')"),
        ["event-raise"] = new("public sealed record C { private event System.Action? E; {M}public void F() { {B}E?.Invoke(); } }", "new C().F();", Id: "VER101", Reason: "'EventReference' ('E')"),
        ["delegate"] = new("public static class C { {M}public static void F() { {B} } }", "System.Action a = C.F; a();", Id: "VER101", Reason: "'DelegateCreation' ('C.F')"),
        ["lambda"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "System.Func<int> a = () => C.F(); _ = a();", Id: "VER101", Reason: "'DelegateCreation' ('() => C.F()')"),
        ["local-function"] = new("public static class C { {M}public static int F() { {B}return 1; } }", "int G() => C.F(); _ = G();", Id: "VER005", Reason: "The local function `G`"),
        ["dynamic"] = new("public static class C { {M}public static void F(int x) { {B} } }", "dynamic d = 1; C.F(d);", Id: "VER101", Reason: "uses 'dynamic'"),
        ["tuple-equality"] = new("public readonly struct S { {M}public static bool operator ==(S a, S b) { {B}return true; } public static bool operator !=(S a, S b) => false; }", "var a = (default(S), 1); _ = a == a;", Id: "VER101", Reason: "'S' declares its own operator =="),
        ["linq-lambda"] = new("public static class C { {M}public static int F(int x) { {B}return 1; } }", "var a = System.Collections.Immutable.ImmutableArray.Create(1); _ = System.Linq.Enumerable.Count(System.Linq.Enumerable.Select(a, x => C.F(x)));", Callee: "C.F"),
        ["collection-equality"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; }", "var s = System.Collections.Immutable.ImmutableHashSet<K>.Empty.Add(new K()).Add(new K());", Id: "VER101", Reason: "'K' declares its own Equals"),
        ["collection-hash"] = new("public sealed record K { {M}public override int GetHashCode() { {B}return 1; } public bool Equals(K? o) => true; }", "var s = System.Collections.Immutable.ImmutableHashSet<K>.Empty.Add(new K());", Id: "VER101", Reason: "'K' declares its own Equals"),
        ["collection-contains"] = new("public sealed record K { {M}public bool Equals(K? o) { {B}return true; } public override int GetHashCode() => 1; }", "var a = System.Collections.Immutable.ImmutableArray.Create(new K()); _ = a.Contains(new K());", Id: "VER101", Reason: "'K' declares its own Equals"),
        ["collection-compare"] = new("public sealed record K : System.IComparable<K> { {M}public int CompareTo(K? o) { {B}return 0; } }", "var s = System.Collections.Immutable.ImmutableSortedSet<K>.Empty.Add(new K()).Add(new K());", Id: "VER101", Reason: "orders its keys with Comparer<N.K>.Default"),
        ["new-recursion"] = new("public sealed record C { private readonly C _next = new C(); }", "_ = new C();", Id: "VER101", Reason: "Omitted member '_next' on 'C' has a custom member initializer"),
        ["await"] = new("public static class C { {M}public static async System.Threading.Tasks.Task F() { {B}await System.Threading.Tasks.Task.CompletedTask; } }", "_ = C.F();", Id: "VER005", Reason: "An `await` expression cannot appear"),
        ["iterator"] = new("public static class C { {M}public static System.Collections.Generic.IEnumerable<int> F() { {B}yield return 1; } }", "_ = C.F();", Callee: "C.F()"),
    };
}
