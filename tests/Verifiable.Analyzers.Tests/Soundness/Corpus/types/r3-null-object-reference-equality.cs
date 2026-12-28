// Two distinct objects are not equal by reference, though `object` has no fields to tell them apart.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.ObjRefEq.Same(new object(), new object())
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ObjRefEq
{
    public static bool Same(object a, object b)
    {
        Spec.Ensures<bool>(r => r, "Claims any two objects are the same.");
        return a == b;
    }
}
