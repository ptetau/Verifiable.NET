// #318 / #338: a [TypeAlias] struct of an assembly built without Verifiable has a private field of its own that the
// constructor `Hidden(v, h)` sets. Two values with the same `Value` and a different hidden field are not equal, so
// `a.Equals(b)` is not implied by `a.Value == b.Value`. Pinned by ConstrainedStructTrustTests.
// @expect: rejected
// @library: Third unchecked
// @witness: Corpus.CrossAssembly.HiddenFieldEquality.Same(new T.Hidden(1, 0), new T.Hidden(1, 2))
using T;
using Verifiable.Contracts;

namespace Corpus.CrossAssembly;

[Verifiable]
public static class HiddenFieldEquality
{
    public static bool Same(Hidden a, Hidden b)
    {
        Spec.Requires(a.Value == b.Value, "The same value.");
        Spec.Ensures<bool>(r => r, "Equal values are equal.");
        return a.Equals(b);
    }
}

// ---- Third.cs ----
using Verifiable.Contracts;

namespace T;

[TypeAlias<int>("anything")]
public readonly record struct Hidden(int Value)
{
    private readonly int _hidden;
    public Hidden(int v, int h) : this(v) => _hidden = h;
}
