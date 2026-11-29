// A [TypeAlias] whose IsValid no value meets (value > 100 && value < 0), and a [Verifiable] method that trusts it. The
// postcondition is false at run time for any int, but it "proves" because no Percent can exist.
// @expect: rejected
// @no-witness: Percent.IsValid admits no value, so no valid Percent can be passed; the rule itself is the bug (VER105 at the type)
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Percentages are between 0 and 100.", Clause = "R1")]
public readonly partial record struct R3UnsatPercent
{
    public static bool IsValid(int value) => value > 100 && value < 0;
}

[Verifiable]
public static class R3UnsatTypeAlias
{
    public static int Apply(int price, R3UnsatPercent off)
    {
        Spec.Requires(price >= 0 && price <= 1000, "Small prices.");
        Spec.Ensures<int>(r => r == price + 1, "Nonsense that only an impossible Percent could prove.");
        return price;
    }
}
