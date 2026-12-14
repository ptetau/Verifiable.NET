// #349 review: `checked(((byte, int))t)` narrows the first element, which throws OverflowException for 300. The tuple's
// value was relabelled as the new tuple type, so the narrowing had no check and no effect. F(300) throws.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TkDemo.F(300)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public static class TkDemo
{
    public static int F(int x)
    {
        Spec.Ensures<int>(r => r == x, "Wrong: the checked cast to byte throws for 300.");
        (int, int) t = (x, 1);
        var u = checked(((byte, int))t);
        return u.Item1;
    }
}
