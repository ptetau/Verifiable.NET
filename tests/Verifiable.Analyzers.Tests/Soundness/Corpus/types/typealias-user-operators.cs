// User-defined binary, unary, and conversion operators on [TypeAlias<T>] must be modeled, not ignored by unwrapping to T.
// @expect: rejected
// @witness: Corpus.Types.TypeAliasUserOps.AddUnits(Corpus.Types.CustomUnits.From(1), Corpus.Types.CustomUnits.From(2))
// @witness: Corpus.Types.TypeAliasUserOps.NegUnits(Corpus.Types.CustomUnits.From(1))
// @witness: Corpus.Types.TypeAliasUserOps.ToLong(Corpus.Types.CustomUnits.From(1))
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Must be non-negative.")]
public readonly partial record struct CustomUnits
{
    public static bool IsValid(int value) => value >= 0;

    public static int operator +(CustomUnits a, CustomUnits b)
    {
        Spec.Requires(a.Value < 1000 && b.Value < 1000, "Small.");
        return a.Value + b.Value + 1;
    }

    public static int operator -(CustomUnits a)
    {
        Spec.Requires(a.Value < 1000, "Small.");
        return -a.Value - 1;
    }

    public static explicit operator long(CustomUnits a)
    {
        Spec.Requires(a.Value < 1000, "Small.");
        return (long)a.Value * 2L;
    }
}

[Verifiable]
public static class TypeAliasUserOps
{
    public static int AddUnits(CustomUnits a, CustomUnits b)
    {
        Spec.Requires(a.Value < 1000 && b.Value < 1000, "Small.");
        Spec.Ensures<int>(r => r == a.Value + b.Value, "Wrong: operator + adds 1.");
        return a + b;
    }

    public static int NegUnits(CustomUnits a)
    {
        Spec.Requires(a.Value < 1000, "Small.");
        Spec.Ensures<int>(r => r == -a.Value, "Wrong: operator - subtracts 1.");
        return -a;
    }

    public static long ToLong(CustomUnits a)
    {
        Spec.Requires(a.Value < 1000, "Small.");
        Spec.Ensures<long>(r => r == a.Value, "Wrong: explicit operator long doubles value.");
        return (long)a;
    }
}
