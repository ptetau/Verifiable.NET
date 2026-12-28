// `is null` on a value of a type parameter depends on the type argument: a null string is null. A generic method that
// claims its argument never is must be refuted, not proved for every T (#228).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericIsNullWrong.OfString(null)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class GenericIsNullWrong
{
    internal static bool IsNull<T>(T a)
    {
        Spec.Ensures<bool>(r => !r, "Wrong: a null string is null.");
        return a is null;
    }

    public static bool OfString(string? s) => IsNull(s);
}
