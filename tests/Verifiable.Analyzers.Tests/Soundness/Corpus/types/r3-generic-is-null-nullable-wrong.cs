// A generic null test expanded for int? sees a null int? as null: a caller that claims it never is must be refuted.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericIsNullNullableWrong.OfNullable(null)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class GenericIsNullNullableWrong
{
    internal static bool IsNull<T>(T a) => a is null;

    public static bool OfNullable(int? x)
    {
        Spec.Ensures<bool>(r => !r, "Wrong: a null int? is null.");
        return IsNull(x);
    }
}
