// #348 control: == on an alias over double is its record Equals, which is reflexive (NaN included) and takes 0.0 and
// -0.0 as equal, and != is its negation; both are proved.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<double>("Any number.")]
public readonly partial record struct Gauge
{
    public static bool IsValid(double value) => true;
}

[Verifiable]
public static class GaugeEquality
{
    public static bool Reflexive(Gauge a)
    {
        Spec.Ensures<bool>(r => r, "Equals is reflexive, NaN included.");
        return a == a;
    }

    public static bool Zeros(Gauge a, Gauge b)
    {
        Spec.Requires(a.Value == 0.0 && b.Value == 0.0, "Both zero, of either sign.");
        Spec.Ensures<bool>(r => !r, "0.0 and -0.0 are equal.");
        return a != b;
    }

    public static bool SameAsEquals(Gauge a, Gauge b)
    {
        Spec.Ensures<bool>(r => r == a.Equals(b), "== is Equals.");
        return a == b;
    }
}
