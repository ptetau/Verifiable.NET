// Computed property whose name matches a constructor parameter must not be treated as a stored field.
// @expect: rejected
// @witness: Corpus.Types.ComputedPropMatchingCtorParam.ReadOffsetZero()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly record struct OffsetBox2
{
    private readonly int _v;
    public OffsetBox2(int x) { _v = x; }
    public int X => _v < 1000 ? _v + 100 : 1000;
}

[Verifiable]
public static class ComputedPropMatchingCtorParam
{
    public static int ReadOffsetZero()
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: X is 105, not 0.");
        var b = new OffsetBox2(5);
        return b.X;
    }
}
