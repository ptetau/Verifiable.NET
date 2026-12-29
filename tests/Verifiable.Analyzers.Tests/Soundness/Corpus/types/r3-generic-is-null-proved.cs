// A correct program: `is null` and `??` on a value of a type parameter, expanded for each type argument. A value type is
// never null, a string or Nullable is null as it is, and `??` keeps a present value (#228).
// @expect: proved
// @open-types: set aside
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class GenericIsNullProved
{
    internal static bool IsNull<T>(T a) => a is null;

    internal static T Or<T>(T a, T b) => a ?? b;

    public static bool OfInt(int x)
    {
        Spec.Ensures<bool>(r => !r, "An int is never null.");
        return IsNull(x);
    }

    public static bool OfString(string? s)
    {
        Spec.Ensures<bool>(r => r == (s == null), "A string is null when it is.");
        return IsNull(s);
    }

    public static int OrInt(int x)
    {
        Spec.Ensures<int>(r => r == x, "An int is always present.");
        return Or(x, 3);
    }

    public static string OrString(string? s)
    {
        Spec.Ensures<string>(r => r == (s ?? "none"), "The fallback only for null.");
        return Or(s, "none")!;
    }
}
