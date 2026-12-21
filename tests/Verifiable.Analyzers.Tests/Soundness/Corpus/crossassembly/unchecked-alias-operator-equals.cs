// #318 / #338: a [TypeAlias] struct of an assembly built without Verifiable has its own `operator ==`, which divides by
// the value. The attribute only adds requirements, so `(a, 1) == (b, 1)` is not the same as `a.Value == b.Value`: the
// tuple comparison runs that operator, which throws for 0. Pinned by ConstrainedStructTrustTests.
// @expect: rejected
// @library: Third unchecked
// @witness: Corpus.CrossAssembly.TupleEquality.Same(new T.Fake(0), new T.Fake(0))
using T;
using Verifiable.Contracts;

namespace Corpus.CrossAssembly;

[Verifiable]
public static class TupleEquality
{
    public static bool Same(Fake a, Fake b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return (a, 1) == (b, 1);
    }
}

// ---- Third.cs ----
using Verifiable.Contracts;

namespace T;

[TypeAlias<int>("anything")]
public readonly struct Fake
{
    public int Value { get; }
    public Fake(int v) => Value = v;
    public static bool operator ==(Fake a, Fake b) => 100 / a.Value == b.Value;
    public static bool operator !=(Fake a, Fake b) => !(a == b);
    public override bool Equals(object? o) => o is Fake f && f.Value == Value;
    public override int GetHashCode() => Value;
}
