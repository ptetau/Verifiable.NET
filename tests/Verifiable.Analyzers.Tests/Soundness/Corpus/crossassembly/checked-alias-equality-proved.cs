// #318 / #338, the control: an alias of an assembly built WITH Verifiable's generators is still compared as its value,
// in a tuple, by `==` and by `Equals`, so all four methods are proved (and `Make` is run by the cross-check).
// @expect: proved
// @library: QtyLib checked
using T;
using Verifiable.Contracts;

namespace Corpus.CrossAssembly;

[Verifiable]
public static class CheckedQty
{
    public static bool TupleEq(Qty a, Qty b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return (a, 1) == (b, 1);
    }

    public static bool Eq(Qty a, Qty b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return a == b;
    }

    public static bool Same(Qty a, Qty b)
    {
        Spec.Requires(a.Value == b.Value, "The same value.");
        Spec.Ensures<bool>(r => r, "Equal values are equal.");
        return a.Equals(b);
    }

    public static int Make()
    {
        Spec.Ensures<int>(r => r == 3, "Three.");
        return new Qty(3).Value;
    }
}

// ---- QtyLib.cs ----
using Verifiable.Contracts;

namespace T;

[TypeAlias<int>("A quantity is positive.")]
public readonly partial record struct Qty
{
    public static bool IsValid(int value) => value > 0;
}
