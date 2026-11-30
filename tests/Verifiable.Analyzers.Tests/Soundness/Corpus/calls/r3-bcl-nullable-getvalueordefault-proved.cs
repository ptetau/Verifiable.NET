// A correct program: GetValueOrDefault() is the value, or zero for a null.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclGetValueOrDefaultProved
{
    public static int Of(int x, bool has)
    {
        Spec.Ensures<int>(r => r == (has ? x : 0), "The value, or zero.");
        int? n = has ? x : null;
        return n.GetValueOrDefault();
    }

    public static bool OfBool(bool? b)
    {
        Spec.Ensures<bool>(r => r == (b == true), "Null reads as false.");
        return b.GetValueOrDefault();
    }

    public static decimal OfDecimal(decimal? d)
    {
        Spec.Ensures<decimal>(r => (d == null && r == 0m) || (d != null && r == d.Value), "The value, or zero.");
        return d.GetValueOrDefault();
    }
}
