// #349 review: `unchecked(((byte, int))t)` keeps the low 8 bits of the first element: 300 becomes 44. The tuple's value
// was relabelled as the new tuple type, so the element kept 300. F(300) returns 44.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TuDemo.F(300)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public static class TuDemo
{
    public static int F(int x)
    {
        Spec.Ensures<int>(r => r == x, "Wrong: the cast to byte wraps 300 to 44.");
        (int, int) t = (x, 1);
        var u = unchecked(((byte, int))t);
        return u.Item1;
    }
}
