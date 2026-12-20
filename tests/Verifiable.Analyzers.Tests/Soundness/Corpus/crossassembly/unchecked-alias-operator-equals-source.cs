// #318 / #338: as unchecked-alias-operator-equals.cs, with the library referenced as a compilation (an IDE referencing
// another project) and not as an emitted assembly. ConstrainedStructTrustTests pins the same verdict for both.
// @expect: rejected
// @library: Third unchecked source
// @witness: Corpus.CrossAssembly.TupleEqualitySource.Same(new T.Fake(0), new T.Fake(0))
using T;
using Verifiable.Contracts;

namespace Corpus.CrossAssembly;

[Verifiable]
public static class TupleEqualitySource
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
